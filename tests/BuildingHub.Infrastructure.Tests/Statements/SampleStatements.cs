using BuildingHub.Application.Statements;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Rules;
using BuildingHub.Contracts.Treasury;

namespace BuildingHub.Infrastructure.Tests.Statements;

/// <summary>The statement of the prototypes of step 5.0 (prototypes/m5/statement.html) as data. No real building, person or
/// amount.</summary>
internal static class SampleStatements
{
    public const string Building = "برج نمونه";

    public static readonly StatementStyle PersianRials = new(Persian: true, Toman: false, PersianDigits: false, Gregorian: false);
    public static readonly StatementStyle PersianTomans = new(Persian: true, Toman: true, PersianDigits: true, Gregorian: false);
    public static readonly StatementStyle EnglishRials = new(Persian: false, Toman: false, PersianDigits: false, Gregorian: true);

    /// <summary>1405/10/20.</summary>
    public static readonly DateOnly Today = new(2027, 1, 10);

    private static readonly DateOnly FirstOfAzar = new(2026, 11, 22);
    private static readonly DateOnly LastOfAzar = new(2026, 12, 21);

    public static StatementWriter Writer(StatementStyle style, TenureStatement? statement = null) => new(statement ?? Owing(), Building, style);

    public static TenureStatement Owing(int moreDebts = 0)
    {
        var azar = Debt(1, "هزینه‌های آذر 1405", new DateOnly(2027, 1, 1),
            Line("شارژ ماهانه", "Monthly charge", 3_000_000, 3_000_000, Rule("شارژ ماهانه", "Monthly charge", 1), Share(SplitMethod.Equal, 30, 180, 1)),
            Line("واریز به صندوق ذخیره", "Reserve contribution", 500_000, 500_000, null, Share(SplitMethod.Equal, 30, 180, 1)),
            Line("آب", "Water", 1_680_000, 500_000, Rule("قبض آب", "Water bill", 2), Share(SplitMethod.Residents, 120, 480, 4)),
            Line("گاز", "Gas", 3_736_000, 0, Rule("قبض گاز", null, 1), Share(SplitMethod.Area, 2802, 15054, 93.4m), "بر پایهٔ قبض دورهٔ پنجم همراه بانک (شناسهٔ 1234)"),
            Line("آب", "Water", 84_000, 0, Rule("قبض آب", "Water bill", 2), Share(SplitMethod.Residents, 120, 480, 4), kind: DebtKind.Buffer));
        var dey = Debt(2, "شارژ ماهانهٔ دی 1405", new DateOnly(2027, 1, 15),
            Line("شارژ ماهانه", "Monthly charge", 3_000_000, 0, Rule("شارژ ماهانه", "Monthly charge", 1), Share(SplitMethod.Equal, 30, 180, 1)),
            Line("واریز به صندوق ذخیره", "Reserve contribution", 500_000, 0, null, Share(SplitMethod.Equal, 30, 180, 1)));
        IReadOnlyList<StatementDebt> due = [azar, .. Enumerable.Range(0, moreDebts).Select(i => azar with { Debt = new DebtReference(10 + i, null, $"هزینهٔ {i + 1}") })];
        return new TenureStatement(
            new PayerReference(12, 1, "الف-1", TenureKind.Residency, ["سارا نمونه"], new DateOnly(2024, 3, 20), null),
            Today,
            due.Sum(d => d.Left),
            azar.DueDate,
            dey.Left,
            dey.DueDate,
            0,
            due,
            [dey],
            [
                new StatementPayment(5, new DateOnly(2026, 12, 26), PaymentMethod.Card, 4_000_000, 0, [azar.Debt]),
                new StatementPayment(4, new DateOnly(2026, 11, 30), PaymentMethod.BankTransfer, 8_200_000, 200_000, [new DebtReference(3, null, "هزینه‌های آبان 1405")]),
                new StatementPayment(3, new DateOnly(2026, 10, 29), PaymentMethod.Cash, 5_727_000, 5_727_000, []),
                new StatementPayment(2, new DateOnly(2026, 9, 28), PaymentMethod.Card, 5_568_000, 0, [new DebtReference(null, 7, null)]),
            ],
            "https://building.example/sample-tower/statements/12");
    }

    public static TenureStatement NothingDue() => Owing() with { DueNow = 0, DueSince = null, DueNowDebts = [], Upcoming = 0, NextDue = null, UpcomingDebts = [], Credit = 300_005 };

    public static StatementDebt Debt(long id, string name, DateOnly dueDate, params StatementLine[] lines) => new(
        new DebtReference(id, null, name), FirstOfAzar, LastOfAzar, dueDate,
        lines.Sum(l => l.Amount), lines.Sum(l => l.Paid), lines.Sum(l => l.WrittenOff), lines.Sum(l => l.Moved), lines.Sum(l => l.Left), null, lines);

    public static StatementLine Line(
        string fa, string? en, long amount, long paid, ChargeRuleReference? rule, StatementShare? share, string? note = null, DebtKind kind = DebtKind.Charge) =>
        new(kind, new CostCategoryReference(1, fa, en!), FundCode.ResidentOperating, null, amount, paid, 0, 0, amount - paid, rule, share, note);

    public static ChargeRuleReference Rule(string fa, string? en, int version) => new(1, fa, en, 1, version);

    public static StatementShare Share(SplitMethod method, decimal weight, decimal total, decimal value, long rounding = 0) => new(
        new RuleSettings(method, VacancyTreatment.Full, null, Proration.DayBased, 0, 5), 1, weight, total, [new ShareDays(FirstOfAzar, LastOfAzar, value, false)], rounding);
}
