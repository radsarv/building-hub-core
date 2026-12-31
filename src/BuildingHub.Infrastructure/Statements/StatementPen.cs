using HarfBuzzSharp;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace BuildingHub.Infrastructure.Statements;

/// <summary>How a piece of text looks. <paramref name="Leading"/> is the height of a line as a multiple of the size.</summary>
internal readonly record struct TextStyle(float Size, SKColor Color, bool Bold = false, float Leading = 1.55f)
{
    public float LineHeight => Size * Leading;
}

/// <summary>A piece of a line in one style.</summary>
internal readonly record struct TextSpan(string Text, TextStyle Style);

/// <summary>Where a line stands between its edges, in reading order.</summary>
internal enum Side
{
    Start,
    End,
}

/// <summary>Measures, wraps and draws the text of one statement, shaped with HarfBuzz and ordered by <see cref="BidiLine"/>.
/// Each rendering has its own, because the measured words are kept.</summary>
internal sealed class StatementPen : IDisposable
{
    private readonly ShapedTypeface _regular;
    private readonly ShapedTypeface _bold;
    private readonly bool _rightToLeft;
    private readonly Feature[] _features;
    private readonly Dictionary<(string Text, bool Bold), float> _widths = [];

    /// <summary><paramref name="persianDigits"/> draws Western digits with Persian shapes, by the font's <c>ss01</c>
    /// (ADR 0019).</summary>
    public StatementPen(SKTypeface regular, SKTypeface bold, bool rightToLeft, bool persianDigits)
    {
        _regular = new ShapedTypeface(regular);
        _bold = new ShapedTypeface(bold);
        _rightToLeft = rightToLeft;
        _features = persianDigits ? [new Feature(Tag.Parse("tnum")), new Feature(Tag.Parse("ss01"))] : [new Feature(Tag.Parse("tnum"))];
    }

    public bool RightToLeft => _rightToLeft;

    public void Dispose()
    {
        _regular.Dispose();
        _bold.Dispose();
    }

    public float Measure(string text, TextStyle style)
    {
        if (!_widths.TryGetValue((text, style.Bold), out var width))
        {
            width = BidiLine.VisualRuns(text, _rightToLeft).Sum(run => Shape(run, style.Bold).Width);
            _widths[(text, style.Bold)] = width;
        }

        return width * style.Size;
    }

    /// <summary>Breaks <paramref name="spans"/> at spaces into lines no wider than <paramref name="width"/>; a word that is wider
    /// alone is broken inside. There is always at least one line.</summary>
    public IReadOnlyList<IReadOnlyList<TextSpan>> Wrap(IEnumerable<TextSpan> spans, float width)
    {
        var lines = new List<IReadOnlyList<TextSpan>>();
        var line = new List<TextSpan>();
        var used = 0f;
        foreach (var span in spans)
        {
            foreach (var word in span.Text.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).SelectMany(w => Pieces(w, span.Style, width)))
            {
                var gap = line.Count == 0 ? 0 : Measure(" ", span.Style);
                var size = Measure(word, span.Style);
                if (line.Count > 0 && used + gap + size > width)
                {
                    lines.Add(line);
                    (line, used, gap) = ([], 0, 0);
                }

                // Words of one style are drawn together, so that their order is worked out over all of them.
                if (line.Count > 0 && line[^1].Style == span.Style)
                {
                    line[^1] = line[^1] with { Text = line[^1].Text + " " + word };
                }
                else
                {
                    line.Add(span with { Text = word });
                }

                used += gap + size;
            }
        }

        if (line.Count > 0 || lines.Count == 0)
        {
            lines.Add(line);
        }

