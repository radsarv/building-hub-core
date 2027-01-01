using BuildingHub.Domain.Common;

namespace BuildingHub.Application.Common;

public enum SheetCellKind
{
    /// <summary>Text, or nothing.</summary>
    Text,

    /// <summary>A quantity: Excel keeps 15 digits of it, and no zeros at the beginning.</summary>
    Number,

    /// <summary>A date, a yes or no, or an error of a formula.</summary>
    Other,
}

public readonly record struct SheetCell(string Text, SheetCellKind Kind);

/// <summary>A row by its number in Excel. <c>Cells</c> begins at column A.</summary>
public sealed record SheetRow(int Number, IReadOnlyList<SheetCell> Cells)
{
    /// <summary>The cell of a column counted from zero; an empty one beyond the last.</summary>
    public SheetCell this[int column] => column >= 0 && column < Cells.Count ? Cells[column] : new SheetCell("", SheetCellKind.Text);
}

/// <summary>Reads and writes Excel workbooks (<c>.xlsx</c>), and reads CSV. Files come from people, so a bad one is an expected failure,
/// with a code of <see cref="ImportErrors"/>.</summary>
public interface ISpreadsheets
{
    /// <summary>The rows with content of <paramref name="sheet"/>, or of the first sheet when it is null, at most
    /// <paramref name="maxRows"/>. Formulas are not calculated: a cell has the value Excel saved.</summary>
    Result<IReadOnlyList<SheetRow>> Read(byte[] content, string? sheet, int maxRows);

    /// <summary>The rows with content of a CSV file with commas, in UTF-8 or in UTF-16 with its mark. Every cell is text, and a row
    /// has the number Excel would show.</summary>
    Result<IReadOnlyList<SheetRow>> ReadCsv(byte[] content, int maxRows);

    /// <summary>A workbook with one sheet of text, whose columns stay text when people type numbers in them.</summary>
    byte[] Write(string sheet, bool rightToLeft, IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows);
}
