using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Assets;

namespace LifeUp.Application.Quotes;

internal sealed class QuoteRefreshBatch(LedgerReplayData data)
{
    private readonly Dictionary<(AssetType AssetType, Guid? PositionId), PriceObservation> _latest =
        BuildLatestEffectivePrices(data);
    private readonly List<AssetTransaction> _transactions = [];
    private readonly List<Action> _stockQuotes = [];
    private readonly List<StockEvidenceCandidate> _stockEvidence = [];

    public LedgerReplayData Data { get; } = data;

    public bool HasChanges { get; set; }

    public PriceObservation? GetLatest(AssetType type, Guid? positionId)
    {
        return _latest.GetValueOrDefault((type, positionId));
    }

    public void AddQuote(AssetTransaction transaction)
    {
        _transactions.Add(transaction);
    }

    public void RestoreStockQuote(Action recordQuote)
    {
        _stockQuotes.Add(recordQuote);
    }

    public void AddStockEvidence(
        StockPosition position,
        ExternalStockQuote quote,
        StockCloseConfirmationCache closeCache,
        DateTimeOffset recordedAt)
    {
        if (quote.QuoteTime is null || AutomaticQuoteRefreshPolicy.IsManualSource(quote.Source))
        {
            return;
        }

        _stockEvidence.Add(new StockEvidenceCandidate(position, quote, closeCache, recordedAt));
    }

    public async Task CommitAsync(
        ILedgerRepository repository,
        BusinessDateProvider dates,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<PriceObservation> addedPrices = [];

        if (_transactions.Count > 0)
        {
            addedPrices = await new LedgerHistoryRebuilder(repository, dates)
                .StageQuotesAsync(Data, _transactions, cancellationToken);
        }

        foreach (var recordQuote in _stockQuotes)
        {
            recordQuote();
        }

        if (HasChanges)
        {
            await repository.SaveQuoteChangesAsync(cancellationToken);
        }

        if (_stockEvidence.Count > 0)
        {
            var effectivePrices = BuildLatestEffectivePrices(Data, addedPrices, _transactions);

            foreach (var candidate in _stockEvidence)
            {
                if (effectivePrices.TryGetValue((AssetType.Stock, candidate.Position.Id), out var latestObservation))
                {
                    candidate.CloseCache.RecordQuote(
                        candidate.Position,
                        candidate.Quote,
                        latestObservation,
                        candidate.RecordedAt);
                }
            }
        }
    }

    internal static Dictionary<(AssetType AssetType, Guid? PositionId), PriceObservation> BuildLatestEffectivePrices(
        LedgerReplayData data,
        IReadOnlyList<PriceObservation>? additionalPrices = null,
        IReadOnlyList<AssetTransaction>? additionalTransactions = null,
        DateOnly? maxDate = null)
    {
        var activeTransactionIds = data.Transactions
            .Where(transaction => !transaction.IsReversed)
            .Select(transaction => transaction.Id)
            .ToHashSet();

        if (additionalTransactions is not null)
        {
            foreach (var transaction in additionalTransactions)
            {
                if (!transaction.IsReversed)
                {
                    activeTransactionIds.Add(transaction.Id);
                }
            }
        }

        var allPrices = additionalPrices is null || additionalPrices.Count == 0
            ? data.Prices
            : data.Prices.Concat(additionalPrices);

        return allPrices
            .Where(price => !price.IsSuperseded
                && (maxDate is null || price.EffectiveDate <= maxDate.Value)
                && (price.SourceTransactionId is null || activeTransactionIds.Contains(price.SourceTransactionId.Value)))
            .OrderByDescending(price => price.EffectiveDate)
            .ThenByDescending(price => price.RevisionOrder)
            .GroupBy(price => (price.AssetType, price.PositionId))
            .ToDictionary(group => group.Key, group => group.First());
    }

    private sealed record StockEvidenceCandidate(
        StockPosition Position,
        ExternalStockQuote Quote,
        StockCloseConfirmationCache CloseCache,
        DateTimeOffset RecordedAt);
}
