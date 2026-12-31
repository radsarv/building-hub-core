using System.Globalization;
using System.Resources;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Rules;
using BuildingHub.Domain.Calendar;
using BuildingHub.Domain.Common;

namespace BuildingHub.Application.Statements;

/// <summary>The words of a statement in Persian and English, from <c>StatementText.resx</c> and <c>StatementText.fa.resx</c>
/// (FE-19).</summary>
internal sealed class StatementText(StatementStyle style)
{
    private static readonly ResourceManager Resources = new("BuildingHub.Application.Statements.StatementText", typeof(StatementText).Assembly);
    private static readonly CultureInfo Persian = CultureInfo.GetCultureInfo("fa");

    public string this[string name, params object[] values]
    {
        get
        {
            var text = Resources.GetString(name, style.Persian ? Persian : CultureInfo.InvariantCulture)
                ?? throw new InvalidOperationException($"Statement text {name} is missing.");
            return values.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, values);
        }
    }

    public string Unit => this[style.Toman ? "Unit.Irt" : "Unit.Irr"];

    /// <summary>An amount without its unit. An amount in tomans has a decimal when it is not a multiple of ten rials.</summary>
    public string Number(long rials) => style.Toman ? (rials / 10m).ToString("#,0.#", CultureInfo.InvariantCulture) : RialText.Format(rials);

    /// <summary>An amount for a spreadsheet, without separators.</summary>
    public string PlainNumber(long rials) => (style.Toman ? rials / 10m : rials).ToString("0.#", CultureInfo.InvariantCulture);

    public string Amount(long rials) => this["Amount", Number(rials), Unit];

    public string Date(DateOnly date) =>
        !style.Gregorian && SolarHijriCalendar.IsSupported(date) ? SolarHijriCalendar.FromGregorian(date).ToString() : date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Who owes, as the statement's second line: the names, when there are any, and the role.</summary>
    public string Payer(PayerReference payer, DateOnly today)
    {
        var role = this[(payer.To < today ? "Former" : "") + (payer.TenureKind == TenureKind.Ownership ? "Owner" : "Resident")];
        return payer.Payers.Count == 0 ? role : string.Join(this["NameSeparator"], payer.Payers) + " · " + role;
    }

    public string Debt(DebtReference debt)
    {
        var name = debt.Name ?? this["OpeningDebt"];
        return debt.MoveId is null ? name : this["MovedDebt", name];
    }

    /// <summary>What a payment was for.</summary>
    public string For(StatementPayment payment)
    {
        var parts = payment.For.Select(Debt).Distinct().ToList();
        if (payment.Credit > 0)
        {
            parts.Add(this["InAdvance"]);
        }

        return string.Join(this["ListSeparator"], parts);
    }

    /// <summary>The name of a cost line.</summary>
    public string Line(StatementLine line)
    {
        var name = line.Category is { } category ? Pick(category.NameFa, category.NameEn) : this["OpeningDebt"];
        name = line.Kind == DebtKind.Buffer ? this["BufferOf", name] : name;
        return line.Block is { } block ? this["LineOfBlock", name, block.Name] : name;
    }

    /// <summary>Why a line is owed (R-0006 FR-7, R-0008 FR-8): how the share was worked out, the rule and its version, the
    /// manager's note, and what became of the line besides payments. Empty for an opening debt nothing happened to.</summary>
    public string Why(StatementLine line, DateOnly? from, DateOnly? to)
    {
        var parts = new List<string>();
        if (line.Share is { } share && from is { } first && to is { } last)
        {
            parts.AddRange(line.Kind == DebtKind.Buffer ? [this["BufferPart", Plain(share.Settings.BufferPercent)]] : How(share, last.DayNumber - first.DayNumber + 1));
        }

        if (line.Category is not null)
        {
            parts.Add(line.Rule is { VersionNumber: { } version } rule ? this["Rule", Pick(rule.NameFa, rule.NameEn), version] : this["NoRule"]);
        }

        if (line is { Kind: not DebtKind.Buffer, Note: { Length: > 0 } note })
        {
            parts.Add(note);
        }

        if (line.WrittenOff > 0)
        {
            parts.Add(this["WrittenOff", Amount(line.WrittenOff)]);
        }

        if (line.Moved > 0)
        {
            parts.Add(this["MovedOn", Amount(line.Moved)]);
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Where a moved debt came from; null for one that began here.</summary>
    public string? Origin(StatementDebt debt) => debt.Origin is { } origin ? this["Origin", Date(origin.MovedOn), Date(origin.LeftOn)] : null;

    private IEnumerable<string> How(StatementShare share, int days)
    {
        // Only the last day counts when everything goes to whoever is there at the end of the period.
        var counted = share.Settings.Proration == Proration.DayBased ? days : 1;
        var own = share.Days.Sum(d => d.To.DayNumber - d.From.DayNumber + 1);
        var whole = Plain(share.TotalWeight / counted);
        var values = string.Join(this["ListSeparator"], share.Days.Select(d => Plain(d.Value)).Distinct());
        yield return share.Settings.SplitMethod switch
        {
            SplitMethod.Fixed => this["How.Fixed", Amount(share.LineAmount ?? 0)],
            SplitMethod.ManualList => this["How.ManualList"],
            SplitMethod.Equal => this["How.Equal", whole],
            _ => this["How." + share.Settings.SplitMethod, values, whole],
        };
        if (own < counted)
        {
            yield return this["DaysOf", own, counted];
        }

        if (share.Settings is { Vacancy: VacancyTreatment.Percentage, SplitMethod: not SplitMethod.ManualList, VacancyPercent: { } percent } && share.Days.Any(d => d.IsVacant))
        {
            yield return this["Vacant", Plain(percent)];
        }

        if (share.Rounding > 0)
        {
            yield return this["RoundedUp", Amount(share.Rounding)];
        }
    }

    private string Pick(string persian, string? english) => style.Persian || string.IsNullOrWhiteSpace(english) ? persian : english;

    private static string Plain(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