        return lines;
    }

    public IReadOnlyList<IReadOnlyList<TextSpan>> Wrap(string text, TextStyle style, float width) => Wrap([new TextSpan(text, style)], width);

    /// <summary>Draws a line whose top is <paramref name="top"/>; pieces of different styles share its baseline.</summary>
    public void Draw(SKCanvas canvas, IReadOnlyList<TextSpan> line, float left, float right, float top, Side side)
    {
        if (line.Count == 0)
        {
            return;
        }

        // The digits and letters of Vazirmatn are centred about a third of the size above the baseline.
        var baseline = top + line.Max(s => (s.Style.LineHeight / 2) + (s.Style.Size * 0.33f));
        var width = WidthOf(line);
        var fromLeft = side == Side.Start != _rightToLeft;
        var x = fromLeft ? left : right - width;

        // Pieces follow each other in reading order.
        foreach (var (i, span) in _rightToLeft ? line.Index().Reverse() : line.Index())
        {
            // The space before a piece is on the side its line is read from.
            var gap = i == 0 ? 0 : Measure(" ", span.Style);
            x += _rightToLeft ? 0 : gap;
            x = DrawText(canvas, span, x, baseline);
            x += _rightToLeft ? gap : 0;
        }
    }

    public void Draw(SKCanvas canvas, string text, TextStyle style, float left, float right, float top, Side side) =>
        Draw(canvas, [new TextSpan(text, style)], left, right, top, side);

    private float WidthOf(IReadOnlyList<TextSpan> line) =>
        line.Index().Sum(p => (p.Index == 0 ? 0 : Measure(" ", p.Item.Style)) + Measure(p.Item.Text, p.Item.Style));

    private float DrawText(SKCanvas canvas, TextSpan span, float x, float baseline)
    {
        var (text, style) = span;
        using var font = new SKFont((style.Bold ? _bold : _regular).Typeface, style.Size)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
            Hinting = SKFontHinting.None,
        };
        using var paint = new SKPaint { Color = style.Color, IsAntialias = true };
        foreach (var run in BidiLine.VisualRuns(text, _rightToLeft))
        {
            var (glyphs, points, width) = Shape(run, style.Bold);
            if (glyphs.Length > 0)
            {
                using var builder = new SKTextBlobBuilder();
                builder.AddPositionedRun(glyphs, font, [.. points.Select(p => new SKPoint(p.X * style.Size, p.Y * style.Size))]);
                using var blob = builder.Build();
                canvas.DrawText(blob, x, baseline, paint);
            }

            x += width * style.Size;
        }

        return x;
    }

    private IEnumerable<string> Pieces(string word, TextStyle style, float width)
    {
        while (word.Length > 1 && Measure(word, style) > width)
        {
            var length = word.Length - 1;
            while (length > 1 && (Measure(word[..length], style) > width || char.IsLowSurrogate(word[length])))
            {
                length--;
            }

            yield return word[..length];
            word = word[length..];
        }

        yield return word;
    }

    /// <summary>The glyphs of a run at size 1.</summary>
    private (ushort[] Glyphs, SKPoint[] Points, float Width) Shape(BidiLine.Run run, bool bold)
    {
        using var buffer = new HarfBuzzSharp.Buffer();
        buffer.AddUtf16(run.Text);
        buffer.GuessSegmentProperties();
        buffer.Direction = run.RightToLeft ? Direction.RightToLeft : Direction.LeftToRight;
        (bold ? _bold : _regular).Font.Shape(buffer, _features);

        var (infos, positions) = (buffer.GlyphInfos, buffer.GlyphPositions);
        var points = new SKPoint[infos.Length];
        var (x, y) = (0f, 0f);
        for (var i = 0; i < infos.Length; i++)
        {
            points[i] = new SKPoint(x + (positions[i].XOffset / ShapedTypeface.Scale), y - (positions[i].YOffset / ShapedTypeface.Scale));
            x += positions[i].XAdvance / ShapedTypeface.Scale;
            y -= positions[i].YAdvance / ShapedTypeface.Scale;
        }

        return ([.. infos.Select(g => (ushort)g.Codepoint)], points, x);
    }

    private sealed class ShapedTypeface : IDisposable
    {
        public const float Scale = 4096f;

        private readonly Blob _blob;
        private readonly Face _face;

        public ShapedTypeface(SKTypeface typeface)
        {
            Typeface = typeface;
            using var stream = typeface.OpenStream(out var index);
            _blob = stream.ToHarfBuzzBlob();
            _face = new Face(_blob, index) { UnitsPerEm = typeface.UnitsPerEm };
            Font = new Font(_face);
            Font.SetScale((int)Scale, (int)Scale);
            Font.SetFunctionsOpenType();
        }

        /// <summary>Belongs to the renderer.</summary>
        public SKTypeface Typeface { get; }

        public Font Font { get; }

        public void Dispose()
        {
            Font.Dispose();
            _face.Dispose();
            _blob.Dispose();
        }
    }
}
