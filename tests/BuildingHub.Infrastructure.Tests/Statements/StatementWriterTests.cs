using BuildingHub.Application.Statements;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Rules;

namespace BuildingHub.Infrastructure.Tests.Statements;

/// <summary>The words of a statement in each format (R-0014 FR-2, R-0006 FR-7).</summary>
public sealed class StatementWriterTests
{
    [Fact]
    public void The_text_is_that_of_the_prototype() => Assert.Equal(
        """
        برج نمونه، صورت‌حساب
        سارا نمونه · ساکن، واحد الف-1
        وضع 1405/10/20

        اکنون پرداختنی: 5,000,000 ریال
        - هزینه‌های آذر 1405: 5,000,000 ریال، مهلت 1405/10/11

        سررسید نشده: 3,500,000 ریال
        - شارژ ماهانهٔ دی 1405: 3,500,000 ریال، مهلت 1405/10/25

        آخرین پرداخت: 4,000,000 ریال، 1405/10/05
        صورت‌حساب زنده: https://building.example/sample-tower/statements/12

        """.ReplaceLineEndings("\n"),
        SampleStatements.Writer(SampleStatements.PersianRials).Text());

    [Fact]
    public void The_text_follows_language_unit_and_calendar_and_keeps_western_digits()
    {
        var english = SampleStatements.Writer(SampleStatements.EnglishRials with { Toman = true }).Text();
        Assert.Contains("- هزینه‌های آذر 1405: 500,000 IRT, due 2027-01-01\n", english, StringComparison.Ordinal);
        var persian = SampleStatements.Writer(SampleStatements.PersianTomans, SampleStatements.NothingDue()).Text();
        Assert.Contains("پیش‌پرداخت: 30,000.5 تومان\n", persian, StringComparison.Ordinal);
        Assert.DoesNotContain(persian, c => c is >= '۰' and <= '۹');
    }

    [Fact]
    public void Every_line_names_its_share_and_rule_version()
    {
        var rows = SampleStatements.Writer(SampleStatements.EnglishRials).Document().Tables[0].Groups[0];
        Assert.Equal(
            [
                null,
                "Equally among 6 apartments · Rule “Monthly charge”, version 1",
                "Equally among 6 apartments · No rule, the manager's decision",
                "4 of 16 people · Rule “Water bill”, version 2",
                "93.4 of 501.8 square metres · Rule “قبض گاز”, version 1 · بر پایهٔ قبض دورهٔ پنجم همراه بانک (شناسهٔ 1234)",
                "5% of the share · Rule “Water bill”, version 2",
            ],
            rows.Select(r => r.Note));
        Assert.Equal("Collection buffer, Water", rows[^1].Cells[0]);
    }

    [Fact]
    public void A_line_tells_days_vacancy_rounding_and_what_was_written_off_or_moved()
    {
        var share = SampleStatements.Share(SplitMethod.Fixed, 5, 100, 1, rounding: 40);
        share = share with
        {
            LineAmount = 900,
            Settings = share.Settings with { Vacancy = VacancyTreatment.Percentage, VacancyPercent = 50 },
            Days = [share.Days[0] with { To = share.Days[0].From.AddDays(9), IsVacant = true }],
        };
        var line = SampleStatements.Line("الف", "A", 1_000, 100, null, share) with { WrittenOff = 200, Moved = 300, Left = 400, Block = new BlockReference(1, "B") };
        var row = Rows(line)[1];
        Assert.Equal("A (block B)", row.Cells[0]);
        Assert.Equal(
            "900 IRR per apartment · 10 of 30 days · Vacant: 50% · Rounded up by 40 IRR · No rule, the manager's decision · 200 IRR written off · 300 IRR moved to someone else",
            row.Note);
        Assert.Equal(["1,000", "100", "400"], row.Cells.Skip(1));
    }

    [Fact]
    public void An_opening_debt_has_a_name_and_no_rule()
    {
        var line = SampleStatements.Line("", null, 10, 0, null, null) with { Kind = DebtKind.Opening, Category = null };
        var debt = SampleStatements.Debt(1, "", SampleStatements.Today, line) with { Debt = new DebtReference(null, 7, null), From = null, To = null };
        var rows = SampleStatements.Writer(SampleStatements.EnglishRials, SampleStatements.Owing() with { DueNowDebts = [debt] }).Document().Tables[0].Groups[0];
        Assert.Equal("Opening debt, due 2027-01-10", rows[0].Cells[0]);
        Assert.Equal(("Opening debt", ""), (rows[1].Cells[0], rows[1].Note));
    }

    [Fact]
    public void The_picture_leaves_out_what_a_phone_cannot_show()
    {
        var picture = SampleStatements.Writer(SampleStatements.EnglishRials, SampleStatements.Owing(moreDebts: 9)).Picture();
        Assert.Equal((8, "and 2 more, together 10,000,000 IRR"), (picture.Sections[0].Items.Count, picture.Sections[0].More));
        Assert.Equal(3, picture.Sections[^1].Items.Count);
        Assert.Equal("50,000,000 IRR", picture.DueNow.Amount);
    }

    [Fact]
    public void The_csv_has_a_row_per_debt_credit_and_payment()
    {
        var csv = SampleStatements.Writer(SampleStatements.EnglishRials, SampleStatements.Owing() with { Credit = 70 }).Csv();
        var lines = csv.Split("\r\n");
        Assert.Equal("Date,Kind,Description,Due,Amount (IRR),Paid (IRR),Left (IRR),Lines and rules", lines[0]);
        Assert.StartsWith("2027-01-10,Due now,هزینه‌های آذر 1405,2027-01-01,9000000,4000000,5000000,\"Monthly charge 3,000,000 (Equally among 6 apartments · Rule “Monthly charge”, version 1); ", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("2027-01-10,Upcoming,", lines[2], StringComparison.Ordinal);
        Assert.Equal("2027-01-10,Credit,Kept by the building,,70,,,", lines[3]);
        Assert.Equal("2026-11-30,Payment,\"هزینه‌های آبان 1405, In advance\",,8200000,,,", lines[5]);
        Assert.Equal((9, ""), (lines.Length, lines[^1]));
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData(" =1+1", "' =1+1")]
    [InlineData("+98", "'+98")]
    [InlineData("-2", "'-2")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\t=1", "'\t=1")]
    [InlineData("=\"a\",b", "\"'=\"\"a\"\",b\"")]
    [InlineData("a \"b\"", "\"a \"\"b\"\"\"")]
    [InlineData("a\nb", "\"a\nb\"")]
    [InlineData("1404-1", "1404-1")]
    [InlineData("", "")]
    public void A_cell_is_quoted_and_never_a_formula(string value, string expected) => Assert.Equal(expected, StatementWriter.Cell(value));

    private static IReadOnlyList<StatementRow> Rows(Contracts.Reports.StatementLine line) => SampleStatements.Writer(
        SampleStatements.EnglishRials, SampleStatements.Owing() with { DueNowDebts = [SampleStatements.Debt(1, "x", SampleStatements.Today, line)] }).Document().Tables[0].Groups[0];
}
