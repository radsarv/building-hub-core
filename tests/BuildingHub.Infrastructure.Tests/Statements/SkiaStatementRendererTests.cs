using System.Text;
using BuildingHub.Application.Statements;
using BuildingHub.Infrastructure.Statements;
using SkiaSharp;

namespace BuildingHub.Infrastructure.Tests.Statements;

/// <summary>
/// Golden-image tests (docs/testing/README.md). When a golden file is missing, or when BUILDINGHUB_UPDATE_GOLDEN=1,
/// the test writes the new image into the source tree and fails, so a person reviews it before committing.
/// </summary>
public sealed class SkiaStatementRendererTests : IDisposable
{
    private readonly SkiaStatementRenderer _renderer = new();

    public void Dispose() => _renderer.Dispose();

    [Theory]
    [Trait("AC", "R-0014.AC-2")]
    [InlineData("picture-fa-irr.png")]
    [InlineData("picture-fa-irt.png")]
    [InlineData("picture-en-irr.png")]
    [InlineData("picture-en-irt.png")]
    [InlineData("picture-nothing-due.png")]
    public void The_picture_matches_the_reviewed_golden_image(string golden)
    {
        var writer = golden switch
        {
            "picture-fa-irr.png" => SampleStatements.Writer(SampleStatements.PersianRials),
            "picture-fa-irt.png" => SampleStatements.Writer(SampleStatements.PersianTomans),
            "picture-en-irr.png" => SampleStatements.Writer(SampleStatements.EnglishRials),
            "picture-en-irt.png" => SampleStatements.Writer(SampleStatements.EnglishRials with { Toman = true, Gregorian = false }),
            _ => SampleStatements.Writer(SampleStatements.PersianRials, SampleStatements.NothingDue()),
        };
        var png = _renderer.RenderPng(writer.Picture());

        using var actual = SKBitmap.Decode(png);
        Assert.Equal(1080, actual.Width);
        CompareWithGolden(golden, png, actual);
    }

    [Theory]
    [InlineData("page-fa-irr", 1)]
    [InlineData("page-fa-irt", 1)]
    [InlineData("page-en-irr", 1)]
    [InlineData("page-two", 2)]
    public void The_pages_match_the_reviewed_golden_images(string golden, int count)
    {
        var pages = _renderer.RenderPages((golden switch
        {
            "page-fa-irr" => SampleStatements.Writer(SampleStatements.PersianRials),
            "page-fa-irt" => SampleStatements.Writer(SampleStatements.PersianTomans),
            "page-en-irr" => SampleStatements.Writer(SampleStatements.EnglishRials),
            _ => SampleStatements.Writer(SampleStatements.PersianRials, SampleStatements.Owing(moreDebts: 3)),
        }).Document());

        Assert.Equal(count, pages.Count);
        Assert.All(pages.Index(), page =>
        {
            using var actual = SKBitmap.Decode(page.Item);
            CompareWithGolden($"{golden}-{page.Index + 1}.png", page.Item, actual);
        });
    }

    /// <summary>What the subscription receipt draws: one table without a heading, and no payer, figures or link.</summary>
    [Fact]
    public void A_receipt_matches_the_reviewed_golden_image()
    {
        var receipt = new StatementDocument(
            true,
            SampleStatements.Building,
            "رسید اشتراک شمارهٔ 3",
            "دورهٔ 1405/09/01 تا 1405/09/30",
            [
                new StatementTable(
                    null,
                    [new StatementColumn("شرح", 1.2f, false), new StatementColumn("مقدار", 1.8f, false)],
                    [[new StatementRow(["شمار واحدها", "24"])], [new StatementRow(["شمارهٔ پیگیری", "TR-1234"])]],
                    ["مبلغ", "12,000,000 ریال"]),
            ],
            "این رسید را BuildingHub ساخته است.",
            "{0}/{1}");

        var page = Assert.Single(_renderer.RenderPages(receipt));
        using var actual = SKBitmap.Decode(page);
        CompareWithGolden("receipt.png", page, actual);
    }

