using LifeUp.Application.History;
using LifeUp.Application.Ledgers;
using LifeUp.Domain.Assets;

namespace LifeUp.Application.Quotes;

internal sealed class QuoteRefreshBatch(LedgerReplayData data)
{
    private readonly Dictionary<(AssetType, Guid?), PriceObservation> _latest = data.Prices
        .Where(price => !price.IsSuperseded)
        .OrderByDescending(price => price.EffectiveDate)
        .ThenByDescending(price => price.RevisionOrder)
        .GroupBy(price => (price.AssetType, price.PositionId))
        .ToDictionary(group => group.Key, group => group.First());
    private readonly List<AssetTransaction> _transactions = [];
    private readonly List<Action> _stockQuotes = [];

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

    public async Task CommitAsync(
        ILedgerRepository repository, BusinessDateProvider dates, CancellationToken cancellationToken)
    {
        if (_transactions.Count > 0)
        {
            await new LedgerHistoryRebuilder(repository, dates).StageQuotesAsync(Data, _transactions, cancellationToken);
        }

        foreach (var recordQuote in _stockQuotes)
        {
            recordQuote();
        }

        if (HasChanges)
        {
            await repository.SaveQuoteChangesAsync(cancellationToken);
        }
    }
}
