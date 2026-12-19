using LifeUp.Domain.Ledgers;

namespace LifeUp.Application.Ledgers;

public sealed record EntryStatsRow(
    Guid Id,
    LedgerEntryKind Kind,
    DateOnly BusinessDate,
    string Category,
    string? Note,
    decimal Amount);
