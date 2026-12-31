using System.Diagnostics;
using System.Text;
using System.Text.Json;
using BuildingHub.Application.Statements;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Infrastructure.Statements;

namespace BuildingHub.Infrastructure.Tests.Statements;

/// <summary>What a batch of statements is made of (R-0014 FR-7): the names of its pictures and its one PDF.</summary>
public sealed class StatementBatchTests : IDisposable
{
    private static readonly DateOnly Today = SampleStatements.Today;

    private readonly SkiaStatementRenderer _renderer = new();

    public void Dispose() => _renderer.Dispose();

    [Fact]
    public void Pictures_are_named_by_apartment_and_role_and_never_by_person()
    {
        var names = StatementBatches.FileNames(
            [
                Payer("1", TenureKind.Residency), Payer("1", TenureKind.Ownership), Payer("1", TenureKind.Residency, Today.AddDays(-1)), Payer("1", TenureKind.Residency, Today.AddDays(-90)),
                Payer("الف-2", TenureKind.Residency, Today), Payer("a", TenureKind.Ownership), Payer("A", TenureKind.Ownership), Payer("../3 b:\\", TenureKind.Ownership),
            ],
            Today);

        Assert.Equal(
            [
                "1-resident.png", "1-owner.png", "1-former-resident.png", "1-former-resident-2.png",
                "الف-2-resident.png", "a-owner.png", "A-owner-2.png", "..-3-b---owner.png",
            ],
            names);
    }

    [Fact]
    public void One_pdf_holds_all_statements_each_from_a_page_of_its_own()
    {
        var (one, two) = (Document(0), Document(3));

        Assert.Equal(1 + 2 + 1, CountPages(_renderer.RenderPdf("All", [one, two, one])));
    }

    /// <summary>The PDF is drawn from what was stored with each picture.</summary>
    [Fact]
    public void A_stored_statement_is_drawn_like_the_one_it_was_stored_from()
    {
        var document = Document(3);
        var stored = JsonSerializer.Deserialize<StatementDocument>(JsonSerializer.Serialize(document))!;

        Assert.Equal(_renderer.RenderPages(document), _renderer.RenderPages(stored));
    }

    private static StatementDocument Document(int moreDebts) =>
        SampleStatements.Writer(SampleStatements.PersianRials, SampleStatements.Owing(moreDebts)).Document();

    private static PayerReference Payer(string apartment, TenureKind kind, DateOnly? to = null) => new(1, 1, apartment, kind, ["سارا نمونه"], new DateOnly(2024, 3, 20), to);

    private static int CountPages(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        return text.Split("/Type /Page").Length - text.Split("/Type /Pages").Length;
    }
}

/// <summary>How long the one PDF takes.</summary>
[Collection(nameof(MeasuredAlone))]
public sealed class StatementPdfVolumeTests
{
    /// <summary>The PDF is drawn in one go, so that of a building twice as large as planned for has to fit well into a chunk of
    /// 25 seconds.</summary>
    [Fact]
    public void The_pdf_of_eight_hundred_statements_is_drawn_in_under_ten_seconds()
    {
        using var renderer = new SkiaStatementRenderer();
        var document = SampleStatements.Writer(SampleStatements.PersianRials, SampleStatements.Owing(1)).Document();
        var watch = Stopwatch.StartNew();
        var pdf = renderer.RenderPdf("All", Enumerable.Repeat(document, 800));
        TestContext.Current.SendDiagnosticMessage($"800 statements: {watch.Elapsed.TotalSeconds:0.0} s, {pdf.Length / 1024} KB");
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10);
    }
}

/// <summary>Tests that measure time run after the others, not next to them.</summary>
[CollectionDefinition(nameof(MeasuredAlone), DisableParallelization = true)]
public sealed class MeasuredAlone;
