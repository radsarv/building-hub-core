using System.Globalization;
using BuildingHub.Application.Statements;
using SkiaSharp;

namespace BuildingHub.Infrastructure.Statements;

/// <summary>The statement on A4 pages (prototypes/m5/statement-a4.html), in PDF points. The header, and the head of a table that
/// goes on, are repeated on every page, and a debt with its lines is not broken between two pages unless it is taller than
/// one.</summary>
internal sealed class PageLayout
{
    // 210 × 297 mm.
    public const float Width = 595.28f;
    public const float Height = 841.89f;

    private const float Mm = 72f / 25.4f;
    private const float Margin = 15f * Mm;
    private const float Left = Margin;
    private const float Right = Width - Margin;
    private const float QrSize = 28f * Mm;
    private const float CellPadding = 1.5f * Mm;
    private const float RowPadding = 0.8f * Mm;

    private static readonly SKColor Ink = new(0x24, 0x24, 0x24);
    private static readonly SKColor Soft = new(0x55, 0x55, 0x55);
    private static readonly SKColor DarkRule = new(0x61, 0x61, 0x61);
    private static readonly SKColor Rule = new(0xCC, 0xCC, 0xCC);
    private static readonly SKColor Fill = new(0xF3, 0xF3, 0xF3);

    private static readonly TextStyle Body = new(3.5f * Mm, Ink);
    private static readonly TextStyle Small = new(3.1f * Mm, Soft);
    private static readonly TextStyle Title = new(6f * Mm, Ink, Bold: true);
    private static readonly TextStyle Heading = new(4.2f * Mm, Ink, Bold: true);
    private static readonly TextStyle Figure = new(5f * Mm, Ink, Bold: true);
    private static readonly TextStyle Cell = new(3.3f * Mm, Ink);
    private static readonly TextStyle StrongCell = Cell with { Bold = true };

    private readonly StatementPen _pen;
    private readonly StatementDocument _document;
    private readonly List<List<Action<SKCanvas>>> _pages = [];
    private readonly IReadOnlyList<IReadOnlyList<TextSpan>> _footer;
    private readonly float _bottom;
    private float _y;
    private float _firstY;

    public PageLayout(StatementPen pen, StatementDocument document)
    {
        (_pen, _document) = (pen, document);
        _footer = pen.Wrap(document.Footer, Small, (Right - Left) * 0.75f);
        _bottom = Height - Margin - (_footer.Count * Small.LineHeight) - (4f * Mm);
        StartPage();
        foreach (var table in document.Tables)
        {
            Table(table);
        }
    }

    public int PageCount => _pages.Count;

    public void Draw(SKCanvas canvas, int page)
    {
        foreach (var draw in _pages[page])
        {
            draw(canvas);
        }

        var top = Height - Margin - (_footer.Count * Small.LineHeight);
        foreach (var (i, line) in _footer.Index())
        {
            _pen.Draw(canvas, line, Left, Right, top + (i * Small.LineHeight), Side.Start);
        }

        _pen.Draw(canvas, string.Format(CultureInfo.InvariantCulture, _document.PageLabel, page + 1, PageCount), Small, Left, Right, top, Side.End);
    }

    private void Add(Action<SKCanvas> draw) => _pages[^1].Add(draw);

    private void StartPage()
    {
        _pages.Add([]);
        _y = Margin;
        var withCode = _pages.Count == 1 && _document.Link is not null;
        var (left, right) = !withCode ? (Left, Right) : _pen.RightToLeft ? (Left + QrSize + (6f * Mm), Right) : (Left, Right - QrSize - (6f * Mm));
        foreach (var (text, style) in new[] { (_document.BuildingName, Small), (_document.Title, Title), (_document.Payer, Body), (_document.Subtitle, Small) })
        {
            if (!string.IsNullOrEmpty(text))
            {
                _y = Lines(_pen.Wrap(text, style, right - left), left, right, _y);
            }
        }

        if (withCode)
        {
            Add(canvas => QrDrawing.Draw(canvas, _document.Link!, _pen.RightToLeft ? Left : Right - QrSize, Margin, QrSize, wholePixels: false));
            _y = MathF.Max(_y, Margin + QrSize);
        }

        _y += 3f * Mm;
        HorizontalRule(_y, DarkRule);
        if (_pages.Count == 1 && _document.Figures is { Count: > 0 } figures)
        {
            Figures(figures);
        }

        _firstY = _y;
    }

    private void Figures(IReadOnlyList<StatementFigure> figures)
    {
        const float Gap = 4f * Mm;
        var width = (Right - Left - (Gap * (figures.Count - 1))) / figures.Count;
        var top = _y + (5f * Mm);
        var height = Small.LineHeight + Figure.LineHeight + (4f * Mm);
        foreach (var (i, figure) in figures.Index())
        {
            var left = _pen.RightToLeft ? Right - ((i + 1) * width) - (i * Gap) : Left + (i * (width + Gap));
            Add(canvas =>
            {
                using var frame = new SKPaint { Color = new SKColor(0xAA, 0xAA, 0xAA), Style = SKPaintStyle.Stroke, StrokeWidth = 0.75f, IsAntialias = true };
                canvas.DrawRect(SKRect.Create(left, top, width, height), frame);
                _pen.Draw(canvas, figure.Label, Small, left + (3f * Mm), left + width - (3f * Mm), top + (2f * Mm), Side.Start);
                _pen.Draw(canvas, figure.Amount, Figure, left + (3f * Mm), left + width - (3f * Mm), top + (2f * Mm) + Small.LineHeight, Side.Start);
            });
        }

        _y = top + height;
    }

