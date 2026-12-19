using LifeUp.Domain.Assets;
using LifeUp.Domain.Cash;

namespace LifeUp.Application.History;

// Pure replay: it never mutates tracked entities or writes to a database.
public sealed class LedgerReplayCalculator
{
    public ReplayResult Calculate(LedgerReplayData data, IReadOnlyList<BusinessFact> facts, DateOnly asOfDate,
        IReadOnlyList<PriceObservation>? priceOverride = null, decimal? openingCash = null, DateOnly? cashOpeningDate = null, DateOnly? currentDate = null)
    {
        return CalculateDates(
            data,
            facts,
            [asOfDate],
            priceOverride,
            openingCash,
            cashOpeningDate,
            currentDate)[asOfDate];
    }

    public IReadOnlyDictionary<DateOnly, ReplayResult> CalculateSeries(
        LedgerReplayData data,
        IReadOnlyList<BusinessFact> facts,
        DateOnly from,
        DateOnly to,
        IReadOnlyList<PriceObservation>? priceOverride = null,
        decimal? openingCash = null,
        DateOnly? cashOpeningDate = null,
        DateOnly? currentDate = null)
    {
        if (to < from)
        {
            return new Dictionary<DateOnly, ReplayResult>();
        }

        var dates = new List<DateOnly>(to.DayNumber - from.DayNumber + 1);

        for (var date = from; date <= to; date = date.AddDays(1))
        {
            dates.Add(date);
        }

        return CalculateDates(data, facts, dates, priceOverride, openingCash, cashOpeningDate, currentDate);
    }

