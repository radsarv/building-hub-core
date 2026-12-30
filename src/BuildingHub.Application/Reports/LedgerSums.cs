using BuildingHub.Application.Common;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using JournalEntryKind = BuildingHub.Domain.Ledger.JournalEntryKind;

namespace BuildingHub.Application.Reports;

/// <summary>Which lines of the ledger a report counts. <c>BlockId</c> keeps the lines of that block, <c>WholeBuilding</c> those
/// of no block (R-0028 FR-9).</summary>
public sealed record LineFilter(Contracts.Ledger.FundCode? Fund = null, long? BlockId = null, bool WholeBuilding = false);

/// <summary>What was posted to an account in a fund, before the period or in it.</summary>
internal sealed record AccountSum(Account Account, FundCode Fund, bool InPeriod, long Debit, long Credit)
{
    /// <summary>Debits less credits.</summary>
    public long Net => Debit - Credit;
}

/// <summary>What was posted to an account in a fund for a block, or for the whole building.</summary>
internal sealed record BlockSum(long? BlockId, Account Account, FundCode Fund, long Net);

/// <summary>An entry of an expense, in queries: the one that posted it, or the one that took it back, whose amount is below
/// zero.</summary>
internal sealed class ExpenseEntry
{
    public required Expense Expense { get; init; }

    public long EntryId { get; init; }

    public DateOnly Date { get; init; }

    public bool IsTakenBack { get; init; }

    public long Rials { get; init; }
}

/// <summary>A line with the entry it belongs to, in queries.</summary>
internal sealed class DatedLine
{
    public long EntryId { get; init; }

    public DateOnly Date { get; init; }

    public long AccountId { get; init; }

    public long FundId { get; init; }

    public long? BlockId { get; init; }

    public long Debit { get; init; }

    public long Credit { get; init; }
}

/// <summary>Sums the ledger, the single source of the reports (R-0007 FR-6).</summary>
public sealed class LedgerSums(IAppDb db)
{
    /// <summary>Refuses a block the building does not have, whose report would only look empty.</summary>
    internal async Task<DomainError?> CheckAsync(LineFilter filter, CancellationToken cancellationToken) =>
        filter.BlockId is { } block && !await db.Blocks.AnyAsync(b => b.Id == block, cancellationToken)
            ? new DomainError(PeopleErrors.UnknownReference, "blockId")
            : null;

    internal IQueryable<DatedLine> Lines(IQueryable<JournalEntry> entries, LineFilter filter)
    {
        var lines = db.JournalLines.AsNoTracking();
        if (filter.Fund is { } wanted)
        {
            var fund = (FundCode)(int)wanted;
            lines = lines.Where(l => db.Funds.Any(f => f.Id == l.FundId && f.Code == fund));
        }

        if (filter.BlockId is { } block)
        {
            lines = lines.Where(l => l.BlockId == block);
        }

        if (filter.WholeBuilding)
        {
            lines = lines.Where(l => l.BlockId == null);
        }

        return lines.Join(entries, l => l.JournalEntryId, e => e.Id, (l, e) => new DatedLine
        {
            EntryId = e.Id,
            Date = e.EntryDate,
            AccountId = l.AccountId,
            FundId = l.FundId,
            BlockId = l.BlockId,
            Debit = l.DebitRials,
            Credit = l.CreditRials,
        });
    }

