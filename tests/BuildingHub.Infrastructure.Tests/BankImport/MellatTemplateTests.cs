using System.Diagnostics;
using System.Text;
using BuildingHub.Application.BankImport;
using BuildingHub.Application.Common;
using BuildingHub.Domain.BankImport;
using BuildingHub.Domain.Calendar;
using BuildingHub.Domain.Common;
using BuildingHub.Infrastructure.BankImport;
using BuildingHub.Infrastructure.Files;
using ClosedXML.Excel;

namespace BuildingHub.Infrastructure.Tests.BankImport;

/// <summary>Messages and statements of Bank Mellat on the anonymised samples (R-0013 FR-1, FR-3, FR-8, NFR-1).</summary>
public sealed class MellatTemplateTests
{
    private readonly MellatTemplate _template = new();
    private readonly ClosedXmlSpreadsheets _spreadsheets = new();

    [Theory]
    [Trait("AC", "R-0013.AC-1")]
    [Trait("AC", "R-0013.AC-1b")]
    [InlineData("sms-deposit.txt", BankDirection.Deposit, 2_500_000, 31_240_000, "1403/11/08", 9, 41)]
    [InlineData("sms-withdrawal.txt", BankDirection.Withdrawal, 4_350_000, 26_890_000, "1403/11/12", 18, 5)]
    public async Task The_sample_messages_are_read(string file, BankDirection direction, long amount, long balance, string date, int hour, int minute)
    {
        var message = Assert.Single(_template.ReadMessages(Encoding.UTF8.GetString(await SampleAsync(file))));
        Assert.Equal("1234567890", message.AccountNumber);
        Assert.Equal(new BankMovement(Gregorian(date), new TimeOnly(hour, minute), direction, Money.FromRials(amount), Money.FromRials(balance)), message.Movement);
        Assert.Null(message.Reference);
    }

    [Fact]
    public async Task Several_messages_are_read_however_they_were_copied()
    {
        var deposit = Encoding.UTF8.GetString(await SampleAsync("sms-deposit.txt")).Trim();
        var withdrawal = Encoding.UTF8.GetString(await SampleAsync("sms-withdrawal.txt")).Trim();

        // One under the other; with Persian digits and separators, direction marks and Windows line ends; on one line.
        var persian = "\u200F" + new string([.. deposit.Select(c => c is >= '0' and <= '9' ? (char)('۰' + (c - '0')) : c == ',' ? '٬' : c)]).ReplaceLineEndings("  \r\n") + "\u200E";
        var read = _template.ReadMessages($"{withdrawal}\n{persian}\r\n\r\n{deposit.ReplaceLineEndings(" ")}");
        Assert.Equal([26_890_000, 31_240_000, 31_240_000], read.Select(m => m.Movement!.Value.Balance.Rials));
    }

