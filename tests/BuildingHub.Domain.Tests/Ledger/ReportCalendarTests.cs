using BuildingHub.Domain.Calendar;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;

namespace BuildingHub.Domain.Tests.Ledger;

/// <summary>The periods of reports (R-0014 FR-4). The books start on 15 Mehr 1403; from 1 Mehr 1405 on, years start on 1 Mehr, so
/// the first half of 1405 is a gap-filler period. Today is 20 Azar 1405, unless a test says otherwise.</summary>
public sealed class ReportCalendarTests
{
    private static readonly DateRange[] Years =
    [
        Days(1403, 7, 15, 1403, 12, 30), Days(1404, 1, 1, 1404, 12, 29), Days(1405, 1, 1, 1405, 6, 31), Days(1405, 7, 1, 1406, 6, 31), Days(1406, 7, 1, 1407, 6, 31),
    ];

    private static readonly DateOnly Today = Jalali(1405, 9, 20);

    [Fact]
    public void Without_a_choice_it_is_the_fiscal_year_up_to_today()
    {
        var period = new ReportCalendar(Years, Today).Around(ReportPeriodKind.FiscalYear, null).Value;

        Assert.Equal((Years[3], new DateRange(Jalali(1405, 7, 1), Today)), (period.Whole, period.Shown));
        Assert.Equal((Jalali(1405, 6, 31), Jalali(1406, 7, 1)), (period.Previous, period.Next));
    }

    [Fact]
    public void A_month_and_a_season_are_those_of_the_official_calendar_whatever_day_years_start_on()
    {
        var calendar = new ReportCalendar(Years, Today);

        // 1403 is a leap year.
        Assert.Equal(Days(1403, 12, 1, 1403, 12, 30), calendar.Around(ReportPeriodKind.Month, Jalali(1403, 12, 5)).Value.Shown);
        Assert.Equal(Days(1403, 10, 1, 1403, 12, 30), calendar.Around(ReportPeriodKind.Season, Jalali(1403, 12, 5)).Value.Shown);
        Assert.Equal(Days(1405, 4, 1, 1405, 6, 31), calendar.Around(ReportPeriodKind.Season, Jalali(1405, 6, 31)).Value.Shown);
        var month = calendar.Around(ReportPeriodKind.Month, Today).Value;
        Assert.Equal((Days(1405, 9, 1, 1405, 9, 30), Days(1405, 9, 1, 1405, 9, 20)), (month.Whole, month.Shown));
        Assert.Equal((Jalali(1405, 8, 30), Jalali(1405, 10, 1)), (month.Previous, month.Next));
    }

    [Fact]
    public void A_gap_filler_period_is_one_of_the_years()
    {
        var gap = new ReportCalendar(Years, Today).Around(ReportPeriodKind.FiscalYear, Jalali(1405, 3, 1)).Value;

        Assert.Equal((Years[2], Years[2]), (gap.Whole, gap.Shown));
    }

    [Fact]
    public void A_report_starts_with_the_books_and_ends_with_the_last_year_that_takes_entries()
    {
        var calendar = new ReportCalendar(Years, Today);

        var first = calendar.Around(ReportPeriodKind.Month, Jalali(1403, 7, 2)).Value;
        Assert.Equal((Days(1403, 7, 1, 1403, 7, 30), Days(1403, 7, 15, 1403, 7, 30), null), (first.Whole, first.Shown, first.Previous));
        Assert.Null(calendar.Around(ReportPeriodKind.FiscalYear, Jalali(1406, 7, 1)).Value.Next);
        Assert.Equal(Days(1403, 7, 15, 1407, 6, 31), calendar.Between(Jalali(1400, 1, 1), Jalali(1410, 1, 1)).Value.Shown);

        AssertRefused(calendar.Around(ReportPeriodKind.Month, Jalali(1403, 6, 31)), LedgerErrors.NoFiscalYear, "on");
        AssertRefused(calendar.Around(ReportPeriodKind.FiscalYear, Jalali(1403, 7, 14)), LedgerErrors.NoFiscalYear, "on");
        AssertRefused(calendar.Around(ReportPeriodKind.Season, DateOnly.MaxValue), LedgerErrors.NoFiscalYear, "on");
        AssertRefused(calendar.Between(Jalali(1403, 1, 1), Jalali(1403, 7, 14)), LedgerErrors.NoFiscalYear, "to");
        AssertRefused(calendar.Between(Jalali(1407, 7, 1), Jalali(1407, 7, 2)), LedgerErrors.NoFiscalYear, "from");
    }