    /// <summary>
    /// 单遍前向扫描计算多个目标日期的回放快照：链接校验、事实排序与行情排序只执行一次。
    /// </summary>
    public IReadOnlyDictionary<DateOnly, ReplayResult> CalculateDates(
        LedgerReplayData data,
        IReadOnlyList<BusinessFact> facts,
        IEnumerable<DateOnly> asOfDates,
        IReadOnlyList<PriceObservation>? priceOverride = null,
        decimal? openingCash = null,
        DateOnly? cashOpeningDate = null,
        DateOnly? currentDate = null)
    {
        var sortedDates = asOfDates.Distinct().OrderBy(date => date).ToList();

        if (sortedDates.Count == 0)
        {
            return new Dictionary<DateOnly, ReplayResult>();
        }

        var maxDate = sortedDates[^1];
        var cashAccount = data.Ledger.CashAccount;
        var cashStart = cashOpeningDate ?? cashAccount.OpeningDate;
        var cashKnown = HasCashOpening(cashAccount, cashStart, openingCash);
        var cash = openingCash ?? cashAccount.OpeningBalance ?? 0m;
        var cashDate = cashStart ?? data.Ledger.StartDate;
        var provident = 0m;
        DateOnly? providentStart = null;
        var providentDate = data.Ledger.StartDate;
        var adjustments = new List<AdjustmentReplay>();
        var active = facts.Where(fact => !fact.IsReversed).ToList();
        var activeIds = active.Select(fact => fact.Id).ToHashSet();
        var openingKeys = facts
            .Where(fact => fact.Kind is AssetTransactionKind.FundOpening or AssetTransactionKind.GoldOpening
                or AssetTransactionKind.GoldCorrection or AssetTransactionKind.StockOpening)
            .Select(fact => (fact.AssetType, fact.PositionId))
            .ToHashSet();

        if (active.Where(fact => fact.Sequence > 0).GroupBy(fact => fact.Sequence).Any(group => group.Count() > 1))
        {
            throw new DuplicateFactSequenceException("业务顺序重复，请核对同日业务顺序后重试。");
        }

        var allAnchors = facts.Where(fact => fact.Source == "adjustment").ToDictionary(fact => fact.Id);
        ValidateLinks(active, allAnchors);
        var pendingBuys = ValidateFundBuyLinks(active);
        var (sellApplies, sellConfirms) = ValidateFundSellLinks(active);
        var goldSellPendings = ValidateGoldSellLinks(active);
        var fundStates = data.Positions.ToDictionary(position => position.Id, _ => new MutableHolding());
        var stockStates = data.Stocks.ToDictionary(position => position.Id, _ => new MutableHolding());
        var goldState = data.Gold is null ? null : new MutableHolding();
        var unknownFunds = active.Where(fact => fact.NeedsDateConfirmation && fact.AssetType == AssetType.Fund)
            .Select(fact => fact.PositionId).ToHashSet();
        var unknownStocks = active.Where(fact => fact.NeedsDateConfirmation && fact.AssetType == AssetType.Stock)
            .Select(fact => fact.PositionId).ToHashSet();
        var unknownGold = active.Any(fact => fact.NeedsDateConfirmation && fact.AssetType == AssetType.Gold);
        var goldNotHeld = data.Ledger.GoldNotHeld
            && !active.Any(fact => fact.AssetType == AssetType.Gold && fact.Kind != AssetTransactionKind.GoldQuote);

        var orderedFacts = OrderFacts(active.Where(fact => fact.Date <= maxDate), allAnchors).ToList();
        var orderedPrices = (priceOverride ?? data.Prices)
            .Where(price => !price.IsSuperseded
                && price.EffectiveDate <= maxDate
                && (price.SourceTransactionId is null || activeIds.Contains(price.SourceTransactionId.Value)))
            .OrderBy(price => price.EffectiveDate)
            .ThenBy(price => price.RevisionOrder)
            .ToList();

        var latestPrices = new Dictionary<(AssetType AssetType, Guid? PositionId), PriceObservation>();
        var exactPrices = new Dictionary<(AssetType AssetType, Guid? PositionId, DateOnly EffectiveDate), PriceObservation>();
        var results = new Dictionary<DateOnly, ReplayResult>(sortedDates.Count);
        var factIndex = 0;
        var priceIndex = 0;

        foreach (var asOfDate in sortedDates)
        {
            while (factIndex < orderedFacts.Count && orderedFacts[factIndex].Date <= asOfDate)
            {
                var fact = orderedFacts[factIndex++];

                if (fact.Source == "adjustment")
                {
                    if (!cashKnown)
                    {
                        continue;
                    }

                    RequireCashCoverage(cashKnown, cashStart, fact);
                    var previous = cash;
                    cash = fact.TargetBalance!.Value;
                    adjustments.Add(new AdjustmentReplay(fact.Id, previous, cash - previous));
                    cashDate = fact.Date;
                    continue;
                }

                if (fact.CashEffect != 0m)
                {
                    if (!cashKnown)
                    {
                        continue;
                    }

                    RequireCashCoverage(cashKnown, cashStart, fact);
                    cash += fact.CashEffect;
                    cashDate = fact.Date;
                    Ensure(cash >= 0m && cash <= CashAccount.MaximumBalance, fact, "现金余额不足或超出范围");
                }

                if (fact.AssetType == AssetType.ProvidentFund)
                {
                    if (fact.Kind == AssetTransactionKind.ProvidentOpening)
                    {
                        Ensure(providentStart is null, fact, "起始公积金必须早于其他缴存和提取，且只能有一笔有效起始记录");
                    }

                    provident = ApplyProvidentFact(provident, fact);
                    providentStart ??= fact.Date;
                    providentDate = fact.Date;
                    Ensure(provident >= 0m && provident <= ProvidentFundAccount.MaximumBalance, fact, "公积金余额不足或超出范围");
                }

                if (fact.AssetType == AssetType.Fund && fact.PositionId is not null && !unknownFunds.Contains(fact.PositionId))
                {
                    ApplyHolding(fundStates[fact.PositionId.Value], fact, openingKeys, pendingBuys, sellApplies, sellConfirms, goldSellPendings, false);
                }

                if (fact.AssetType == AssetType.Stock && fact.PositionId is not null && !unknownStocks.Contains(fact.PositionId))
                {
                    ApplyHolding(stockStates[fact.PositionId.Value], fact, openingKeys, pendingBuys, sellApplies, sellConfirms, goldSellPendings, true);
                }

                if (fact.AssetType == AssetType.Gold && goldState is not null && !unknownGold)
                {
                    ApplyHolding(goldState, fact, openingKeys, pendingBuys, sellApplies, sellConfirms, goldSellPendings, true);
                }
            }

            while (priceIndex < orderedPrices.Count && orderedPrices[priceIndex].EffectiveDate <= asOfDate)
            {
                var price = orderedPrices[priceIndex++];
                latestPrices[(price.AssetType, price.PositionId)] = price;
                exactPrices[(price.AssetType, price.PositionId, price.EffectiveDate)] = price;
            }

            var funds = data.Positions.Select(position =>
            {
                var state = fundStates[position.Id];
                var known = !unknownFunds.Contains(position.Id);
                var quote = latestPrices.GetValueOrDefault((AssetType.Fund, (Guid?)position.Id));
                return new HoldingReplay(position.Id, known ? state.Quantity : position.Shares, known ? state.Cost : position.Cost,
                    known ? state.Realized : position.RealizedProfit, known ? state.CoverageFrom : null, known,
                    (known ? state.CoverageFrom is null : asOfDate != currentDate) ? null : quote?.Price, quote?.EffectiveDate, quote?.Source,
                    known ? state.PendingAmount : 0m, known ? state.AppliedShares : 0m, known ? state.PendingArrivalAmount : 0m,
                    known ? MarkPendingBuys(state.PendingBuys.Values, quote?.Price, exactPrices, position.Id) : null);
            }).ToList();

            var stocks = data.Stocks.Select(position =>
            {
                var state = stockStates[position.Id];
                var known = !unknownStocks.Contains(position.Id);
                var quote = latestPrices.GetValueOrDefault((AssetType.Stock, (Guid?)position.Id));
                return new HoldingReplay(position.Id, known ? state.Quantity : position.Shares, known ? state.Cost : position.Cost,
                    known ? state.Realized : position.RealizedProfit, known ? state.CoverageFrom : null, known,
                    (known ? state.CoverageFrom is null : asOfDate != currentDate) ? null : quote?.Price, quote?.EffectiveDate, quote?.Source);
            }).ToList();

            HoldingReplay? gold = null;

            if (data.Gold is not null && goldState is not null)
            {
                var quote = latestPrices.GetValueOrDefault((AssetType.Gold, (Guid?)null));
                gold = new HoldingReplay(null, unknownGold ? data.Gold.Grams : goldState.Quantity, unknownGold ? data.Gold.Cost : goldState.Cost,
                    unknownGold ? data.Gold.RealizedProfit : goldState.Realized, unknownGold ? null : goldState.CoverageFrom, !unknownGold,
                    // 还没有任何积存金持仓记录时，快照克数（通常为 0）即为准绳，报价仍可用于估值和录入首笔持仓。
                    (unknownGold && asOfDate != currentDate) ? null : quote?.Price, quote?.EffectiveDate, quote?.Source,
                    PendingArrivalAmount: unknownGold ? 0m : goldState.PendingArrivalAmount);
            }

            var issues = new List<string>();

            if (!cashKnown || cashStart > asOfDate)
            {
                issues.Add("现金起点尚未覆盖该日期");
            }

            if (providentStart is null && !(data.Ledger.ProvidentFundNotHeld && data.Provident is null))
            {
                issues.Add("公积金尚无该日期的起始依据");
            }

            if ((funds.Count == 0 && !data.Ledger.FundNotHeld) || funds.Any(fund => !fund.CanRebuild || fund.CoverageFrom is null || fund.Value is null))
            {
                issues.Add("部分基金持仓日期或行情依据不足");
            }

            if (stocks.Any(stock => !stock.CanRebuild || stock.CoverageFrom is null || stock.Value is null))
            {
                issues.Add("部分股票持仓日期或行情依据不足");
            }

            if (!goldNotHeld && (gold is null || !gold.CanRebuild || gold.CoverageFrom is null || gold.Value is null))
            {
                issues.Add("积存金持仓日期或行情依据不足");
            }

            results[asOfDate] = new ReplayResult(
                asOfDate,
                cashKnown && cashStart <= asOfDate ? cash : null,
                cashStart,
                cashDate,
                providentStart is null ? null : provident,
                providentStart,
                providentDate,
                funds,
                stocks,
                gold,
                adjustments.ToList(),
                issues);
        }

        return results;
    }