    [Theory]
    [InlineData("مشتری گرامی، رمز پویای خود را به کسی ندهید.")]
    [InlineData("حساب1234567890\nواریز2,500,000\nمانده31,240,000\n03/13/08-09:41")]
    [InlineData("حساب1234567890\nواریز2,500,000\nمانده31,240,000\n03/11/08-24:41")]
    [InlineData("حساب1234567890\nواریز0\nمانده31,240,000\n03/11/08-09:41")]
    [InlineData("حساب1234567890\nواریز9,999,999,999,999,999,999\nمانده31,240,000\n03/11/08-09:41")]
    public async Task What_is_no_message_stays_visible_as_unread(string text)
    {
        var sample = Encoding.UTF8.GetString(await SampleAsync("sms-deposit.txt"));
        var read = _template.ReadMessages($"{text}\n\n{sample}\n\n{text}");
        Assert.Equal([null, 31_240_000, null], read.Select(m => m.Movement?.Balance.Rials));
        Assert.StartsWith(text[..5], read[0].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("حساب")]
    [InlineData("حساب1234567890 واریز")]
    [InlineData("حساب1234567890\nواریز1,1\nمانده")]
    [InlineData("9")]
    [InlineData("حساب999999999999999999999999")]
    [InlineData("\n")]
    [InlineData(" \u200F,")]
    public void Hostile_text_takes_no_time(string piece)
    {
        var text = string.Concat(Enumerable.Repeat(piece, 200_000 / piece.Length));
        var clock = Stopwatch.StartNew();
        Assert.All(_template.ReadMessages(text), m => Assert.Null(m.Movement));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), clock.Elapsed.ToString());
    }

    [Fact]
    [Trait("AC", "R-0013.AC-4")]
    public async Task The_sample_statement_is_read()
    {
        var rows = Statement(_spreadsheets.ReadCsv(await SampleAsync("mellat-statement-sample.csv"), 100).Value);
        Assert.Equal(Enumerable.Range(1, 55), rows.Select(r => r.Number));
        Assert.Equal(35, rows.Count(r => r.Movement!.Value.Direction == BankDirection.Deposit));

        Assert.Equal(new BankMovement(Gregorian("1403/07/19"), new TimeOnly(5, 12), BankDirection.Withdrawal, Money.FromRials(2_500_300), Money.FromRials(34_400_000)), rows[0].Movement);
        Assert.Equal((26, "برداشت بابت انتقال وجه ملت از اینترنت ملت", "0237310171", "928538", null), Told(rows[0]));
        Assert.Equal((54, "واریز به کارت متمرکز از کارت شتاب خودپرداز موسسه", "6037993955926687", "91242", null), Told(rows[5]));
        Assert.Equal((42, "ح بانک ملت", "6104336806953938", "622022", "55862359586"), Told(rows[28]));
        Assert.Equal("پوز 98509781", rows[16].Details!.Counterparty);
        Assert.Null(rows[4].Details!.Counterparty);

        static (int, string?, string?, string?, string?) Told(ReadStatementRow row) =>
            (row.Details!.Second, row.Details.Description, row.Details.Counterparty, row.Details.SerialNumber, row.Details.DepositId);
    }

    [Fact]
    public async Task The_same_statement_as_a_workbook_reads_the_same()
    {
        var csv = _spreadsheets.ReadCsv(await SampleAsync("mellat-statement-sample.csv"), 100).Value;
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("صورتحساب");
        sheet.Cell(1, 1).Value = "صورتحساب بانک ملت";
        foreach (var (row, i) in csv.Select((r, i) => (r, i)))
        {
            for (var c = 0; c < row.Cells.Count; c++)
            {
                // Amounts as quantities, times as times, the rest as text.
                sheet.Cell(i + 3, c + 1).Value = i > 0 && c < 3 ? double.Parse(row[c].Text, System.Globalization.CultureInfo.InvariantCulture)
                    : i > 0 && c == 9 ? TimeSpan.Parse(row[c].Text, System.Globalization.CultureInfo.InvariantCulture)
                    : row[c].Text;
            }
        }

        sheet.Cell(4, 5).Value = 6219869991764996d;
        sheet.Cell(5, 1).Value = "?";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        var (expected, read) = (Statement(csv), Statement(_spreadsheets.Read(stream.ToArray(), null, 100).Value));
        Assert.Equal((null, true), (read[0].Details!.Counterparty, read[0].CounterpartyLost));
        Assert.Equal((2, null), (read[1].Number, read[1].Movement));
        Assert.Equal(expected.Skip(2), read.Skip(2));
        Assert.Equal(expected[0].Movement, read[0].Movement);
    }

    [Fact]
    public void A_file_without_the_columns_says_which_are_missing()
    {
        var other = _spreadsheets.ReadCsv(Encoding.UTF8.GetBytes("شرح,مانده,تاريخ\na,1,1403/01/01"), 10).Value;
        var errors = _template.ReadStatement(other).Errors;
        Assert.All(errors, e => Assert.Equal(BankImportErrors.ColumnMissing, e.Code));
        Assert.Equal(["credit", "debit", "time"], errors.Select(e => e.Field));
        Assert.Equal(BankImportErrors.StatementUnreadable, Assert.Single(_template.ReadStatement([]).Errors).Code);
    }

    private IReadOnlyList<ReadStatementRow> Statement(IReadOnlyList<SheetRow> rows) => _template.ReadStatement(rows).Value;

    private static DateOnly Gregorian(string date) => SolarHijriDate.TryParse(date, out var parsed) ? SolarHijriCalendar.ToGregorian(parsed) : throw new FormatException(date);

    private static Task<byte[]> SampleAsync(string name) => File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), TestContext.Current.CancellationToken);
}
