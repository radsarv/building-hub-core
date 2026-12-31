using BuildingHub.Application.Access;
using BuildingHub.Application.Common;
using BuildingHub.Application.Ledger;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;
using ReportPeriodKind = BuildingHub.Contracts.Reports.ReportPeriodKind;

namespace BuildingHub.Application.Reports;

/// <summary>The period a reader chose: the one of <c>Kind</c> around the day <c>On</c>, or the days <c>From</c> to <c>To</c>.
/// Without anything it is the current fiscal year.</summary>
public sealed record PeriodChoice(ReportPeriodKind? Kind = null, DateOnly? On = null, DateOnly? From = null, DateOnly? To = null);

/// <summary>A period for a report. <c>YearStart</c> is the first day of the fiscal year its last day lies in.</summary>
public sealed record FoundPeriod(ReportPeriod Period, DateOnly YearStart)
{
    public DateOnly From => Period.From;

    public DateOnly To => Period.To;
}

/// <summary>Finds the period of a report, the same way for all of them (R-0014 FR-4).</summary>
public sealed class ReportPeriods(IAppDb db, DataScopes scopes, TimeProvider clock)
{
    /// <summary>The period a reader of the building's books may see: for a past manager, the part within a term (R-0004 FR-4,
    /// AC-2).</summary>
    public async Task<Result<FoundPeriod>> ForBooksAsync(PeriodChoice choice, CancellationToken cancellationToken)
    {
        var scope = await scopes.GetAsync(cancellationToken);

        // By date, and terms that follow each other as one.
        DateRange[]? terms = scope.All ? null : [.. DateWindow.Merge(scope.Terms).Select(t => new DateRange(t.From, t.To!.Value))];
        return await FindAsync(choice, terms, cancellationToken);
    }

    /// <summary>The period of a report that owners and residents read too: the part within the days <paramref name="reader"/>
    /// sees.</summary>
    public Task<Result<FoundPeriod>> ForReportsAsync(PeriodChoice choice, ReportReader reader, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return FindAsync(choice, reader.Days, cancellationToken);
    }

    /// <summary>The period of a report on the reader's own tenure, which has its own limits.</summary>
    public Task<Result<FoundPeriod>> ForOwnAsync(PeriodChoice choice, CancellationToken cancellationToken) => FindAsync(choice, null, cancellationToken);

    private async Task<Result<FoundPeriod>> FindAsync(PeriodChoice choice, IReadOnlyList<DateRange>? readable, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var building = await db.Buildings.AsNoTracking().SingleAsync(cancellationToken);
        var opened = await db.FiscalYears.AsNoTracking().OrderBy(y => y.StartDate).Select(y => new DateRange(y.StartDate, y.EndDate)).ToListAsync(cancellationToken);
        var today = building.DateOf(clock.GetUtcNow());
        var calendar = new ReportCalendar(FiscalYears.TakingEntries(opened, building, today), today, readable);

        var isRange = choice.From is not null || choice.To is not null;
        var kind = choice.Kind ?? (isRange ? ReportPeriodKind.Custom : ReportPeriodKind.FiscalYear);
        if (isRange && kind != ReportPeriodKind.Custom)
        {
            return new DomainError(PeopleErrors.NotApplicable, choice.From is null ? "to" : "from");
        }

        if (choice.On is not null && kind == ReportPeriodKind.Custom)
        {
            return new DomainError(PeopleErrors.NotApplicable, "on");
        }

        var found = kind == ReportPeriodKind.Custom
            ? calendar.Between(choice.From, choice.To)
            : calendar.Around((Domain.Ledger.ReportPeriodKind)(int)kind, choice.On);
        if (!found.IsSuccess)
        {
            return Result.Failure<FoundPeriod>(found.Errors);
        }

        var (_, whole, shown, previous, next) = found.Value;
        var isYear = kind == ReportPeriodKind.FiscalYear;
        return new FoundPeriod(
            new ReportPeriod(
                kind,
                shown.Start,
                shown.End,
                whole.Start,
                whole.End,
                isYear ? FiscalYear.LabelOf(whole) : null,
                isYear && !whole.Contains(building.GoLiveDate) && FiscalYear.IsGap(whole),
                previous,
                next),
            calendar.YearOf(shown.End).Start);
    }
}
