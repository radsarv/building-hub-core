namespace BuildingHub.Application.Statements;

/// <summary>
/// A statement ready to print: every text is already localized and formatted (separators, dates), so the renderer only lays it
/// out (R-0014, ADR 0008). Digits are Western in the text; <paramref name="PersianDigits"/> draws them with Persian shapes
/// (ADR 0019). <paramref name="PageLabel"/> takes the page and the number of pages. <paramref name="Link"/> becomes a QR code.
/// </summary>
public sealed record StatementDocument(
    bool RightToLeft,
    string BuildingName,
    string Title,
    string Subtitle,
    IReadOnlyList<StatementTable> Tables,
    string Footer,
    string PageLabel,
    string? Payer = null,
    IReadOnlyList<StatementFigure>? Figures = null,
    string? Link = null,
    bool PersianDigits = false);

/// <summary>An amount with its label, and an optional line below it.</summary>
public sealed record StatementFigure(string Label, string Amount, string? Note = null);

/// <summary>A table under a heading. The rows of a group stay on one page when they fit on one.</summary>
public sealed record StatementTable(
    string? Heading, IReadOnlyList<StatementColumn> Columns, IReadOnlyList<IReadOnlyList<StatementRow>> Groups, IReadOnlyList<string>? TotalRow = null);

/// <summary>A table column. <paramref name="Width"/> is relative to the other columns.</summary>
public sealed record StatementColumn(string Header, float Width, bool IsAmount);

/// <summary>A row; <paramref name="Note"/> follows the first cell in small text. <paramref name="IsGroupHead"/> names the rows
/// after it.</summary>
public sealed record StatementRow(IReadOnlyList<string> Cells, string? Note = null, bool IsGroupHead = false);

/// <summary>A statement as a picture for a phone: a list in large text, without a table and without the cost lines (prototypes
/// of step 5.0). The texts are as in <see cref="StatementDocument"/>.</summary>
public sealed record StatementPicture(
    bool RightToLeft,
    string BuildingName,
    string Title,
    string Payer,
    string AsOf,
    StatementFigure DueNow,
    bool IsLate,
    IReadOnlyList<StatementPictureSection> Sections,
    StatementLink? Link,
    bool PersianDigits = false);

/// <summary>A list in the picture; <paramref name="More"/> says how much was left out.</summary>
public sealed record StatementPictureSection(string? Heading, IReadOnlyList<StatementFigure> Items, string? More = null);

/// <summary>An address as a QR code, with what it is for.</summary>
public sealed record StatementLink(string Address, string Title, string Hint);