    [Fact]
    public void Days_of_ones_own_choice_stay_as_they_are()
    {
        var calendar = new ReportCalendar(Years, Today);

        // Also when they run past today: an entry can be dated ahead.
        var chosen = calendar.Between(Jalali(1405, 9, 1), Jalali(1405, 10, 5)).Value;
        Assert.Equal((Days(1405, 9, 1, 1405, 10, 5), null, null), (chosen.Shown, chosen.Previous, chosen.Next));
        AssertRefused(calendar.Between(Today, Today.AddDays(-1)), "validation.end_before_start", "to");
        Assert.Equal(["from", "to"], calendar.Between(null, null).Errors.Select(e => e.Field));
    }

    [Fact]
    public void A_period_ahead_is_shown_whole_and_one_that_ends_today_too()
    {
        Assert.Equal(Days(1406, 1, 1, 1406, 1, 31), new ReportCalendar(Years, Today).Around(ReportPeriodKind.Month, Jalali(1406, 1, 1)).Value.Shown);
        Assert.Equal(Days(1405, 9, 1, 1405, 9, 30), new ReportCalendar(Years, Jalali(1405, 9, 30)).Around(ReportPeriodKind.Month, null).Value.Shown);
        Assert.Equal(Years[0], new ReportCalendar([Years[0]], Jalali(1403, 7, 1)).Around(ReportPeriodKind.FiscalYear, null).Value.Shown);
    }

    [Fact]
    [Trait("AC", "R-0004.AC-2")]
    public void A_past_manager_gets_the_days_of_their_latest_term_that_fits()
    {
        DateRange[] terms = [Days(1403, 7, 15, 1404, 2, 10), Days(1404, 6, 5, 1404, 6, 31)];
        var calendar = new ReportCalendar(Years, Today, terms);

        Assert.Equal(terms[1], calendar.Around(ReportPeriodKind.FiscalYear, null).Value.Shown);
        Assert.Equal(terms[1], calendar.Between(Jalali(1403, 7, 15), Today).Value.Shown);
        var last = calendar.Around(ReportPeriodKind.Month, null).Value;
        Assert.Equal((terms[1], null, null), (last.Shown, last.Previous, last.Next));
        var month = calendar.Around(ReportPeriodKind.Month, Jalali(1404, 2, 20)).Value;
        Assert.Equal((Days(1404, 2, 1, 1404, 2, 10), Jalali(1404, 1, 31), null), (month.Shown, month.Previous, month.Next));
        AssertRefused(calendar.Around(ReportPeriodKind.Month, Jalali(1404, 3, 1)), LedgerErrors.OutsideTerm, null);
        AssertRefused(calendar.Between(Jalali(1404, 7, 1), Today), LedgerErrors.OutsideTerm, null);
        AssertRefused(new ReportCalendar(Years, Today, []).Around(ReportPeriodKind.Month, null), LedgerErrors.OutsideTerm, null);
    }

    private static void AssertRefused(Result<ReportingPeriod> result, string code, string? field)
    {
        var error = Assert.Single(result.Errors);
        Assert.Equal((code, field), (error.Code, error.Field));
    }

    private static DateRange Days(int year, int month, int day, int toYear, int toMonth, int toDay) => new(Jalali(year, month, day), Jalali(toYear, toMonth, toDay));

    private static DateOnly Jalali(int year, int month, int day) => SolarHijriCalendar.ToGregorian(SolarHijriDate.Create(year, month, day));
}
