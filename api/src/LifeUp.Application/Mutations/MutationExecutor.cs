using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using LifeUp.Application.Assets;
using LifeUp.Application.Ledgers;
using LifeUp.Application.History;
using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Mutations;

// The receipt and every related balance/holding change share one SaveChanges transaction.
public sealed class MutationExecutor
{
    private const int MaximumSaveAttempts = 3;
    private const string ConcurrencyConflictMessage = "数据已被其他操作修改，请核实保存结果或刷新后重试。";

    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    private readonly ILedgerRepository _ledgerRepository;
    private readonly BusinessDateProvider _dates;

    public MutationExecutor(
        ILedgerRepository ledgerRepository,
        BusinessDateProvider dates)
    {
        _ledgerRepository = ledgerRepository;
        _dates = dates;
    }

    public Task<AssetOperationResult<TDto>> ExecuteAssetAsync<TDto>(
        string operation,
        Guid requestId,
        object request,
        Func<Task<AssetOperationResult<TDto>>> execute,
        CancellationToken cancellationToken,
        Func<Guid, CancellationToken, Task<object?>>? captureBefore = null)
        where TDto : class
    {
        return ExecuteAsync(
            operation,
            requestId,
            request,
            execute,
            result => result.Status is AssetOperationStatus.Created or AssetOperationStatus.Success,
            result => result with { Status = AssetOperationStatus.Success },
            AssetOperationResult<TDto>.Conflict,
            message => AssetOperationResult<TDto>.Invalid([message]),
            cancellationToken,
            captureBefore);
    }

    public Task<EntryOperationResult> ExecuteEntryAsync(
        string operation,
        Guid requestId,
        object request,
        Func<Task<EntryOperationResult>> execute,
        CancellationToken cancellationToken,
        Func<Guid, CancellationToken, Task<object?>>? captureBefore = null)
    {
        return ExecuteAsync(
            operation,
            requestId,
            request,
            execute,
            result => result.Status is EntryOperationStatus.Created or EntryOperationStatus.Success,
            result => result with { Status = EntryOperationStatus.Success },
            EntryOperationResult.Conflict,
            message => EntryOperationResult.Invalid([message]),
            cancellationToken,
            captureBefore);
    }

    public Task<TResponse> ExecuteAsync<TResponse>(
        string operation,
        Guid requestId,
        object request,
        Func<Task<TResponse>> execute,
        Func<TResponse, bool> succeeded,
        Func<TResponse, TResponse> replay,
        Func<string, TResponse> conflict,
        Func<string, TResponse> invalid,
        CancellationToken cancellationToken,
        Func<Guid, CancellationToken, Task<object?>>? captureBefore = null)
    {
        return ExecuteWithLedgerAsync(operation, requestId, request, _ => execute(), succeeded, replay,
            conflict, invalid, cancellationToken, captureBefore);
    }

