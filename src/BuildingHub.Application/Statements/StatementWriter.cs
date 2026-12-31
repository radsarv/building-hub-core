using System.Text;
using BuildingHub.Contracts.Reports;

namespace BuildingHub.Application.Statements;

/// <summary>Writes a statement in one style: as the picture and the A4 document that are drawn, as text and as CSV
/// (prototypes/m5/statement-picture.html, statement-a4.html and statement.html).</summary>
internal sealed class StatementWriter(TenureStatement statement, string building, StatementStyle style)
{
    /// <summary>A longer list would not be read on a phone; the page of the statement has all of it.</summary>
    public const int DebtsInPicture = 8;

    public const int PaymentsInPicture = 3;

    private readonly StatementText _text = new(style);

    private string Title => _text["Title", statement.Payer.Apartment];

    private string Payer => _text.Payer(statement.Payer, statement.AsOf);

    public StatementPicture Picture()
    {
        var sections = new List<StatementPictureSection>();
        AddDebts(null, statement.DueNowDebts);
        AddDebts(_text["Upcoming"], statement.UpcomingDebts);
        if (statement.Credit > 0)
        {
            sections.Add(new StatementPictureSection(_text["Credit"], [new StatementFigure(_text["KeptByBuilding"], _text.Amount(statement.Credit))]));
        }

        if (statement.Payments.Count > 0)
        {
            sections.Add(new StatementPictureSection(
                _text["LastPayments"], [.. statement.Payments.Take(PaymentsInPicture).Select(p => new StatementFigure(_text.Date(p.PaidOn), _text.Amount(p.Amount)))]));
        }

        return new StatementPicture(
            style.Persian,
            building,
            Title,
            Payer,
            _text["AsOf", _text.Date(statement.AsOf)],
            new StatementFigure(_text["DueNow"], _text.Amount(statement.DueNow), statement.DueNow == 0 ? _text["NothingDue"] : null),
            statement.DueNow > 0,
            sections,
            statement.Link is { } link ? new StatementLink(link, _text["LinkTitle"], _text["LinkHint"]) : null,
            style.PersianDigits);

        void AddDebts(string? heading, IReadOnlyList<StatementDebt> debts)
        {
            if (debts.Count == 0)
            {
                return;
            }

            var rest = debts.Skip(DebtsInPicture).ToList();
            sections.Add(new StatementPictureSection(
                heading,
                [.. debts.Take(DebtsInPicture).Select(d => new StatementFigure(_text.Debt(d.Debt), _text.Amount(d.Left), _text["Due", _text.Date(d.DueDate)]))],
                rest.Count == 0 ? null : _text["More", rest.Count, _text.Amount(rest.Sum(d => d.Left))]));
        }
    }

    public StatementDocument Document()
    {
        var tables = new List<StatementTable>();
        AddDebts(_text["DueNow"], statement.DueNowDebts);
        AddDebts(_text["Upcoming"], statement.UpcomingDebts);
        if (statement.Payments.Count > 0)
        {
            tables.Add(new StatementTable(
                _text["LastPayments"],
                [new(_text["ColumnDate"], 1f, false), new(_text["ColumnFor"], 3.6f, false), new(_text["ColumnAmount"], 1.2f, true)],
                [.. statement.Payments.Select(p => (IReadOnlyList<StatementRow>)[new StatementRow([_text.Date(p.PaidOn), _text.For(p), _text.Number(p.Amount)])])]));
        }

        return new StatementDocument(
            style.Persian,
            building,
            Title,
            _text["AsOfInUnit", _text.Date(statement.AsOf), _text.Unit],
            tables,
            _text["Footer", _text.Date(statement.AsOf)],
            _text["PageLabel"],
            Payer,
            [
                new StatementFigure(_text["DueNow"], _text.Number(statement.DueNow)),
                new StatementFigure(_text["Upcoming"], _text.Number(statement.Upcoming)),
                new StatementFigure(_text["Credit"], _text.Number(statement.Credit)),
            ],
            statement.Link,
            style.PersianDigits);

        void AddDebts(string heading, IReadOnlyList<StatementDebt> debts)
        {
            if (debts.Count == 0)
            {
                return;
            }

            tables.Add(new StatementTable(
                heading,
                [new(_text["ColumnItem"], 3.4f, false), new(_text["ColumnAmount"], 1f, true), new(_text["ColumnPaid"], 1f, true), new(_text["ColumnLeft"], 1f, true)],
                [.. debts.Select(Group)],
                [_text["Total"], .. Amounts(debts.Sum(d => d.Amount), debts.Sum(d => d.Paid), debts.Sum(d => d.Left))]));
        }

        IReadOnlyList<StatementRow> Group(StatementDebt debt) =>
        [
            new StatementRow([_text["DebtDue", _text.Debt(debt.Debt), _text.Date(debt.DueDate)], .. Amounts(debt.Amount, debt.Paid, debt.Left)], _text.Origin(debt), IsGroupHead: true),
            .. debt.Lines.Select(l => new StatementRow([_text.Line(l), .. Amounts(l.Amount, l.Paid, l.Left)], _text.Why(l, debt.From, debt.To))),
        ];

        IEnumerable<string> Amounts(params long[] rials) => rials.Select(_text.Number);
    }

