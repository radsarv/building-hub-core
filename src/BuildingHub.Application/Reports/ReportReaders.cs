using BuildingHub.Application.Access;
using BuildingHub.Application.Common;
using BuildingHub.Contracts.Errors;
using BuildingHub.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Reports;

/// <summary>
/// What someone may see of the reports of the building (R-0014 FR-5, R-0028 FR-10):
/// <list type="bullet">
/// <item>the manager, the auditor and the administrator: everything;</item>
/// <item>a past manager: the days of their terms;</item>
/// <item>an owner or resident: every day while a tenure of theirs runs, and the days of their tenures after they left; other
/// blocks only in totals, unless the manager opened them.</item>
/// </list>
/// Someone who is several of these sees what each of them does.
/// </summary>
public sealed class ReportReader
{
    private readonly bool _seesAll;
    private readonly bool _allBlocksOpen;
    private readonly IReadOnlyList<DateWindow> _terms;
    private readonly IReadOnlyDictionary<long, IReadOnlyList<DateWindow>> _ownBlocks;

    internal ReportReader(bool seesAll, bool allBlocksOpen, IReadOnlyList<DateWindow> terms, IReadOnlyDictionary<long, IReadOnlyList<DateWindow>> ownBlocks)
    {
        (_seesAll, _allBlocksOpen, _terms, _ownBlocks) = (seesAll, allBlocksOpen, terms, ownBlocks);
        var days = DateWindow.Merge(terms.Concat(ownBlocks.Values.SelectMany(w => w)));
        IsCurrent = seesAll || days.Any(d => d.To is null);
        Days = IsCurrent ? null : [.. days.Select(d => new DateRange(d.From, d.To!.Value))];
    }

    /// <summary>Whether they see what is true today, such as what is owed; not who left or whose term ended.</summary>
    public bool IsCurrent { get; }

    /// <summary>The days whose reports they see, by date; null for every day.</summary>
    public IReadOnlyList<DateRange>? Days { get; }

    /// <summary>Whether they read the building's books on all of these days, and not only what its members see.</summary>
    public bool ReadsBooks(DateOnly from, DateOnly to) => _seesAll || Covers(_terms, from, to);

    /// <summary>Whether they own or live, or lived, in the block.</summary>
    public bool IsOwn(long blockId) => _ownBlocks.ContainsKey(blockId);

    /// <summary>Whether they see the block in full on these days, and not only its totals per cost category.</summary>
    public bool SeesBlock(long blockId, DateOnly from, DateOnly to) =>
        _allBlocksOpen || ReadsBooks(from, to) || (_ownBlocks.TryGetValue(blockId, out var own) && Covers(own, from, to));

    /// <summary>Refuses a report of one block that the reader does not see in full (R-0028 AC-6).</summary>
    internal DomainError? Check(long? blockId, FoundPeriod period) =>
        blockId is { } block && !SeesBlock(block, period.From, period.To) ? new DomainError(ErrorCodes.ReportBlockHidden) : null;

    private static bool Covers(IReadOnlyList<DateWindow> windows, DateOnly from, DateOnly to) =>
        windows.Any(w => w.From <= from && (w.To is null || w.To >= to));
}

/// <summary>Finds out what the signed-in user may see of the reports.</summary>
public sealed class ReportReaders(IAppDb db, DataScopes scopes, TimeProvider clock)
{
    public async Task<ReportReader> GetAsync(CancellationToken cancellationToken)
    {
        var scope = await scopes.GetAsync(cancellationToken);
        var building = await db.Buildings.AsNoTracking().SingleAsync(cancellationToken);
        var today = building.DateOf(clock.GetUtcNow());
        var tenures = scope.Tenures.Where(t => t.From <= today).ToList();
        var apartments = tenures.Select(t => t.ApartmentId).Distinct().ToList();
        var blocks = apartments.Count == 0
            ? []
            : await db.Apartments.AsNoTracking().Where(a => apartments.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.BlockId, cancellationToken);

        // Who lives here now also sees what was before them; who moves in later does not yet.
        var own = tenures
            .GroupBy(t => blocks[t.ApartmentId])
            .ToDictionary(
                g => g.Key,
                g => DateWindow.Merge(g.Select(t => t.To is null || t.To >= today ? new DateWindow(DateOnly.MinValue, null) : new DateWindow(t.From, t.To))));
        return new ReportReader(scope.All, building.MembersSeeAllBlocks, scope.Terms, own);
    }
}