    internal async Task<TResponse> ExecuteWithLedgerAsync<TResponse>(
        string operation,
        Guid requestId,
        object request,
        Func<Ledger?, Task<TResponse>> execute,
        Func<TResponse, bool> succeeded,
        Func<TResponse, TResponse> replay,
        Func<string, TResponse> conflict,
        Func<string, TResponse> invalid,
        CancellationToken cancellationToken,
        Func<Guid, CancellationToken, Task<object?>>? captureBefore = null)
    {
        if (requestId == Guid.Empty)
        {
            return invalid("请求标识无效。");
        }

        var ledger = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

        if (ledger is null)
        {
            return await execute(null);
        }

        var fingerprint = Fingerprint(request);
        var ledgerId = ledger.Id;
        var receipt = await _ledgerRepository.FindMutationReceiptAsync(ledgerId, requestId, cancellationToken);
        var saveAttempts = 0;
        var retriedDuplicateFactSequence = false;

        while (true)
        {
            if (receipt is not null)
            {
                if (receipt.Operation != operation || receipt.Fingerprint != fingerprint)
                {
                    return conflict("该请求标识已用于其他内容，请核对原记录后重新操作。");
                }

                return replay(JsonSerializer.Deserialize<TResponse>(receipt.ResponseJson, JsonOptions)!);
            }

            if (saveAttempts == MaximumSaveAttempts)
            {
                return conflict(ConcurrencyConflictMessage);
            }

            // Pre-G0 records have no complete request snapshot. A concurrent writer may have
            // committed both the record and its receipt between these two queries.
            if (await _ledgerRepository.HasLegacyRequestAsync(ledgerId, requestId, cancellationToken))
            {
                receipt = await _ledgerRepository.FindMutationReceiptAsync(ledgerId, requestId, cancellationToken);

                if (receipt is not null)
                {
                    continue;
                }

                return conflict("该历史请求已入账，缺少完整请求快照，请查看原记录，勿重复保存。");
            }

            var beforeJson = await CaptureBeforeAsync(operation, ledgerId, request, captureBefore, cancellationToken);
            TResponse result;

            try
            {
                result = await execute(ledger);
            }
            catch (DuplicateFactSequenceException exception) when (!retriedDuplicateFactSequence)
            {
                retriedDuplicateFactSequence = true;
                _ledgerRepository.DiscardChanges();
                var refreshed = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

                if (refreshed is null || refreshed.Id != ledgerId)
                {
                    return invalid(exception.Message);
                }

                ledger = refreshed;
                receipt = await _ledgerRepository.FindMutationReceiptAsync(ledgerId, requestId, cancellationToken);
                continue;
            }
            catch (HistoryValidationException exception)
            {
                _ledgerRepository.DiscardChanges();
                return invalid(exception.Message);
            }

            if (!succeeded(result))
            {
                _ledgerRepository.DiscardChanges();
                return result;
            }

            ledger.Touch(_dates.UtcNow);
            await _ledgerRepository.AddMutationReceiptAsync(MutationReceipt.Create(
                ledgerId,
                requestId,
                operation,
                fingerprint,
                JsonSerializer.Serialize(result, JsonOptions),
                _dates.UtcNow, beforeJson), cancellationToken);

            saveAttempts++;

            try
            {
                await _ledgerRepository.SaveChangesAsync(cancellationToken);
                return result;
            }
            catch (ConcurrencyConflictException)
            {
                _ledgerRepository.DiscardChanges();
                receipt = await _ledgerRepository.FindMutationReceiptAsync(ledgerId, requestId, cancellationToken);

                if (receipt is null && saveAttempts < MaximumSaveAttempts)
                {
                    var refreshed = await _ledgerRepository.GetForUpdateAsync(cancellationToken);

                    if (refreshed is null || refreshed.Id != ledgerId)
                    {
                        return conflict(ConcurrencyConflictMessage);
                    }

                    ledger = refreshed;
                }
            }
        }
    }

    private async Task<string?> CaptureBeforeAsync(
        string operation,
        Guid ledgerId,
        object request,
        Func<Guid, CancellationToken, Task<object?>>? captureBefore,
        CancellationToken cancellationToken)
    {
        if (captureBefore is not null)
        {
            var captured = await captureBefore(ledgerId, cancellationToken);
            return captured is null ? null : JsonSerializer.Serialize(captured, JsonOptions);
        }
        if (operation is "entry.update" or "entry.reverse")
        {
            var id = JsonSerializer.SerializeToElement(request, JsonOptions).GetProperty("entryId").GetGuid();
            var entry = await _ledgerRepository.GetEntryAsync(id, cancellationToken);

            if (entry is not null && entry.LedgerId == ledgerId)
            {
                return JsonSerializer.Serialize(new { entry.Id, entry.Kind, entry.Category, entry.Amount, entry.BusinessDate, entry.Note, entry.Status, entry.UpdatedAt, entry.ReversedAt, entry.ReversalReason }, JsonOptions);
            }
        }

        if (operation == "history.change")
        {
            var data = await _ledgerRepository.GetReplayDataAsync(ledgerId, cancellationToken);
            return JsonSerializer.Serialize(new { Request = request, Facts = BusinessFact.From(data), data.Ledger.CashAccount.OpeningBalance, data.Ledger.CashAccount.OpeningDate, data.Prices }, JsonOptions);
        }

        if (operation == "gold.holding")
        {
            var holding = await _ledgerRepository.GetGoldHoldingAsync(ledgerId, cancellationToken);

            if (holding is not null)
            {
                return JsonSerializer.Serialize(new { holding.Grams, holding.Cost, holding.Quote, holding.QuoteDate, holding.RealizedProfit, holding.Version }, JsonOptions);
            }
        }

        return null;
    }

    internal static string ComputeFingerprint(object request)
    {
        return Fingerprint(request);
    }

    private static string Fingerprint(object request)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteCanonical(writer, JsonSerializer.SerializeToElement(request, JsonOptions));
        }

        return Convert.ToHexString(SHA256.HashData(stream.ToArray()));
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();

                foreach (var property in value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();

                foreach (var item in value.EnumerateArray())
                {
                    WriteCanonical(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(value.GetString()?.Trim());
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(value.GetDecimal().ToString("G29", CultureInfo.InvariantCulture));
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