    private static void ApplyHolding(MutableHolding state, BusinessFact fact,
        IReadOnlySet<(AssetType? AssetType, Guid? PositionId)> openingKeys,
        IReadOnlyDictionary<Guid, BusinessFact> pendingBuys, IReadOnlyDictionary<Guid, BusinessFact> sellApplies,
        IReadOnlyDictionary<Guid, BusinessFact> sellConfirms, IReadOnlyDictionary<Guid, BusinessFact> goldSellPendings,
        bool canStartWithBuy)
    {
        if (fact.Kind is AssetTransactionKind.FundQuote or AssetTransactionKind.GoldQuote or AssetTransactionKind.StockQuote)
        {
            return;
        }

        if (fact.Kind == AssetTransactionKind.FundBuyPending)
        {
            state.PendingAmount += fact.Amount;
            Ensure(state.PendingAmount >= 0m && state.PendingAmount <= AssetTransaction.MaximumAmount, fact, "待确认买入金额无效");
            state.PendingBuys[fact.Id] = new PendingBuy(fact.Amount, fact.Fee, fact.FundTradeDate ?? fact.Date);
            return;
        }

        if (fact.Kind == AssetTransactionKind.FundBuyConfirm)
        {
            var pending = pendingBuys[fact.LinkedTransactionId!.Value];
            Ensure(state.PendingAmount >= pending.Amount, fact, "待确认买入已被确认，不能重复结转");
            state.PendingAmount -= pending.Amount;
            state.PendingBuys.Remove(pending.Id);
        }

        if (fact.Kind == AssetTransactionKind.FundSellApply)
        {
            state.AppliedShares += fact.Quantity ?? 0m;
            Ensure(state.AppliedShares >= 0m && state.AppliedShares <= state.Quantity, fact, "申请赎回份额超过该时点持有份额");
            return;
        }

        if (fact.Kind == AssetTransactionKind.FundSellConfirm)
        {
            var apply = sellApplies[fact.LinkedTransactionId!.Value];
            Ensure(state.AppliedShares >= apply.Quantity, fact, "赎回申请已被确认，不能重复结转");
            state.AppliedShares -= apply.Quantity!.Value;
            var quantity = fact.Quantity ?? 0m;
            Ensure(quantity > 0m && quantity <= state.Quantity, fact, "赎回确认份额超过该时点持有份额");
            var reducedCost = quantity == state.Quantity ? state.Cost : decimal.Round(state.Cost * quantity / state.Quantity, 2);
            state.Quantity -= quantity;
            state.Cost -= reducedCost;
            state.Realized += fact.Amount - reducedCost;
            state.PendingArrivalAmount += fact.Amount;
            Ensure(state.Quantity >= 0m && state.Cost >= 0m && state.PendingArrivalAmount <= AssetTransaction.MaximumAmount,
                fact, "赎回确认后的持仓或待到账金额无效");
            return;
        }

        if (fact.Kind == AssetTransactionKind.FundSellArrival)
        {
            var confirm = sellConfirms[fact.LinkedTransactionId!.Value];
            Ensure(state.PendingArrivalAmount >= confirm.Amount, fact, "赎回到账金额超过待到账金额");
            state.PendingArrivalAmount -= confirm.Amount;
            return;
        }

        if (fact.Kind == AssetTransactionKind.GoldSellPending)
        {
            var quantity = fact.Quantity ?? 0m;
            Ensure(state.CoverageFrom is not null && quantity > 0m && quantity <= state.Quantity,
                fact, "该时点持有克数不足，卖出将超卖");
            var reducedCost = quantity == state.Quantity ? state.Cost : decimal.Round(state.Cost * quantity / state.Quantity, 2);
            state.Quantity -= quantity;
            state.Cost -= reducedCost;
            state.Realized += fact.Amount - reducedCost;
            state.PendingArrivalAmount += fact.Amount;
            Ensure(state.Quantity >= 0m && state.Cost >= 0m && state.PendingArrivalAmount <= AssetTransaction.MaximumAmount,
                fact, "积存金卖出后的持仓或待到账金额无效");
            return;
        }

        if (fact.Kind == AssetTransactionKind.GoldSellArrival)
        {
            var pending = goldSellPendings[fact.LinkedTransactionId!.Value];
            Ensure(state.PendingArrivalAmount >= pending.Amount, fact, "积存金卖到账金额超过待到账金额");
            state.PendingArrivalAmount -= pending.Amount;
            return;
        }

        var opening = fact.Kind is AssetTransactionKind.FundOpening or AssetTransactionKind.GoldOpening
            or AssetTransactionKind.StockOpening;
        var correction = fact.Kind is AssetTransactionKind.FundCorrection or AssetTransactionKind.GoldCorrection
            or AssetTransactionKind.StockCorrection;
        var buy = fact.Kind is AssetTransactionKind.FundBuy or AssetTransactionKind.FundBuyConfirm
            or AssetTransactionKind.GoldBuy or AssetTransactionKind.StockBuy;

        if (opening)
        {
            Ensure(state.CoverageFrom is null, fact, "起始持仓必须早于其他持仓变动，且只能有一笔有效起始记录");
        }

        if (opening || correction)
        {
            state.Quantity = fact.Quantity ?? 0m;
            state.Cost = fact.Amount;
            state.CoverageFrom ??= fact.Date;
            Ensure(state.AppliedShares <= state.Quantity, fact, "起始持仓或核对数量低于已申请赎回份额");
        }
        else if (buy)
        {
            if (state.CoverageFrom is null)
            {
                var hadOpening = openingKeys.Contains((fact.AssetType, fact.PositionId));
                Ensure(canStartWithBuy && !hadOpening, fact, "缺少有效起始持仓，须先处理关联起始记录");
                state.CoverageFrom = fact.Date;
            }

            state.Quantity += fact.Quantity!.Value;
            state.Cost += fact.Amount;
        }
        else
        {
            var quantity = fact.Quantity ?? 0m;
            Ensure(state.CoverageFrom is not null && quantity > 0m && quantity <= state.Quantity, fact, "该时点持有数量不足，卖出将超卖");
            var reducedCost = quantity == state.Quantity ? state.Cost : decimal.Round(state.Cost * quantity / state.Quantity, 2);
            state.Quantity -= quantity;
            state.Cost -= reducedCost;
            state.Realized += fact.Amount - reducedCost;
            Ensure(state.AppliedShares <= state.Quantity, fact, "卖出份额与已申请赎回份额冲突");
        }

        Ensure(state.Quantity >= 0m && state.Quantity <= AssetTransaction.MaximumQuantity
            && state.Cost >= 0m && state.Cost <= AssetTransaction.MaximumAmount && (state.Quantity != 0m || state.Cost == 0m), fact, "持仓数量或成本无效");
    }

