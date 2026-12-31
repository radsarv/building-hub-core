using BuildingHub.Domain.Calendar;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;

namespace BuildingHub.Domain.Ledger;

/// <summary>What a report covers (R-0014 FR-4).</summary>
public enum ReportPeriodKind
{
    /// <summary>A fiscal year, the initial period or a gap-filler period.</summary>
    FiscalYear,

    /// <summary>A Solar Hijri month.</summary>
    Month,

    /// <summary>Three Solar Hijri months; spring starts on 1 Farvardin, whatever day fiscal years start on.</summary>
    Season,

    /// <summary>Days of the reader's own choice.</summary>
    Custom,
}

/// <summary>A chosen period. <c>Whole</c> is all of it, and <c>Shown</c> the part a report covers. <c>Previous</c> and
/// <c>Next</c> are days in the periods beside it that can be shown too.</summary>
public sealed record ReportingPeriod(ReportPeriodKind Kind, DateRange Whole, DateRange Shown, DateOnly? Previous, DateOnly? Next);

/// <summary>
/// The periods of a building's reports (R-0014 FR-4, R-0007 FR-5): only boundaries, since every report sums the ledger between
/// two days. A report starts no earlier than the books and goes no further than the last period that takes entries. A month,
/// season or year that still runs ends today; days of one's own choice stay as they are. A past manager gets the part within
/// one of their terms, and an owner or resident who left the part within one of their stays, the latest that fits (R-0004 FR-4,
/// FR-5).
/// </summary>
public sealed class ReportCalendar
{
    private readonly IReadOnlyList<DateRange> _years;
    private readonly IReadOnlyList<DateRange>? _terms;
    private readonly DateOnly _today;
    private readonly DateRange _books;

    /// <param name="years">The fiscal periods from the first one on, without a hole.</param>
    /// <param name="today">Today in the building.</param>
    /// <param name="terms">The terms of a past manager, or the stays of who left, by date; null for whoever sees every day.</param>
    public ReportCalendar(IReadOnlyList<DateRange> years, DateOnly today, IReadOnlyList<DateRange>? terms = null)
    {
        ArgumentNullException.ThrowIfNull(years);
        ArgumentOutOfRangeException.ThrowIfZero(years.Count, nameof(years));
        (_years, _today, _terms) = (years, today, terms);
        _books = new DateRange(years[0].Start, years[^1].End);
    }

    /// <summary>The fiscal period that contains <paramref name="date"/>, which lies within the books.</summary>
    public DateRange YearOf(DateOnly date) => _years.First(y => y.Contains(date));

    /// <summary>The period of <paramref name="kind"/> around a day: today, or the last day of the last term, when
    /// <paramref name="on"/> is null.</summary>
    public Result<ReportingPeriod> Around(ReportPeriodKind kind, DateOnly? on)
    {
        if (WholeAround(kind, on ?? DefaultDay()) is not { } whole || whole.Intersect(_books) is not { } inBooks)
        {
            return new DomainError(LedgerErrors.NoFiscalYear, "on");
        }

        var running = inBooks.Start <= _today && _today < inBooks.End;
        return Readable(running ? new DateRange(inBooks.Start, _today) : inBooks) is { } shown
            ? new ReportingPeriod(kind, whole, shown, Beside(kind, whole.Start, -1), Beside(kind, whole.End, 1))
            : new DomainError(LedgerErrors.OutsideTerm);
    }

    /// <summary>The days from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public Result<ReportingPeriod> Between(DateOnly? from, DateOnly? to)
    {
        var errors = new List<DomainError>();
        if (from is null)
        {
            errors.Add(new DomainError(PeopleErrors.Required, "from"));
        }

        if (to is null)
        {
            errors.Add(new DomainError(PeopleErrors.Required, "to"));
        }

        if (to < from)
        {
            errors.Add(new DomainError(PeopleErrors.EndBeforeStart, "to"));
        }

        if (errors.Count > 0)
        {
            return Result.Failure<ReportingPeriod>(errors);
        }

        var whole = new DateRange(from!.Value, to!.Value);
        if (whole.Intersect(_books) is not { } inBooks)
        {
            return new DomainError(LedgerErrors.NoFiscalYear, whole.End < _books.Start ? "to" : "from");
        }

        return Readable(inBooks) is { } shown
            ? new ReportingPeriod(ReportPeriodKind.Custom, whole, shown, null, null)
            : new DomainError(LedgerErrors.OutsideTerm);
    }

    private DateOnly DefaultDay()
    {
        var day = _terms is { Count: > 0 } ? _terms[^1].End : _today;
        return day < _books.Start ? _books.Start : day;
    }

    private DateRange? WholeAround(ReportPeriodKind kind, DateOnly day)
    {
        if (!SolarHijriCalendar.IsSupported(day))
        {
            return null;
        }

        switch (kind)
        {
            case ReportPeriodKind.FiscalYear:
                return _years.Any(y => y.Contains(day)) ? YearOf(day) : null;
            case ReportPeriodKind.Month:
                var month = SolarHijriCalendar.MonthOf(day);
                return new DateRange(month.First, month.Last);
            case ReportPeriodKind.Season:
                var season = SolarHijriCalendar.SeasonOf(day);
                return new DateRange(season.First, season.Last);
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Days of one's own choice are not around a day.");
        }
    }

    private DateRange? Readable(DateRange days)
    {
        if (_terms is null)
        {
            return days;
        }

        return _terms.Select(t => t.Intersect(days)).LastOrDefault(part => part is not null);
    }

    /// <summary>The day next to <paramref name="edge"/>, when a report can show the period it lies in.</summary>
    private DateOnly? Beside(ReportPeriodKind kind, DateOnly edge, int step)
    {
        var day = edge.AddDays(step);
        return WholeAround(kind, day)?.Intersect(_books) is { } inBooks && Readable(inBooks) is not null ? day : null;
    }
}
