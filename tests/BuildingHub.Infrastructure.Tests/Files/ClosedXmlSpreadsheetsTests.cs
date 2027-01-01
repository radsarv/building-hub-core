using System.IO.Compression;
using System.Text;
using BuildingHub.Application.Common;
using BuildingHub.Domain.Common;
using BuildingHub.Infrastructure.Files;
using ClosedXML.Excel;

namespace BuildingHub.Infrastructure.Tests.Files;

/// <summary>Reading and writing Excel workbooks, which come from people (R-0020 FR-7).</summary>
public sealed class ClosedXmlSpreadsheetsTests
{
    private const string Sheet = "Sample";
    private readonly ClosedXmlSpreadsheets _spreadsheets = new();

    [Fact]
    public void What_is_written_is_read_back_as_text()
    {
        var file = _spreadsheets.Write(Sheet, true, ["کد", "نام"], [["1", "=1+1"], ["2", ""], ["0100201408", "مینا"]]);

        var rows = _spreadsheets.Read(file, Sheet, 10).Value;
        Assert.Equal([1, 2, 3, 4], rows.Select(r => r.Number));
        Assert.Equal(("کد", "=1+1", "", "0100201408"), (rows[0][0].Text, rows[1][1].Text, rows[2][1].Text, rows[3][0].Text));
        Assert.All(rows.SelectMany(r => r.Cells), c => Assert.Equal(SheetCellKind.Text, c.Kind));

        using var workbook = new XLWorkbook(new MemoryStream(file));
        Assert.True(workbook.Worksheet(Sheet).RightToLeft);
        Assert.Equal("@", workbook.Worksheet(Sheet).Cell(500, 2).Style.NumberFormat.Format);
    }

    [Fact]
    public void Quantities_dates_and_formulas_are_told_apart()
    {
        var file = Workbook(sheet =>
        {
            sheet.Cell(3, 2).Value = 6037991234567890d;
            sheet.Cell(3, 3).Value = 100201408;
            sheet.Cell(3, 4).Value = new DateTime(2027, 1, 1);
            sheet.Cell(3, 5).Value = XLError.DivisionByZero;
            sheet.Cell(3, 6).Value = 1.5;
        });

        var row = Assert.Single(_spreadsheets.Read(file, Sheet, 10).Value);
        Assert.Equal(3, row.Number);
        Assert.Equal(new SheetCell("", SheetCellKind.Text), row[0]);
        Assert.Equal(new SheetCell("6037991234567890", SheetCellKind.Number), row[1]);
        Assert.Equal(new SheetCell("100201408", SheetCellKind.Number), row[2]);
        Assert.Equal([SheetCellKind.Other, SheetCellKind.Other], [row[3].Kind, row[4].Kind]);
        Assert.Equal("1.5", row[5].Text);
        Assert.Equal(new SheetCell("", SheetCellKind.Text), row[99]);
    }

    [Fact]
    public void Files_that_are_not_such_a_workbook_are_refused()
    {
        var good = Workbook(sheet => sheet.Cell(1, 1).Value = "a");
        Assert.Equal(ImportErrors.SheetMissing, Code(_spreadsheets.Read(good, "Another", 10)));
        Assert.Equal(ImportErrors.Unreadable, Code(_spreadsheets.Read([], Sheet, 10)));
        Assert.Equal(ImportErrors.Unreadable, Code(_spreadsheets.Read(Encoding.UTF8.GetBytes("code,name"), Sheet, 10)));
        Assert.Equal(ImportErrors.Unreadable, Code(_spreadsheets.Read(good[..(good.Length / 2)], Sheet, 10)));
        Assert.Equal(ImportErrors.Unreadable, Code(_spreadsheets.Read(Zip("readme.txt", 10), Sheet, 10)));
    }

    [Fact]
    public void A_small_file_that_unpacks_to_a_large_one_is_refused()
    {
        var bomb = Zip("xl/worksheets/sheet1.xml", ClosedXmlSpreadsheets.MaxUnpackedSize + 1);
        Assert.True(bomb.Length < 100_000);
        Assert.Equal(ImportErrors.Unreadable, Code(_spreadsheets.Read(bomb, Sheet, 10)));
    }

    [Fact]
    public void Rows_are_counted_without_the_empty_ones()
    {
        var file = Workbook(sheet =>
        {
            sheet.Cell(1, 1).Value = "a";
            sheet.Cell(1_000_000, 1).Value = "b";
        });
        Assert.Equal([1, 1_000_000], _spreadsheets.Read(file, Sheet, 2).Value.Select(r => r.Number));
        Assert.Equal(ImportErrors.TooManyRows, Code(_spreadsheets.Read(file, Sheet, 1)));
    }

    [Fact]
    public void Csv_is_read_as_text()
    {
        var rows = _spreadsheets.ReadCsv(Encoding.UTF8.GetBytes("\uFEFFکد,نام\r\n\r\n\"1,000\",\"a \"\"b\"\"\nc\"\r\n,\r\n007\r\n"), 3).Value;
        Assert.Equal(["کد", "نام"], rows[0].Cells.Select(c => c.Text));
        Assert.Equal(("1,000", "a \"b\"\nc", "007", ""), (rows[1][0].Text, rows[1][1].Text, rows[2][0].Text, rows[2][1].Text));
        Assert.Equal([1, 3, 5], rows.Select(r => r.Number));
        Assert.Equal("کد", Assert.Single(_spreadsheets.ReadCsv([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("کد")], 1).Value)[0].Text);
        Assert.Empty(_spreadsheets.ReadCsv([], 1).Value);
    }

    [Fact]
    public void What_is_no_csv_is_refused()
    {
        Assert.Equal(ImportErrors.Unreadable, Code(_spreadsheets.ReadCsv([0xC3, 0x28, 0xA0, 0xA1], 10)));
        Assert.Equal(ImportErrors.Unreadable, Code(_spreadsheets.ReadCsv(Encoding.UTF8.GetBytes("a,b\"c\"\n"), 10)));
        Assert.Equal(ImportErrors.TooManyRows, Code(_spreadsheets.ReadCsv(Encoding.UTF8.GetBytes("a\nb\nc"), 2)));
    }

    private static string Code<T>(Result<T> result) => Assert.Single(result.Errors).Code;

    private static byte[] Workbook(Action<IXLWorksheet> fill)
    {
        using var workbook = new XLWorkbook();
        fill(workbook.AddWorksheet(Sheet));
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static byte[] Zip(string name, int size)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            using var entry = archive.CreateEntry(name).Open();
            entry.Write(new byte[size]);
        }

        return stream.ToArray();
    }
}