    private static IReadOnlyDictionary<Guid, BusinessFact> ValidateFundBuyLinks(IReadOnlyList<BusinessFact> active)
    {
        var pendingBuys = active.Where(fact => fact.Kind == AssetTransactionKind.FundBuyPending)
            .ToDictionary(fact => fact.Id);
        var confirmCounts = active
            .Where(fact => fact.Kind == AssetTransactionKind.FundBuyConfirm && fact.LinkedTransactionId is not null)
            .GroupBy(fact => fact.LinkedTransactionId!.Value)
            .ToDictionary(group => group.Key, group => group.Count());

        foreach (var confirm in active.Where(fact => fact.Kind == AssetTransactionKind.FundBuyConfirm))
        {
            if (confirm.LinkedTransactionId is not Guid pendingId || !pendingBuys.TryGetValue(pendingId, out var pending))
            {
                throw new HistoryValidationException("买入确认关联的待确认记录不存在、已撤销或已结转。");
            }

            if (confirmCounts.GetValueOrDefault(pendingId) > 1)
            {
                throw new HistoryValidationException("同一笔买入待确认只能确认一次。");
            }

            if (pending.AssetType != AssetType.Fund || pending.PositionId != confirm.PositionId)
            {
                throw new HistoryValidationException("买入确认与待确认记录的基金持仓不一致。");
            }

            if (pending.Quantity is not null || pending.Price is not null)
            {
                throw new HistoryValidationException("买入待确认记录不能包含份额或成交净值。");
            }

            if (confirm.Amount != pending.Amount)
            {
                throw new HistoryValidationException("买入确认金额必须与待确认金额一致；如需修改扣款金额，请先撤销确认。");
            }

            if (confirm.Date < pending.Date || (confirm.Date == pending.Date && confirm.Sequence <= pending.Sequence))
            {
                throw new HistoryValidationException("买入确认必须晚于对应的待确认记录。");
            }
        }

        return pendingBuys;
    }