    [Fact]
    public void Pdf_is_a4_with_embedded_fonts()
    {
        var pdf = _renderer.RenderPdf(SampleStatements.Writer(SampleStatements.PersianRials).Document());
        var text = Encoding.Latin1.GetString(pdf);

        Assert.StartsWith("%PDF-", text, StringComparison.Ordinal);
        var box = System.Text.RegularExpressions.Regex.Match(text, @"/MediaBox \[0 0 ([\d.]+) ([\d.]+)\]");
        Assert.True(box.Success);
        Assert.InRange(double.Parse(box.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 594.3, 596.3);
        Assert.InRange(double.Parse(box.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), 840.9, 842.9);
        Assert.Contains("/FontFile2", text, StringComparison.Ordinal);
        Assert.Equal(1, CountPages(text));
    }

    [Fact]
    public void A_debt_taller_than_a_page_and_a_long_word_still_fit()
    {
        var line = SampleStatements.Line(new string('x', 300), null, 1, 0, null, null, new string('ی', 200));
        var debt = SampleStatements.Debt(1, new string('w', 400), SampleStatements.Today, [.. Enumerable.Repeat(line, 40)]);
        var statement = SampleStatements.Owing() with { DueNowDebts = [debt], Payer = SampleStatements.Owing().Payer with { Payers = [new string('m', 300)] } };
        var writer = SampleStatements.Writer(SampleStatements.PersianRials, statement);

        Assert.InRange(CountPages(Encoding.Latin1.GetString(_renderer.RenderPdf(writer.Document()))), 3, 20);
        Assert.NotEmpty(_renderer.RenderPng(writer.Picture()));
    }

    /// <summary>R-0014 NFR-1, with the time of the database left to the integration test.</summary>
    [Fact]
    public void A_statement_of_sixty_debts_is_drawn_in_under_a_second()
    {
        var writer = SampleStatements.Writer(SampleStatements.PersianRials, SampleStatements.Owing(moreDebts: 60));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _renderer.RenderPdf(writer.Document());
        _renderer.RenderPng(writer.Picture());
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 1);
    }

    /// <summary>The code is read back from the picture: every module that <see cref="QrDrawing.Modules"/> has is dark where it
    /// belongs, and the quiet zone is white.</summary>
    [Fact]
    public void The_qr_code_of_the_picture_holds_the_address()
    {
        const string Address = "https://building.example/sample-tower/statements/12";
        using var surface = SKSurface.Create(new SKImageInfo(300, 300));
        surface.Canvas.Clear(SKColors.White);
        QrDrawing.Draw(surface.Canvas, Address, 0, 0, 300, wholePixels: true);
        using var image = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(image);

        var modules = QrDrawing.Modules(Address);
        var size = 300 / modules.Count;
        var margin = (300 - (size * modules.Count)) / 2;
        Assert.True(size >= 5);
        for (var y = 0; y < modules.Count; y++)
        {
            for (var x = 0; x < modules.Count; x++)
            {
                var dark = bitmap.GetPixel(margin + (x * size) + (size / 2), margin + (y * size) + (size / 2)).Red < 128;
                Assert.Equal(modules[y][x], dark);
                Assert.False(dark && (x < 4 || y < 4 || x >= modules.Count - 4 || y >= modules.Count - 4));
            }
        }
    }

    private static int CountPages(string pdf) =>
        pdf.Split("/Type /Page").Length - 1 - (pdf.Split("/Type /Pages").Length - 1);

    private static void CompareWithGolden(string golden, byte[] png, SKBitmap actual)
    {
        var outputPath = Path.Combine(AppContext.BaseDirectory, "Statements", "Golden", golden);
        var sourcePath = Path.Combine(SourceDirectory(), "Statements", "Golden", golden);
        if (Environment.GetEnvironmentVariable("BUILDINGHUB_UPDATE_GOLDEN") == "1" || !File.Exists(outputPath))
        {
            File.WriteAllBytes(sourcePath, png);
            Assert.Fail($"Golden image written to {sourcePath}. Review it, commit it and run the tests again.");
        }

        using var expected = SKBitmap.Decode(File.ReadAllBytes(outputPath));
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);

        // Tolerate anti-aliasing differences between machines, not layout changes.
        var different = 0;
        for (var y = 0; y < expected.Height; y++)
        {
            for (var x = 0; x < expected.Width; x++)
            {
                var a = expected.GetPixel(x, y);
                var b = actual.GetPixel(x, y);
                if (Math.Abs(a.Red - b.Red) > 48 || Math.Abs(a.Green - b.Green) > 48 || Math.Abs(a.Blue - b.Blue) > 48)
                {
                    different++;
                }
            }
        }

        var share = (double)different / (expected.Width * expected.Height);
        if (share > 0.002)
        {
            File.WriteAllBytes(Path.Combine(Path.GetTempPath(), "actual-" + golden), png);
            Assert.Fail($"{share:P2} of pixels differ from {golden}; the new image is in {Path.GetTempPath()}actual-{golden}.");
        }
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetDirectoryName(Path.GetDirectoryName(path))!;
}
