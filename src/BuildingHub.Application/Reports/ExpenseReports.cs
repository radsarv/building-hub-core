using BuildingHub.Application.Buildings;
using BuildingHub.Application.Common;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Reports;

/// <summary>The expenses one by one as every member may see them (R-0014 FR-5): without receipts, bank numbers and the names of
/// people. The manager's own list is <see cref="Treasury.Expenses"/>.</summary>
public sealed class ExpenseReports(IAppDb db, ReportReaders readers, ReportPeriods periods, LedgerSums ledger)
{
    /// <summary>The expenses of the period, the latest first. Those of blocks the reader does not see in full are only
    /// added up. The total is what the summary has for the cost categories.</summary>
    public async Task<Result<ExpenseReport>> ListAsync(
        PeriodChoice choice, long? categoryId, long? blockId, bool wholeBuilding, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        if (await ledger.CheckAsync(new LineFilter(BlockId: blockId), cancellationToken) is { } unknown)
        {
            return unknown;
        }

        var reader = await readers.GetAsync(cancellationToken);
        var parsed = ListQuery.Parse(null, null, page, pageSize);
        var found = await periods.ForReportsAsync(choice, reader, cancellationToken);
        if (!parsed.IsSuccess || !found.IsSuccess)
        {
            return Result.Failure<ExpenseReport>([.. parsed.Errors, .. found.Errors]);
        }

        var (query, period) = (parsed.Value, found.Value);
        if (reader.Check(blockId, period) is { } hidden)
        {
            return hidden;
        }

        // An expense that was taken back in the same period is left out. One taken back later stays in its own period and lowers the
        // later one, as in the ledger.
        var (from, to) = (period.From, period.To);
        var all = ledger.ExpenseEntries(ledger.UpTo(to).Where(e => e.EntryDate >= from))
            .Where(e => e.IsTakenBack ? e.Expense.Date < from : !db.JournalEntries.Any(r => r.ReversesEntryId == e.EntryId && r.EntryDate <= to));
        var categories = await db.CostCategories.AsNoTracking().Where(c => all.Any(e => e.Expense.CategoryId == c.Id)).OrderBy(c => c.Id).ToListAsync(cancellationToken);
        var wanted = all.Where(e =>
            (categoryId == null || e.Expense.CategoryId == categoryId)
            && (blockId == null || e.Expense.BlockId == blockId)
            && (!wholeBuilding || e.Expense.BlockId == null));

        var blocks = await ShownBlocks.ListAsync(db, cancellationToken);
        var sums = await wanted.GroupBy(e => e.Expense.BlockId)
            .Select(g => new { BlockId = g.Key, Rials = g.Sum(e => e.Rials), Count = g.Count() }).ToListAsync(cancellationToken);
        var others = blocks.Where(b => !reader.SeesBlock(b.Id, from, to)).ToList();
        var otherIds = others.ConvertAll(b => (long?)b.Id);
        var rows = await wanted.Where(e => e.Expense.BlockId == null || !otherIds.Contains(e.Expense.BlockId))
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.EntryId)
            .Skip(query.Skip).Take(query.PageSize)
            .Select(e => new
            {
                e.Date,
                e.Expense.Description,
                e.Expense.CategoryId,
                e.Expense.BlockId,
                Company = db.Parties.Where(p => p.Id == e.Expense.ProviderId && p.Kind == PartyKind.Legal).Select(p => p.DisplayName).FirstOrDefault(),
                e.Rials,
                e.IsTakenBack,
            })
            .ToListAsync(cancellationToken);
        var byId = categories.ToDictionary(c => c.Id, CostFigures.Reference);
        return new ExpenseReport(
            period.Period,
            [.. rows.Select(r => new ReportedExpense(
                r.Date, r.Description, byId[r.CategoryId], blocks.FirstOrDefault(b => b.Id == r.BlockId), r.Company, r.Rials, r.IsTakenBack))],
            query.Page,
            query.PageSize,
            sums.Where(s => !otherIds.Contains(s.BlockId)).Sum(s => s.Count),
            sums.Sum(s => s.Rials),
            [.. others.Where(_ => blockId is null && !wholeBuilding).Select(b => new BlockExpenses(b, sums.Where(s => s.BlockId == b.Id).Sum(s => s.Rials)))],
            [.. byId.Values]);
    }
}