    private static (IReadOnlyDictionary<Guid, BusinessFact> Applies, IReadOnlyDictionary<Guid, BusinessFact> Confirms)
        ValidateFundSellLinks(IReadOnlyList<BusinessFact> active)
    {
        var applies = active.Where(fact => fact.Kind == AssetTransactionKind.FundSellApply)
            .ToDictionary(fact => fact.Id);
        var confirms = active.Where(fact => fact.Kind == AssetTransactionKind.FundSellConfirm)
            .ToDictionary(fact => fact.Id);
        var sellConfirmCounts = confirms.Values
            .Where(fact => fact.LinkedTransactionId is not null)
            .GroupBy(fact => fact.LinkedTransactionId!.Value)
            .ToDictionary(group => group.Key, group => group.Count());
        var sellArrivalCounts = active
            .Where(fact => fact.Kind == AssetTransactionKind.FundSellArrival && fact.LinkedTransactionId is not null)
            .GroupBy(fact => fact.LinkedTransactionId!.Value)
            .ToDictionary(group => group.Key, group => group.Count());

        foreach (var confirm in confirms.Values)
        {
            if (confirm.LinkedTransactionId is not Guid applyId || !applies.TryGetValue(applyId, out var apply))
            {
                throw new HistoryValidationException("赎回确认关联的申请不存在、已撤销或已确认。");
            }

            if (sellConfirmCounts.GetValueOrDefault(applyId) > 1)
            {
                throw new HistoryValidationException("同一笔赎回申请只能确认一次。");
            }

            if (apply.AssetType != AssetType.Fund || apply.PositionId != confirm.PositionId)
            {
                throw new HistoryValidationException("赎回确认与申请记录的基金持仓不一致。");
            }

            if (apply.Quantity is null || apply.Quantity <= 0m || confirm.Quantity is null
                || confirm.Quantity <= 0m || confirm.Quantity > apply.Quantity)
            {
                throw new HistoryValidationException("赎回确认份额必须大于 0 且不超过申请份额。");
            }

            if (confirm.Amount <= 0m)
            {
                throw new HistoryValidationException("赎回确认必须提供大于 0 的净到账金额。");
            }

            if (confirm.Date < apply.Date || (confirm.Date == apply.Date && confirm.Sequence <= apply.Sequence))
            {
                throw new HistoryValidationException("赎回确认必须晚于对应的赎回申请。");
            }
        }

        foreach (var arrival in active.Where(fact => fact.Kind == AssetTransactionKind.FundSellArrival))
        {
            if (arrival.LinkedTransactionId is not Guid confirmId || !confirms.TryGetValue(confirmId, out var confirm))
            {
                throw new HistoryValidationException("赎回到账关联的确认记录不存在、已撤销或已到账。");
            }

            if (sellArrivalCounts.GetValueOrDefault(confirmId) > 1)
            {
                throw new HistoryValidationException("同一笔赎回确认只能到账一次。");
            }

            if (confirm.AssetType != AssetType.Fund || confirm.PositionId != arrival.PositionId)
            {
                throw new HistoryValidationException("赎回到账与确认记录的基金持仓不一致。");
            }

            if (arrival.Quantity is not null || arrival.Amount <= 0m)
            {
                throw new HistoryValidationException("赎回到账只能记录到账金额。");
            }

            if (arrival.Amount != confirm.Amount)
            {
                throw new HistoryValidationException("赎回到账金额必须与待到账金额一致；如有差额，请先更正赎回确认。");
            }

            if (arrival.Date < confirm.Date || (arrival.Date == confirm.Date && arrival.Sequence <= confirm.Sequence))
            {
                throw new HistoryValidationException("赎回到账必须晚于对应的赎回确认。");
            }
        }

        return (applies, confirms);
    }

