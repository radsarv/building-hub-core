using BuildingHub.Application.Common;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Payments;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Payments;

/// <summary>
/// What the owner and the residents of one apartment see of each other's debts (R-0004 FR-10): the owner every residency that
/// overlaps their ownership, ended ones included, and a resident the owner of today. Only while their own tenure runs, and only
/// sums and dates. A resident does not see what the one before them owes.
/// </summary>
public sealed class OtherSides(IAppDb db, TreasuryPosting treasury)
{
    /// <summary>The other side of each of the tenures that runs today, the latest first; the ones that have ended are left
    /// out.</summary>
    internal async Task<IReadOnlyList<OtherSide>> OfAsync(IReadOnlyCollection<long> tenureIds, CancellationToken cancellationToken)
    {
        var today = await treasury.TodayAsync(cancellationToken);
        var own = await db.Tenures.AsNoTracking()
            .Where(t => tenureIds.Contains(t.Id) && t.FromDate <= today && (t.ToDate == null || t.ToDate >= today)).OrderBy(t => t.Id).ToListAsync(cancellationToken);
        var apartments = own.Select(t => t.ApartmentId).Distinct().ToList();
        var others = (await db.Tenures.AsNoTracking().Where(t => apartments.Contains(t.ApartmentId) && t.FromDate <= today).ToListAsync(cancellationToken))
            .ToLookup(t => t.ApartmentId);
        var seen = own.ToDictionary(t => t.Id, t => others[t.ApartmentId]
            .Where(o => o.Kind != t.Kind && (t.Kind == TenureKind.Ownership ? DatedPeriod.Overlaps(t.FromDate, t.ToDate, o.FromDate, o.ToDate) : o.IsActiveOn(today)))
            .OrderByDescending(o => o.FromDate).ToList());
        var ids = seen.Values.SelectMany(o => o).Select(o => o.Id).Distinct().ToList();
        var owed = await db.Obligations.AsNoTracking().Where(o => ids.Contains(o.TenureId)).Where(Obligation.HasOpen)
            .Select(o => new { o.TenureId, o.DueDate, IsOverdue = o.DueDate < today, Rials = o.AmountRials - o.PaidRials - o.WrittenOffRials - o.MovedRials })
            .GroupBy(o => o.TenureId)
            .Select(g => new { g.Key, Owed = g.Sum(o => o.Rials), Overdue = g.Sum(o => o.IsOverdue ? o.Rials : 0), Oldest = g.Min(o => o.DueDate) })
            .ToDictionaryAsync(g => g.Key, cancellationToken);
        return [.. own.Select(t => new OtherSide(t.Id, [.. seen[t.Id].Select(o =>
        {
            var debt = owed.GetValueOrDefault(o.Id);
            var isResident = o.Kind == TenureKind.Residency;
            return new DebtStatus(
                (Contracts.People.TenureKind)(int)o.Kind, isResident ? o.FromDate : null, isResident ? o.ToDate : null, debt?.Owed ?? 0, debt?.Overdue ?? 0, debt?.Oldest);
        })]))];
    }
}
