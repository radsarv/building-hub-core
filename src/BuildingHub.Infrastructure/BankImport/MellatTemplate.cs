using System.Globalization;
using System.Text.RegularExpressions;
using BuildingHub.Application.BankImport;
using BuildingHub.Application.Common;
using BuildingHub.Domain.BankImport;
using BuildingHub.Domain.Calendar;
using BuildingHub.Domain.Common;

namespace BuildingHub.Infrastructure.BankImport;

/// <summary>Messages and statements of Bank Mellat (R-0013 FR-1, FR-3). Their formats are described, with anonymised samples, in
/// <c>tests/Fixtures/README.md</c>.</summary>
public sealed partial class MellatTemplate : IBankTemplate
{
    /// <summary>Messages write years with two digits.</summary>
    private const int Century = 1400;

    /// <summary>A title may stand above the header of a statement.</summary>
    private const int RowsBeforeHeader = 10;

    /// <summary>The digits of a quantity that Excel keeps.</summary>
    private const int SheetNumberDigits = 15;

    public string BankNameEn => "Bank Mellat";

    public IReadOnlyList<ReadMessage> ReadMessages(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normal = Lines(text);
        var read = new List<ReadMessage>();
        var end = 0;
        try
        {
            foreach (Match match in Message().Matches(normal))
            {
                AddUnread(normal[end..match.Index]);
                read.Add(Read(match));
                end = match.Index + match.Length;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Nothing a bank sends takes that long; what is left is shown as unread.
        }

        AddUnread(normal[end..]);
        return read;

        void AddUnread(string between) => read.AddRange(
            between.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(piece => new ReadMessage(piece)));
    }

    public Result<IReadOnlyList<ReadStatementRow>> ReadStatement(IReadOnlyList<SheetRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var headers = rows.Take(RowsBeforeHeader).Select(r => (r.Number, Columns: Columns.Of(r))).ToList();
        if (headers.Count == 0)
        {
            return new DomainError(BankImportErrors.StatementUnreadable);
        }

        // Without a whole header, the row that comes nearest to one tells what is missing.
        var (number, columns) = headers.MinBy(h => h.Columns.Missing.Count);
        return columns.Missing.Count > 0
            ? Result.Failure<IReadOnlyList<ReadStatementRow>>([.. columns.Missing.Select(m => new DomainError(BankImportErrors.ColumnMissing, m))])
            : Result.Success<IReadOnlyList<ReadStatementRow>>([.. rows.Where(r => r.Number > number).Select(r => Read(r, r.Number - number, columns))]);
    }

    /// <summary>The account; the direction and amount; the balance after it; the day and minute. Every part is bounded, so the time
    /// it takes grows with the text only (NFR-1).</summary>
    [GeneratedRegex(
        "حساب ?(?<account>[0-9]{5,24})[ \\n]{1,2}(?<direction>واریز|برداشت) ?(?<amount>[0-9,]{1,25})[ \\n]{1,2}مانده ?(?<balance>[0-9,]{1,25})[ \\n]{1,2}(?<date>[0-9]{2}/[0-9]{2}/[0-9]{2})-(?<time>[0-9]{2}:[0-9]{2})(?![0-9])",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 100)]
    private static partial Regex Message();

    private static ReadMessage Read(Match message)
    {
        var direction = message.Groups["direction"].Value == "واریز" ? BankDirection.Deposit : BankDirection.Withdrawal;
        return Rials(message.Groups["amount"].Value) is { } amount && BankTransaction.IsAmount(amount)
            && Rials(message.Groups["balance"].Value) is { } balance && BankTransaction.IsBalance(balance)
            && SolarHijriDate.TryParse((Century / 100).ToString(CultureInfo.InvariantCulture) + message.Groups["date"].Value, out var date)
            && TimeOnly.TryParseExact(message.Groups["time"].Value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? new ReadMessage(message.Value, message.Groups["account"].Value, new BankMovement(SolarHijriCalendar.ToGregorian(date), time, direction, amount, balance))
            : new ReadMessage(message.Value);
    }

    private static ReadStatementRow Read(SheetRow row, int number, Columns columns)
    {
        if (Rials(Text(row[columns.Credit])) is not { } credit
            || Rials(Text(row[columns.Debit])) is not { } debit
            || credit.IsZero == debit.IsZero
            || !BankTransaction.IsAmount(credit + debit)
            || Text(row[columns.Balance]) is not { Length: > 0 } written || Rials(written) is not { } balance || !BankTransaction.IsBalance(balance)
            || !SolarHijriDate.TryParse(Text(row[columns.Date]), out var date)
            || !TimeOnly.TryParseExact(Text(row[columns.Time]), ["H:mm:ss", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return new ReadStatementRow(number);
        }

        var counterparty = row[columns.Counterparty];
        var lost = counterparty.Kind == SheetCellKind.Number && counterparty.Text.Length > SheetNumberDigits;
        var deposit = Text(row[columns.DepositId]);
        return new ReadStatementRow(
            number,
            new BankMovement(SolarHijriCalendar.ToGregorian(date), time, credit.IsZero ? BankDirection.Withdrawal : BankDirection.Deposit, credit + debit, balance),
            BankDetails.Of(time.Second, row[columns.Description].Text, lost ? null : counterparty.Text, Text(row[columns.Serial]), deposit == "0" ? null : deposit))
        {
            CounterpartyLost = lost,
        };
    }

    /// <summary>An amount with commas; an empty cell is zero. Null when it is something else.</summary>
    private static Money? Rials(string text)
    {
        var digits = text.Replace(",", "", StringComparison.Ordinal);
        return digits.Length == 0
            ? Money.Zero
            : long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var rials) ? Money.FromRials(rials) : null;
    }

    private static string Text(SheetCell cell) => Visible(cell.Text);

    /// <summary>Persian letters, Western digits and commas, without the direction marks and half-spaces that come along when text is
    /// copied (FR-8).</summary>
    private static string Visible(string text) => new(
        [.. (PersianText.Clean(text) ?? "").Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.Format).Select(c => c == '\u066C' ? ',' : c)]);

    /// <summary>The text with one space between words, and at most one empty line between lines.</summary>
    private static string Lines(string text)
    {
        var lines = Visible(text).ReplaceLineEndings("\n").Split('\n')
            .Select(l => string.Join(' ', l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .ToList();
        return string.Join('\n', lines.Where((l, i) => l.Length > 0 || (i > 0 && lines[i - 1].Length > 0)));
    }

    /// <summary>Where the columns of a statement are, whatever their order.</summary>
    private sealed record Columns(
        int Balance, int Credit, int Debit, int Date, int Time, int Description, int Counterparty, int Serial, int DepositId)
    {
        /// <summary>The fields without which no movement can be read.</summary>
        public IReadOnlyList<string> Missing { get; } =
        [
            .. new[] { ("balance", Balance), ("credit", Credit), ("debit", Debit), ("date", Date), ("time", Time) }.Where(c => c.Item2 < 0).Select(c => c.Item1),
        ];

        public static Columns Of(SheetRow row)
        {
            var names = row.Cells.Select(c => PersianText.SearchKey(c.Text)).ToList();
            return new Columns(
                Find("مانده"),
                Find("مبلغ گردش بستانکار"),
                Find("مبلغ گردش بدهکار"),
                Find("تاریخ"),
                Find("زمان"),
                Find("شرح"),
                Find("واریز کننده/ ذیتفع"),
                Find("شماره سریال"),
                Find("شناسه واریز"));

            int Find(string header) => names.IndexOf(PersianText.SearchKey(header));
        }
    }
}