    private static IReadOnlyDictionary<Guid, BusinessFact> ValidateGoldSellLinks(IReadOnlyList<BusinessFact> active)
    {
        var pendings = active.Where(fact => fact.Kind == AssetTransactionKind.GoldSellPending)
            .ToDictionary(fact => fact.Id);

        foreach (var pending in pendings.Values)
        {
            if (pending.Quantity is null || pending.Quantity <= 0m || pending.Amount <= 0m)
            {
                throw new HistoryValidationException("积存金卖出待到账必须包含克数和净回款金额。");
            }
        }

        var goldArrivalCounts = active
            .Where(fact => fact.Kind == AssetTransactionKind.GoldSellArrival && fact.LinkedTransactionId is not null)
            .GroupBy(fact => fact.LinkedTransactionId!.Value)
            .ToDictionary(group => group.Key, group => group.Count());

        foreach (var arrival in active.Where(fact => fact.Kind == AssetTransactionKind.GoldSellArrival))
        {
            if (arrival.LinkedTransactionId is not Guid pendingId || !pendings.TryGetValue(pendingId, out var pending))
            {
                throw new HistoryValidationException("积存金卖到账关联的记录不存在、已撤销或已到账。");
            }

            if (goldArrivalCounts.GetValueOrDefault(pendingId) > 1)
            {
                throw new HistoryValidationException("同一笔积存金卖出只能到账一次。");
            }

            if (pending.AssetType != AssetType.Gold || arrival.AssetType != AssetType.Gold)
            {
                throw new HistoryValidationException("积存金卖到账与卖出记录的资产类型不一致。");
            }

            if (arrival.Quantity is not null || arrival.Amount <= 0m)
            {
                throw new HistoryValidationException("积存金卖到账只能记录到账金额。");
            }

            if (arrival.Amount != pending.Amount)
            {
                throw new HistoryValidationException("积存金卖到账金额必须与待到账金额一致；如有差额，请先更正卖出记录。");
            }

            if (arrival.Date < pending.Date || (arrival.Date == pending.Date && arrival.Sequence <= pending.Sequence))
            {
                throw new HistoryValidationException("积存金卖到账必须晚于对应的卖出记录。");
            }
        }

        return pendings;
    }