    /// <summary>The sums of <paramref name="entries"/> per account and fund, by code, apart for the days before
    /// <paramref name="from"/> and the days from it on.</summary>
    internal async Task<IReadOnlyList<AccountSum>> SumAsync(IQueryable<JournalEntry> entries, LineFilter filter, DateOnly from, CancellationToken cancellationToken)
    {
        var sums = await Lines(entries, filter)
            .Select(l => new { l.AccountId, l.FundId, InPeriod = l.Date >= from, l.Debit, l.Credit })
            .GroupBy(l => new { l.AccountId, l.FundId, l.InPeriod })
            .Select(g => new { g.Key.AccountId, g.Key.FundId, g.Key.InPeriod, Debit = g.Sum(l => l.Debit), Credit = g.Sum(l => l.Credit) })
            .ToListAsync(cancellationToken);
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, cancellationToken);
        var funds = await FundsAsync(cancellationToken);
        return
        [
            .. sums
                .Select(s => new AccountSum(accounts[s.AccountId], funds[s.FundId], s.InPeriod, s.Debit, s.Credit))
                .OrderBy(s => s.Account.Code, StringComparer.Ordinal).ThenBy(s => s.Fund),
        ];
    }

    /// <summary>The sums of <paramref name="entries"/> per block, account and fund, by code.</summary>
    internal async Task<IReadOnlyList<BlockSum>> SumByBlockAsync(IQueryable<JournalEntry> entries, CancellationToken cancellationToken)
    {
        var sums = await Lines(entries, new LineFilter())
            .GroupBy(l => new { l.BlockId, l.AccountId, l.FundId })
            .Select(g => new { g.Key.BlockId, g.Key.AccountId, g.Key.FundId, Net = g.Sum(l => l.Debit - l.Credit) })
            .ToListAsync(cancellationToken);
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Id, cancellationToken);
        var funds = await FundsAsync(cancellationToken);
        return [.. sums.Select(s => new BlockSum(s.BlockId, accounts[s.AccountId], funds[s.FundId], s.Net)).OrderBy(s => s.Account.Code, StringComparer.Ordinal)];
    }

    /// <summary>The expenses that <paramref name="entries"/> posted or took back, with what the line on the account of their
    /// category says.</summary>
    internal IQueryable<ExpenseEntry> ExpenseEntries(IQueryable<JournalEntry> entries) =>
        from entry in entries
        join expense in db.Expenses.AsNoTracking() on (long?)(entry.ReversesEntryId ?? entry.Id) equals expense.JournalEntryId
        join category in db.CostCategories on expense.CategoryId equals category.Id
        join line in db.JournalLines on new { EntryId = entry.Id, AccountId = category.ExpenseAccountId } equals new { EntryId = line.JournalEntryId, AccountId = (long?)line.AccountId }
        select new ExpenseEntry
        {
            Expense = expense,
            EntryId = entry.Id,
            Date = entry.EntryDate,
            IsTakenBack = entry.ReversesEntryId != null,
            Rials = line.DebitRials - line.CreditRials,
        };

    internal Task<Dictionary<long, FundCode>> FundsAsync(CancellationToken cancellationToken) =>
        db.Funds.AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.Code, cancellationToken);

    /// <summary>The entries up to a day.</summary>
    internal IQueryable<JournalEntry> UpTo(DateOnly to) => db.JournalEntries.Where(e => e.EntryDate <= to);

    /// <summary>The entries of <paramref name="kind"/>, and those that took one of them back.</summary>
    internal IQueryable<JournalEntry> OfKind(IQueryable<JournalEntry> entries, JournalEntryKind kind) =>
        entries.Where(e => e.Kind == kind || (e.ReversesEntryId != null && db.JournalEntries.Any(r => r.Id == e.ReversesEntryId && r.Kind == kind)));

    /// <summary>All entries but the closing entries of years and what took them back (R-0007 FR-7).</summary>
    internal IQueryable<JournalEntry> WithoutClosing(IQueryable<JournalEntry> entries) => entries.Where(e =>
        e.Kind != JournalEntryKind.YearClose
        && (e.ReversesEntryId == null || !db.JournalEntries.Any(r => r.Id == e.ReversesEntryId && r.Kind == JournalEntryKind.YearClose)));

    internal static AccountReference Reference(Account account) =>
        new(account.Code, account.NameFa, account.NameEn, (Contracts.Ledger.AccountType)(int)account.Type);

    /// <summary>The amount on the account's normal side.</summary>
    internal static long OnNormalSide(Account account, long net) => Account.IsCreditNormal(account.Type) ? -net : net;
}
