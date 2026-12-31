using QRCoder;
using SkiaSharp;

namespace BuildingHub.Infrastructure.Statements;

/// <summary>Draws an address as a QR code, dark on the white of the page, with the quiet zone around it that readers
/// need.</summary>
internal static class QrDrawing
{
    /// <summary>The modules of the code by row, quiet zone included. Level M repairs 15% of damage, as on paper.</summary>
    public static IReadOnlyList<System.Collections.BitArray> Modules(string address)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(address, QRCodeGenerator.ECCLevel.M);
        return [.. data.ModuleMatrix.Select(row => new System.Collections.BitArray(row))];
    }

    /// <summary>Draws the code in a square. <paramref name="wholePixels"/> keeps the modules of a picture sharp, so the code may
    /// be a little smaller than <paramref name="size"/>.</summary>
    public static void Draw(SKCanvas canvas, string address, float left, float top, float size, bool wholePixels)
    {
        var rows = Modules(address);
        var module = wholePixels ? MathF.Floor(size / rows.Count) : size / rows.Count;
        if (wholePixels)
        {
            var margin = MathF.Floor((size - (module * rows.Count)) / 2);
            (left, top) = (MathF.Round(left) + margin, MathF.Round(top) + margin);
        }

        // One path, so that no viewer shows hairlines between the modules of a row.
        using var path = new SKPathBuilder();
        for (var y = 0; y < rows.Count; y++)
        {
            for (var x = 0; x < rows[y].Count; x++)
            {
                var from = x;
                while (x < rows[y].Count && rows[y][x])
                {
                    x++;
                }

                if (x > from)
                {
                    path.AddRect(SKRect.Create(left + (from * module), top + (y * module), (x - from) * module, module));
                }
            }
        }

        using var paint = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Fill, IsAntialias = !wholePixels };
        using var code = path.Detach();
        canvas.DrawPath(code, paint);
    }
}
