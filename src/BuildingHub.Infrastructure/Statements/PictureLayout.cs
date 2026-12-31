using BuildingHub.Application.Statements;
using SkiaSharp;

namespace BuildingHub.Infrastructure.Statements;

/// <summary>The statement as a picture 1080 pixels wide and as tall as its content (prototypes/m5/statement-picture.html). The
/// smallest text is 36 pixels, which a phone 390 wide shows at 13 (R-0014 FR-2).</summary>
internal sealed class PictureLayout(StatementPen pen, StatementPicture picture)
{
    public const int Width = 1080;

    private const float Padding = 56f;
    private const float Left = Padding;
    private const float Right = Width - Padding;
    private const float QrSize = 280f;

    private static readonly SKColor Ink = new(0x24, 0x24, 0x24);
    private static readonly SKColor Soft = new(0x55, 0x55, 0x55);
    private static readonly SKColor Rule = new(0xD1, 0xD1, 0xD1);
    private static readonly SKColor Calm = new(0xE8, 0xEB, 0xFA);
    private static readonly SKColor Late = new(0xFC, 0xF0, 0xF2);

    private static readonly TextStyle Body = new(40f, Ink);
    private static readonly TextStyle Strong = new(40f, Ink, Bold: true);
    private static readonly TextStyle Small = new(36f, Soft);
    private static readonly TextStyle Title = new(60f, Ink, Bold: true, Leading: 1.4f);
    private static readonly TextStyle Heading = new(42f, Ink, Bold: true);
    private static readonly TextStyle Big = new(76f, Ink, Bold: true, Leading: 1.35f);

    private readonly List<Action<SKCanvas>> _drawing = [];
    private float _y = Padding;

    /// <summary>Places everything; then <see cref="Height"/> is known and <see cref="Draw"/> can be called.</summary>
    public PictureLayout Arrange()
    {
        Text(picture.BuildingName, Small);
        Text(picture.Title, Title);
        Text(picture.Payer, Body);
        Text(picture.AsOf, Small);
        _y += 32f;
        DueNow();
        foreach (var section in picture.Sections)
        {
            Section(section);
        }

        if (picture.Link is { } link)
        {
            Link(link);
        }

        _y += Padding;
        return this;
    }

    public int Height => (int)MathF.Ceiling(_y);

    public void Draw(SKCanvas canvas)
    {
        canvas.Clear(SKColors.White);
        foreach (var draw in _drawing)
        {
            draw(canvas);
        }
    }

    private void Text(string text, TextStyle style) => _y = Lines(pen.Wrap(text, style, Right - Left), Left, Right, _y);

    /// <summary>Adds wrapped lines and answers where they end.</summary>
    private float Lines(IReadOnlyList<IReadOnlyList<TextSpan>> lines, float left, float right, float top, Side side = Side.Start)
    {
        foreach (var line in lines)
        {
            var y = top;
            _drawing.Add(canvas => pen.Draw(canvas, line, left, right, y, side));
            top += line.Count == 0 ? 0 : line.Max(s => s.Style.LineHeight);
        }

        return top;
    }

    private void DueNow()
    {
        const float Inner = 36f;
        var (top, at) = (_y, _drawing.Count);
        var y = Lines(pen.Wrap(picture.DueNow.Label, Body, Right - Left - (2 * Inner)), Left + Inner, Right - Inner, top + 28f);
        y = Lines(pen.Wrap(picture.DueNow.Amount, Big, Right - Left - (2 * Inner)), Left + Inner, Right - Inner, y);
        if (picture.DueNow.Note is { } note)
        {
            y = Lines(pen.Wrap(note, Small, Right - Left - (2 * Inner)), Left + Inner, Right - Inner, y);
        }

        var bottom = y + 28f;
        _drawing.Insert(at, canvas =>
        {
            using var fill = new SKPaint { Color = picture.IsLate ? Late : Calm, IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(Left, top, Right, bottom), 16f, 16f, fill);
        });
        _y = bottom;
    }

    private void Section(StatementPictureSection section)
    {
        _y += section.Heading is null ? 24f : 44f;
        if (section.Heading is { } heading)
        {
            Text(heading, Heading);
            _y += 8f;
        }

        foreach (var item in section.Items)
        {
            Item(item);
        }

        if (section.More is { } more)
        {
            Line();
            _y += 14f;
            Text(more, Small);
            _y += 14f;
        }
    }

    private void Item(StatementFigure item)
    {
        const float Gap = 24f;
        Line();
        _y += 14f;

        // The amount stays whole; the text beside it wraps.
        var amount = MathF.Min(pen.Measure(item.Amount, Strong), (Right - Left) * 0.6f);
        var (left, right) = pen.RightToLeft ? (Left + amount + Gap, Right) : (Left, Right - amount - Gap);
        var top = _y;
        _drawing.Add(canvas => pen.Draw(canvas, item.Amount, Strong, Left, Right, top, Side.End));
        _y = MathF.Max(Lines(pen.Wrap(item.Label, Body, right - left), left, right, top), top + Strong.LineHeight);
        if (item.Note is { } note)
        {
            Text(note, Small);
        }

        _y += 14f;
    }

    private void Line()
    {
        var y = _y;
        _drawing.Add(canvas =>
        {
            using var rule = new SKPaint { Color = Rule };
            canvas.DrawRect(SKRect.Create(Left, y, Right - Left, 2f), rule);
        });
        _y += 2f;
    }

    private void Link(StatementLink link)
    {
        const float Gap = 36f;
        _y += 48f;
        var top = _y;
        var (left, right) = pen.RightToLeft ? (Left, Right - QrSize - Gap) : (Left + QrSize + Gap, Right);
        var title = pen.Wrap(link.Title, Body, right - left);
        var hint = pen.Wrap(link.Hint, Small, right - left);
        var height = (title.Count * Body.LineHeight) + (hint.Count * Small.LineHeight);
        _drawing.Add(canvas => QrDrawing.Draw(canvas, link.Address, pen.RightToLeft ? Right - QrSize : Left, top, QrSize, wholePixels: true));
        var y = Lines(title, left, right, top + MathF.Max(0, (QrSize - height) / 2));
        _y = MathF.Max(top + QrSize, Lines(hint, left, right, y));
    }
}
