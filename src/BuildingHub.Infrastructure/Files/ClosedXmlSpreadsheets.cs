using System.Globalization;
using System.IO.Compression;
using System.Text;
using BuildingHub.Application.Common;
using BuildingHub.Domain.Common;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;

namespace BuildingHub.Infrastructure.Files;

/// <summary>Excel workbooks with ClosedXML, and CSV with CsvHelper (ADR 0016). Uploads are at most 5 MB, but a zip can unpack to much more, so
/// what it holds is measured before the library reads it.</summary>
public sealed class ClosedXmlSpreadsheets : ISpreadsheets
{
    /// <summary>A sheet of 10,000 rows unpacks to about 2 MB.</summary>
    internal const int MaxUnpackedSize = 20 * 1024 * 1024;

    private const int MaxColumns = 50;

    public Result<IReadOnlyList<SheetRow>> Read(byte[] content, string? sheet, int maxRows)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            if (!UnpacksWithinLimit(content))
            {
                return new DomainError(ImportErrors.Unreadable);
            }

            using var stream = new MemoryStream(content, writable: false);
            using var workbook = new XLWorkbook(stream);
            var worksheet = workbook.Worksheets.FirstOrDefault(w => sheet is null || string.Equals(w.Name, sheet, StringComparison.OrdinalIgnoreCase));
            if (worksheet is null)
            {
                return new DomainError(ImportErrors.SheetMissing);
            }

            var rows = new List<SheetRow>();
            foreach (var row in worksheet.RowsUsed(XLCellsUsedOptions.Contents))
            {
                if (rows.Count == maxRows)
                {
                    return new DomainError(ImportErrors.TooManyRows);
                }

                var columns = Math.Min(row.LastCellUsed(XLCellsUsedOptions.Contents)?.Address.ColumnNumber ?? 0, MaxColumns);
                rows.Add(new SheetRow(row.RowNumber(), [.. Enumerable.Range(1, columns).Select(c => Cell(row.Cell(c)))]));
            }

            return rows;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The library has no exception of its own for a damaged file, one with a password or one that is not a workbook.
            return new DomainError(ImportErrors.Unreadable);
        }
    }

    public Result<IReadOnlyList<SheetRow>> ReadCsv(byte[] content, int maxRows)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            // Bytes that are not text throw instead of becoming question marks.
            using var reader = new StreamReader(
                new MemoryStream(content, writable: false), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            using var parser = new CsvParser(reader, new CsvConfiguration(CultureInfo.InvariantCulture) { Delimiter = ",", IgnoreBlankLines = false });
            var rows = new List<SheetRow>();
            while (parser.Read())
            {
                var cells = (parser.Record ?? []).Take(MaxColumns).ToArray();
                if (cells.All(string.IsNullOrWhiteSpace))
                {
                    continue;
                }

                if (rows.Count == maxRows)
                {
                    return new DomainError(ImportErrors.TooManyRows);
                }

                rows.Add(new SheetRow(parser.Row, [.. cells.Select(c => new SheetCell(c, SheetCellKind.Text))]));
            }

            return rows;
        }
        catch (Exception e) when (e is CsvHelperException or DecoderFallbackException)
        {
            return new DomainError(ImportErrors.Unreadable);
        }
    }

    public byte[] Write(string sheet, bool rightToLeft, IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);
        using var workbook = new XLWorkbook();
        var worksheet = workbook.AddWorksheet(sheet);
        worksheet.RightToLeft = rightToLeft;
        for (var column = 1; column <= headers.Count; column++)
        {
            // Text, so that a card typed here keeps its 16 digits and an account its first zeros.
            worksheet.Column(column).Style.NumberFormat.Format = "@";
            worksheet.Column(column).Width = 30;
            worksheet.Cell(1, column).SetValue(headers[column - 1]).Style.Font.Bold = true;
        }

        for (var row = 0; row < rows.Count; row++)
        {
            for (var column = 0; column < rows[row].Count; column++)
            {
                if (rows[row][column].Length > 0)
                {
                    worksheet.Cell(row + 2, column + 1).SetValue(rows[row][column]);
                }
            }
        }

        worksheet.SheetView.FreezeRows(1);
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static SheetCell Cell(IXLCell cell)
    {
        var value = cell.HasFormula ? cell.CachedValue : cell.Value;
        return value.Type switch
        {
            XLDataType.Blank => new SheetCell("", SheetCellKind.Text),
            XLDataType.Text => new SheetCell(value.GetText(), SheetCellKind.Text),
            XLDataType.Number => new SheetCell(Digits(value.GetNumber()), SheetCellKind.Number),
            _ => new SheetCell(value.ToString(CultureInfo.InvariantCulture), SheetCellKind.Other),
        };
    }

    /// <summary>A whole number with all its digits, not as 6.0E+15.</summary>
    private static string Digits(double number) =>
        number == Math.Floor(number) && Math.Abs(number) < 1e26
            ? number.ToString("F0", CultureInfo.InvariantCulture)
            : number.ToString(CultureInfo.InvariantCulture);

    /// <summary>Unpacks the file once without keeping it: the sizes a zip states about itself may be false.</summary>
    private static bool UnpacksWithinLimit(byte[] content)
    {
        using var archive = new ZipArchive(new MemoryStream(content, writable: false), ZipArchiveMode.Read);
        var buffer = new byte[81920];
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            using var stream = entry.Open();
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > MaxUnpackedSize)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