    private void Table(StatementTable table)
    {
        var edges = ColumnEdges(table.Columns);
        var head = new Row(this, table.Columns, edges, new StatementRow([.. table.Columns.Select(c => c.Header)]), StrongCell with { Color = Soft }, DarkRule);
        var groups = table.Groups.Select(g => g.Select(r => new Row(this, table.Columns, edges, r, r.IsGroupHead ? StrongCell : Cell, Rule, r.IsGroupHead ? Fill : null)).ToList()).ToList();
        if (table.TotalRow is { } total)
        {
            // The total is not alone on a page.
            var last = new Row(this, table.Columns, edges, new StatementRow(total), StrongCell, DarkRule);
            if (groups.Count == 0)
            {
                groups.Add([]);
            }

            groups[^1].Add(last);
        }

        var headHeight = (table.Heading is null ? 0 : 5.5f * Mm + Heading.LineHeight) + head.Height + (table.Heading is null ? 5f * Mm : 0);
        for (var i = 0; i < groups.Count; i++)
        {
            var needed = groups[i].Sum(r => r.Height) + (i == 0 ? headHeight : 0);
            if (_y + needed > _bottom && _y > _firstY)
            {
                StartPage();
                StartTable();
            }
            else if (i == 0)
            {
                StartTable();
            }

            foreach (var (j, row) in groups[i].Index())
            {
                if (_y + row.Height > _bottom && j > 0)
                {
                    StartPage();
                    StartTable();
                }

                row.Place(_y);
                _y += row.Height;
            }
        }

        void StartTable()
        {
            if (table.Heading is { } heading)
            {
                _y = Lines(_pen.Wrap(heading, Heading, Right - Left), Left, Right, _y + (4f * Mm)) + (1.5f * Mm);
            }
            else
            {
                _y += 5f * Mm;
            }

            head.Place(_y);
            _y += head.Height;
        }
    }

    private float Lines(IReadOnlyList<IReadOnlyList<TextSpan>> lines, float left, float right, float top, Side side = Side.Start)
    {
        foreach (var line in lines)
        {
            var y = top;
            Add(canvas => _pen.Draw(canvas, line, left, right, y, side));
            top += line.Count == 0 ? 0 : line.Max(s => s.Style.LineHeight);
        }

        return top;
    }

    private void HorizontalRule(float y, SKColor color) => Add(canvas =>
    {
        using var rule = new SKPaint { Color = color, StrokeWidth = 0.6f, IsAntialias = true, Style = SKPaintStyle.Stroke };
        canvas.DrawLine(Left, y, Right, y, rule);
    });

    private (float Left, float Right)[] ColumnEdges(IReadOnlyList<StatementColumn> columns)
    {
        var total = columns.Sum(c => c.Width);
        var edges = new (float, float)[columns.Count];
        var x = _pen.RightToLeft ? Right : Left;
        for (var i = 0; i < columns.Count; i++)
        {
            var width = (Right - Left) * columns[i].Width / total;
            edges[i] = _pen.RightToLeft ? (x - width, x) : (x, x + width);
            x += _pen.RightToLeft ? -width : width;
        }

        return edges;
    }

    /// <summary>A row with its cells wrapped, so that its height is known before it is placed.</summary>
    private sealed class Row
    {
        private readonly PageLayout _layout;
        private readonly List<(IReadOnlyList<IReadOnlyList<TextSpan>> Lines, float Left, float Right, Side Side)> _cells = [];
        private readonly SKColor _rule;
        private readonly SKColor? _fill;

        public Row(
            PageLayout layout, IReadOnlyList<StatementColumn> columns, (float Left, float Right)[] edges, StatementRow row, TextStyle style, SKColor rule, SKColor? fill = null)
        {
            (_layout, _rule, _fill) = (layout, rule, fill);
            foreach (var (i, text) in row.Cells.Take(columns.Count).Index())
            {
                var (left, right) = (edges[i].Left + CellPadding, edges[i].Right - CellPadding);
                List<TextSpan> spans = [new(text, style)];
                if (i == 0 && !string.IsNullOrEmpty(row.Note))
                {
                    spans.Add(new TextSpan(row.Note, Small));
                }

                _cells.Add((layout._pen.Wrap(spans, right - left), left, right, columns[i].IsAmount ? Side.End : Side.Start));
            }

            // Every line of a row is as tall as one of its main text, so that the cells stand on one baseline.
            Height = (_cells.Max(c => c.Lines.Count) * Cell.LineHeight) + (2 * RowPadding);
        }

        public float Height { get; }

        public void Place(float top)
        {
            if (_fill is { } color)
            {
                _layout.Add(canvas =>
                {
                    using var fill = new SKPaint { Color = color };
                    canvas.DrawRect(SKRect.Create(PageLayout.Left, top, PageLayout.Right - PageLayout.Left, Height), fill);
                });
            }

            foreach (var (lines, left, right, side) in _cells)
            {
                foreach (var (i, line) in lines.Index())
                {
                    _layout.Add(canvas => _layout._pen.Draw(canvas, line, left, right, top + RowPadding + (i * Cell.LineHeight), side));
                }
            }

            _layout.HorizontalRule(top + Height, _rule);
        }
    }
}