    private static void ValidateLinks(IReadOnlyList<BusinessFact> active, IReadOnlyDictionary<Guid, BusinessFact> anchors)
    {
        foreach (var group in active.Where(fact => fact.RelatedCashAdjustmentId is not null).GroupBy(fact => fact.RelatedCashAdjustmentId!.Value))
        {
            if (!anchors.TryGetValue(group.Key, out var anchor))
            {
                throw new HistoryValidationException("关联的现金核对记录不存在。");
            }

            var effect = group.Sum(fact => fact.CashEffect);

            if (group.Any(fact => fact.Date > anchor.Date || fact.CashEffect == 0m || Math.Sign(fact.CashEffect) != Math.Sign(anchor.RecordedDifference ?? 0m))
                || Math.Abs(effect) > Math.Abs(anchor.RecordedDifference ?? 0m))
            {
                throw new HistoryValidationException($"关联补录必须发生在核对之前、方向一致且不超过原差额；核对记录 {anchor.Id}。");
            }
        }
    }

    internal static bool HasCashOpening(CashAccount cashAccount, DateOnly? cashStart, decimal? openingCash = null)
    {
        return cashStart is not null
            && (openingCash is not null || cashAccount.HistoryConfirmed && cashAccount.OpeningBalance is not null);
    }

