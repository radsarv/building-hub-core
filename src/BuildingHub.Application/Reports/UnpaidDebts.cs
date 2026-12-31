using BuildingHub.Application.Buildings;
using BuildingHub.Application.Common;
using BuildingHub.Application.Payments;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Reports;

/// <summary>Who has overdue debts today (R-0014 FR-3, FR-6). It has no period: what was overdue on a day in the past helps nobody
/// to pay.</summary>
public sealed class UnpaidDebts(IAppDb db, TenureDebts debts, TreasuryPosting treasury, LedgerSums ledger, ReportReaders readers)
{
    /// <summary>The payers with overdue debts, for who reads everything: the longest overdue first, or sorted by <c>amount</c> or
    /// <c>apartment</c>. Deactivated debts are not among them (R-0011 FR-10); their sum has a line of its own.</summary>
    public async Task<Result<UnpaidList>> ListAsync(
        UnpaidShown show, long? blockId, string? sort, string? dir, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        const string Since = "since";
        if (await ledger.CheckAsync(new LineFilter(BlockId: blockId), cancellationToken) is { } unknown)
        {
            return unknown;
        }

        var parsed = ListQuery.Parse(sort ?? Since, dir, page, pageSize, Since, "amount", "apartment");
        if (!parsed.IsSuccess)
        {
            return Result.Failure<UnpaidList>(parsed.Errors);
        }

        var query = parsed.Value;
        var today = await treasury.TodayAsync(cancellationToken);
        var overdue = await OverdueAsync(today, cancellationToken);
        var deactivated = await db.Obligations.AsNoTracking().Where(o => o.IsDeactivated && !o.IsCancelled)
            .GroupBy(o => o.TenureId)
            .Select(g => new { g.Key, Rials = g.Sum(o => o.AmountRials - o.PaidRials - o.WrittenOffRials - o.MovedRials) })
            .Where(g => g.Rials > 0)
            .ToDictionaryAsync(g => g.Key, g => g.Rials, cancellationToken);
        var payers = (await debts.PayersAsync(overdue.Keys.Union(deactivated.Keys), cancellationToken))
            .Where(p => blockId is null || p.BlockId == blockId)
            .Select(p => p.Reference)
            .Where(p => show switch
            {
                UnpaidShown.Residents => p.TenureKind == TenureKind.Residency && IsRunning(p.To, today),
                UnpaidShown.Owners => p.TenureKind == TenureKind.Ownership && IsRunning(p.To, today),
                UnpaidShown.Former => !IsRunning(p.To, today),
                _ => true,
            })
            .ToList();
        var items = payers.Where(p => overdue.ContainsKey(p.TenureId)).Select(p =>
        {
            var (since, rials) = overdue[p.TenureId];
            return new UnpaidItem(p, since, today.DayNumber - since.DayNumber, rials);
        }).ToList();

        // The payers come by apartment, and sorting keeps that order among equals.
        IEnumerable<UnpaidItem> sorted = (query.Sort, query.Descending) switch
        {
            ("amount", false) => items.OrderBy(i => i.Overdue),
            ("amount", true) => items.OrderByDescending(i => i.Overdue),
            ("apartment", false) => items,
            ("apartment", true) => items.AsEnumerable().Reverse(),
            (_, false) => items.OrderBy(i => i.Since),
            (_, true) => items.OrderByDescending(i => i.Since),
        };
        var set = payers.Where(p => deactivated.ContainsKey(p.TenureId)).Select(p => deactivated[p.TenureId]).ToList();
        return new UnpaidList(
            today, [.. sorted.Skip(query.Skip).Take(query.PageSize)], query.Page, query.PageSize, items.Count, items.Sum(i => i.Overdue), new DeactivatedDebts(set.Count, set.Sum()));
    }

    /// <summary>The apartments with overdue debts, for owners and residents while a rule in force allows it (FR-6, AC-3): of the
    /// blocks they see in full, and only what the owner and the resident of today owe, since the number of an apartment does
    /// not tell that someone else left the debt. A rule of a block opens the list of that block.</summary>
    public async Task<Result<UnpaidApartments>> ApartmentsAsync(CancellationToken cancellationToken)
    {
        var today = await treasury.TodayAsync(cancellationToken);
        var rules = await db.RuleVersions.AsNoTracking()
            .Where(v => v.MembersSeeOverdue && v.EffectiveFrom <= today && (v.EffectiveTo == null || v.EffectiveTo >= today))
            .Join(db.Rules, v => v.RuleId, r => r.Id, (_, r) => new { r.Id, r.NameFa, r.NameEn, r.BlockId })
            .OrderBy(r => r.Id)
            .ToListAsync(cancellationToken);
        var reader = await readers.GetAsync(cancellationToken);
        var open = reader.IsCurrent
            ? (await db.Blocks.AsNoTracking().OrderBy(b => b.SortOrder).ThenBy(b => b.Id).Select(b => b.Id).ToListAsync(cancellationToken))
                .FindAll(b => reader.SeesBlock(b, today, today) && rules.Exists(r => r.BlockId is null || r.BlockId == b))
            : [];
        if (open.Count == 0)
        {
            return new DomainError(ErrorCodes.UnpaidHidden);
        }

        var payers = await debts.PayersAsync((await OverdueAsync(today, cancellationToken)).Keys, cancellationToken);
        var blocks = await ShownBlocks.ByIdAsync(db, cancellationToken);
        return new UnpaidApartments(
            today,
            [.. payers.Where(p => open.Contains(p.BlockId) && IsRunning(p.Reference.To, today)).Select(p => p.Reference.Apartment).Distinct()],
            [.. rules.Where(r => r.BlockId is not { } block || open.Contains(block)).Select(r => new RuleReference(r.Id, r.NameFa, r.NameEn))],
            [.. open.Select(b => blocks.Find(b)).OfType<BlockReference>()]);
    }

    /// <summary>What each tenure owes after its due date, and the oldest of these dates.</summary>
    private Task<Dictionary<long, (DateOnly Since, long Rials)>> OverdueAsync(DateOnly today, CancellationToken cancellationToken) =>
        db.Obligations.AsNoTracking().Where(Obligation.HasOpen).Where(o => o.DueDate < today)
            .GroupBy(o => o.TenureId)
            .Select(g => new { g.Key, Since = g.Min(o => o.DueDate), Rials = g.Sum(o => o.AmountRials - o.PaidRials - o.WrittenOffRials - o.MovedRials) })
            .ToDictionaryAsync(g => g.Key, g => (g.Since, g.Rials), cancellationToken);

    private static bool IsRunning(DateOnly? lastDay, DateOnly today) => lastDay is null || lastDay >= today;
}
