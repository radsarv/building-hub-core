using BuildingHub.Application.Statements;
using SkiaSharp;

namespace BuildingHub.Infrastructure.Statements;

/// <summary>Draws statements with SkiaSharp, shaping text with HarfBuzz (ADR 0008): <see cref="PictureLayout"/> for a phone and
/// <see cref="PageLayout"/> for paper.</summary>
public sealed class SkiaStatementRenderer : IStatementRenderer, IDisposable
{
    private readonly SKTypeface _regular = LoadTypeface("Vazirmatn-Regular.ttf");
    private readonly SKTypeface _bold = LoadTypeface("Vazirmatn-Bold.ttf");

    public byte[] RenderPng(StatementPicture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        using var pen = new StatementPen(_regular, _bold, picture.RightToLeft, picture.PersianDigits);
        var layout = new PictureLayout(pen, picture).Arrange();
        return Png(PictureLayout.Width, layout.Height, layout.Draw);
    }

    public byte[] RenderPdf(StatementDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return RenderPdf(document.Title, [document]);
    }

    public byte[] RenderPdf(string title, IEnumerable<StatementDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var metadata = new SKDocumentPdfMetadata
        {
            Title = title,
            Creator = "BuildingHub Core",
            Producer = "BuildingHub Core",
            RasterDpi = 300,
        };
        using var stream = new MemoryStream();
        using (var pdf = SKDocument.CreatePdf(stream, metadata))
        {
            foreach (var document in documents)
            {
                using var pen = new StatementPen(_regular, _bold, document.RightToLeft, document.PersianDigits);
                var layout = new PageLayout(pen, document);
                for (var page = 0; page < layout.PageCount; page++)
                {
                    layout.Draw(pdf.BeginPage(PageLayout.Width, PageLayout.Height), page);
                    pdf.EndPage();
                }
            }

            pdf.Close();
        }

        return stream.ToArray();
    }

    public void Dispose()
    {
        _regular.Dispose();
        _bold.Dispose();
    }

    /// <summary>The pages of the PDF as pictures, for the golden images: Skia writes PDF but does not read it.</summary>
    internal IReadOnlyList<byte[]> RenderPages(StatementDocument document)
    {
        const float Scale = 2f;
        using var pen = new StatementPen(_regular, _bold, document.RightToLeft, document.PersianDigits);
        var layout = new PageLayout(pen, document);
        return [.. Enumerable.Range(0, layout.PageCount).Select(page => Png(
            (int)MathF.Ceiling(PageLayout.Width * Scale),
            (int)MathF.Ceiling(PageLayout.Height * Scale),
            canvas =>
            {
                canvas.Clear(SKColors.White);
                canvas.Scale(Scale);
                layout.Draw(canvas, page);
            }))];
    }

    private static byte[] Png(int width, int height, Action<SKCanvas> draw)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        draw(surface.Canvas);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static SKTypeface LoadTypeface(string file)
    {
        var name = "BuildingHub.Infrastructure.Statements.Fonts." + file;
        using var stream = typeof(SkiaStatementRenderer).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded font {name} is missing.");
        return SKTypeface.FromStream(stream)
            ?? throw new InvalidOperationException($"Font {file} could not be loaded.");
    }
}