    internal static IOrderedEnumerable<BusinessFact> OrderFacts(
        IEnumerable<BusinessFact> facts,
        IReadOnlyDictionary<Guid, BusinessFact> anchors)
    {
        return facts.OrderBy(fact => fact.Date)
            .ThenBy(fact => EffectiveSequence(fact, anchors))
            .ThenBy(fact => fact.RelatedCashAdjustmentId is null ? 1 : 0)
            .ThenBy(fact => fact.Sequence);
    }

    internal static decimal ApplyProvidentFact(decimal balance, BusinessFact fact)
    {
        return fact.Kind switch
        {
            AssetTransactionKind.ProvidentOpening => fact.Amount,
            AssetTransactionKind.ProvidentDeposit => balance + fact.Amount,
            _ => balance - fact.Amount
        };
    }

    private static long EffectiveSequence(BusinessFact fact, IReadOnlyDictionary<Guid, BusinessFact> anchors)
    {
        return fact.RelatedCashAdjustmentId is Guid id && anchors.TryGetValue(id, out var anchor)
            && !anchor.IsReversed && fact.Date == anchor.Date ? anchor.Sequence : fact.Sequence;
    }

    /// <summary>
    /// 待确认买入在确认前也按「T 日净值」折算成份额计值：金额 ÷ T 日净值 × 当日净值。
    /// 这样净值波动落在它真正发生的日期，确认当天不会凭空多出一笔差价。
    /// T 日净值尚未披露时退回承诺金额，相当于这段时间不参与盈亏计算。
    /// </summary>
    private static decimal MarkPendingBuys(
        IEnumerable<PendingBuy> pendings,
        decimal? navAsOf,
        IReadOnlyDictionary<(AssetType AssetType, Guid? PositionId, DateOnly EffectiveDate), PriceObservation> exactPrices,
        Guid positionId)
    {
        var total = 0m;

        foreach (var pending in pendings)
        {
            var navTradeDate = exactPrices.GetValueOrDefault((AssetType.Fund, (Guid?)positionId, pending.TradeDate))?.Price;
            var principal = pending.Amount - pending.Fee;
            total += navTradeDate is null or <= 0m || navAsOf is null
                ? principal
                : principal * navAsOf.Value / navTradeDate.Value;
        }

        return total;
    }

    private static void RequireCashCoverage(bool known, DateOnly? openingDate, BusinessFact fact)
    {
        Ensure(known && openingDate <= fact.Date, fact, "现金起始日期或金额待核对，无法验证该时点现金");
    }

    private static void Ensure(bool valid, BusinessFact fact, string message)
    {
        if (!valid)
        {
            throw new HistoryValidationException($"{fact.Date:yyyy-MM-dd}：{message}（关联记录 {fact.Id}）。");
        }
    }

    private sealed class MutableHolding
    {
        public decimal Quantity { get; set; }

        public decimal Cost { get; set; }

        public decimal Realized { get; set; }

        public decimal PendingAmount { get; set; }

        /// <summary>尚未确认的买入，键为待确认记录 Id；用于按 T 日净值折算市值。</summary>
        public Dictionary<Guid, PendingBuy> PendingBuys { get; } = new();

        public decimal AppliedShares { get; set; }

        public decimal PendingArrivalAmount { get; set; }

        public DateOnly? CoverageFrom { get; set; }
    }

    private readonly record struct PendingBuy(decimal Amount, decimal Fee, DateOnly TradeDate);
}