    public string Text()
    {
        var lines = new List<string>
        {
            _text["TextTitle", building],
            _text["TextPayer", Payer, statement.Payer.Apartment],
            _text["AsOf", _text.Date(statement.AsOf)],
            "",
        };
        AddDebts("DueNow", statement.DueNow, statement.DueNowDebts);
        if (statement.UpcomingDebts.Count > 0)
        {
            lines.Add("");
            AddDebts("Upcoming", statement.Upcoming, statement.UpcomingDebts);
        }

        lines.Add("");
        if (statement.Credit > 0)
        {
            lines.Add(_text["TextFigure", _text["Credit"], _text.Amount(statement.Credit)]);
        }

        if (statement.Payments.Count > 0)
        {
            lines.Add(_text["LastPayment", _text.Amount(statement.Payments[0].Amount), _text.Date(statement.Payments[0].PaidOn)]);
        }

        if (statement.Link is { } link)
        {
            lines.Add(_text["TextLink", link]);
        }

        return string.Join('\n', lines).TrimEnd() + "\n";

        void AddDebts(string name, long rials, IReadOnlyList<StatementDebt> debts)
        {
            lines.Add(_text["TextFigure", _text[name], _text.Amount(rials)]);
            lines.AddRange(debts.Select(d => _text["TextDebt", _text.Debt(d.Debt), _text.Amount(d.Left), _text.Date(d.DueDate)]));
        }
    }

    /// <summary>One row per debt, credit and payment, so that a column can be summed; the cost lines of a debt with their rules
    /// are in its last cell.</summary>
    public string Csv()
    {
        var csv = new StringBuilder();
        Row(_text["CsvDate"], _text["CsvKind"], _text["CsvItem"], _text["CsvDue"], _text["CsvAmount", _text.Unit], _text["CsvPaid", _text.Unit], _text["CsvLeft", _text.Unit], _text["CsvLines"]);
        foreach (var (kind, debt) in statement.DueNowDebts.Select(d => ("KindDueNow", d)).Concat(statement.UpcomingDebts.Select(d => ("KindUpcoming", d))))
        {
            Row(
                _text.Date(statement.AsOf), _text[kind], _text.Debt(debt.Debt), _text.Date(debt.DueDate),
                _text.PlainNumber(debt.Amount), _text.PlainNumber(debt.Paid), _text.PlainNumber(debt.Left),
                string.Join("; ", debt.Lines.Select(l => LineOf(l, debt))));
        }

        if (statement.Credit > 0)
        {
            Row(_text.Date(statement.AsOf), _text["KindCredit"], _text["KeptByBuilding"], "", _text.PlainNumber(statement.Credit), "", "", "");
        }

        foreach (var payment in statement.Payments)
        {
            Row(_text.Date(payment.PaidOn), _text["KindPayment"], _text.For(payment), "", _text.PlainNumber(payment.Amount), "", "", "");
        }

        return csv.ToString();

        string LineOf(StatementLine line, StatementDebt debt) => _text.Why(line, debt.From, debt.To) is { Length: > 0 } why
            ? _text["CsvLine", _text.Line(line), _text.Number(line.Amount), why]
            : _text["CsvLineShort", _text.Line(line), _text.Number(line.Amount)];

        void Row(params string[] cells) => csv.AppendJoin(',', cells.Select(Cell)).Append("\r\n");
    }

    /// <summary>A cell of the CSV. A text that a spreadsheet would run as a formula gets an apostrophe before it: names of charges
    /// are free text.</summary>
    internal static string Cell(string value)
    {
        var safe = value.Length > 0 && value.TrimStart() is ['=' or '+' or '-' or '@', ..] || value is ['\t' or '\r' or '\n', ..] ? "'" + value : value;
        return safe.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : safe;
    }
}
