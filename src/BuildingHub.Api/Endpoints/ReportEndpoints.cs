using BuildingHub.Api.Access;
using BuildingHub.Application.Reports;
using BuildingHub.Application.Statements;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Reports;

namespace BuildingHub.Api.Endpoints;

/// <summary>The reports of a building (R-0014), under <c>/buildings/{route}/reports</c>. Each takes the same period: a
/// <c>period</c> around the day <c>on</c>, or the days <c>from</c> to <c>to</c>; without any, the current fiscal year. The books are
/// for the manager, the auditor, the administrator and, within their terms, past managers. Owners and residents read the ledger of
/// their own tenures and, without the names of payers, the reports of the building (FR-5). A statement is about today and has no period.</summary>
internal static class ReportEndpoints
{
    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder building)
    {
        var reports = building.MapGroup("/reports").WithTags("Reports");
        reports.MapGet("/trial-balance", async ([AsParameters] PeriodQuery period, [AsParameters] LineQuery lines, LedgerBooks books, CancellationToken cancellationToken) =>
                Problems.From(await books.TrialBalanceAsync(period.Choice, lines.Filter, cancellationToken)))
            .Reports<TrialBalanceResponse>("GetTrialBalance", Policies.LedgerRead);
        reports.MapGet("/general-ledger", async ([AsParameters] PeriodQuery period, [AsParameters] LineQuery lines, LedgerBooks books, CancellationToken cancellationToken) =>
                Problems.From(await books.GeneralLedgerAsync(period.Choice, lines.Filter, cancellationToken)))
            .Reports<GeneralLedger>("GetGeneralLedger", Policies.LedgerRead);
        reports.MapGet("/accounts/{code}", async (
                string code, [AsParameters] PeriodQuery period, [AsParameters] LineQuery lines, int? page, int? pageSize, LedgerBooks books, CancellationToken cancellationToken) =>
                Problems.From(await books.AccountLedgerAsync(code, period.Choice, lines.Filter, page, pageSize, cancellationToken)))
            .Reports<AccountLedger>("GetAccountLedger", Policies.LedgerRead)
            .ProducesProblem(StatusCodes.Status404NotFound);
        reports.MapGet("/income-statement", async ([AsParameters] PeriodQuery period, [AsParameters] LineQuery lines, FinancialStatements statements, CancellationToken cancellationToken) =>
                Problems.From(await statements.IncomeAsync(period.Choice, lines.Filter, cancellationToken)))
            .Reports<IncomeStatement>("GetIncomeStatement", Policies.ScopedRead);
        reports.MapGet("/balance-sheet", async ([AsParameters] PeriodQuery period, FinancialStatements statements, CancellationToken cancellationToken) =>
                Problems.From(await statements.BalanceAsync(period.Choice, cancellationToken)))
            .Reports<BalanceSheet>("GetBalanceSheet", Policies.ScopedRead);
        reports.MapGet("/summary", async ([AsParameters] PeriodQuery period, long? blockId, bool? wholeBuilding, BuildingReports service, CancellationToken cancellationToken) =>
                Problems.From(await service.SummaryAsync(period.Choice, blockId, wholeBuilding == true, cancellationToken)))
            .Reports<BuildingSummary>("GetBuildingSummary", Policies.ScopedRead);
        reports.MapGet("/blocks", async ([AsParameters] PeriodQuery period, BuildingReports service, CancellationToken cancellationToken) =>
                Problems.From(await service.BlocksAsync(period.Choice, cancellationToken)))
            .Reports<BlockSummary>("GetBlockSummary", Policies.ScopedRead);
        reports.MapGet("/expenses", async (
                [AsParameters] PeriodQuery period, long? categoryId, long? blockId, bool? wholeBuilding, int? page, int? pageSize, ExpenseReports service, CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(period.Choice, categoryId, blockId, wholeBuilding == true, page, pageSize, cancellationToken)))
            .Reports<ExpenseReport>("GetExpenseReport", Policies.ScopedRead);

        // Who owes is for those who read everything; members get apartment numbers, and only when a rule allows it (FR-6).
        reports.MapGet("/unpaid", async (
                UnpaidShown? show, long? blockId, string? sort, string? dir, int? page, int? pageSize, UnpaidDebts service, CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(show ?? UnpaidShown.All, blockId, sort, dir, page, pageSize, cancellationToken)))
            .Reports<UnpaidList>("GetUnpaidDebts", Policies.ManagementRead);
        reports.MapGet("/unpaid/apartments", async (UnpaidDebts service, CancellationToken cancellationToken) =>
                Problems.From(await service.ApartmentsAsync(cancellationToken)))
            .Reports<UnpaidApartments>("GetUnpaidApartments", Policies.OwnTenures);
        reports.MapGet("/tenures/{tenureId:long}", async (
                long tenureId, [AsParameters] PeriodQuery period, FundCode? fund, int? page, int? pageSize, TenureLedgers ledgers, CancellationToken cancellationToken) =>
                Problems.From(await ledgers.GetAsync(tenureId, period.Choice, fund, page, pageSize, cancellationToken)))
            .Reports<TenureLedger>("GetTenureLedger", Policies.LedgerRead)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // The answer is about the user's own tenures only (R-0004 FR-5).
        reports.MapGet("/own/tenures/{tenureId:long}", async (
                long tenureId, [AsParameters] PeriodQuery period, FundCode? fund, int? page, int? pageSize, TenureLedgers ledgers, CancellationToken cancellationToken) =>
                Problems.From(await ledgers.GetOwnAsync(tenureId, period.Choice, fund, page, pageSize, cancellationToken)))
            .Reports<TenureLedger>("GetOwnTenureLedger", Policies.OwnTenures)
            .ProducesProblem(StatusCodes.Status404NotFound);

        // One address for everyone, because a forwarded QR code is opened by whoever has it (AC-4).
        reports.MapGet("/statements/{tenureId:long}", async (
                long tenureId, StatementFormat? format, string? language, TenureStatements statements, StatementFiles files, HttpContext context, CancellationToken cancellationToken) =>
            {
                // Shared computers keep no copy.
                context.Response.Headers.CacheControl = "private, no-store";
                if (format is null)
                {
                    return Problems.From(await statements.GetAsync(tenureId, cancellationToken));
                }

                var file = await files.GetAsync(tenureId, format.Value, language, cancellationToken);
                return file.IsSuccess ? TypedResults.File(file.Value.Content, file.Value.ContentType, file.Value.Name) : Problems.From(file.Errors);
            })
            .Reports<TenureStatement>("GetTenureStatement", Policies.ScopedRead)
            .Produces(StatusCodes.Status200OK, contentType: "image/png", additionalContentTypes: ["application/pdf", "text/plain", "text/csv"])
            .ProducesProblem(StatusCodes.Status404NotFound);
        MapStatementBatches(reports.MapGroup("/statement-batches"));
        return building;
    }

    /// <summary>Statements of all tenures at once, for the active manager and nobody else (FR-7).</summary>
    private static void MapStatementBatches(RouteGroupBuilder batches)
    {
        batches.MapGet("/", async (int? page, int? pageSize, StatementBatches service, CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(page, pageSize, cancellationToken)))
            .Reports<PagedList<StatementBatchSummary>>("GetStatementBatches", Policies.Management);
        batches.MapGet("/payers", async (long? blockId, StatementBatches service, CancellationToken cancellationToken) =>
                Problems.From(await service.PayersAsync(blockId, cancellationToken)))
            .Reports<StatementBatchPayers>("GetStatementBatchPayers", Policies.Management);
        batches.MapPost("/", async (StartStatementBatchRequest request, StatementBatches service, CancellationToken cancellationToken) =>
                Problems.From(await service.StartAsync(request, cancellationToken)))
            .Reports<StatementBatchSummary>("StartStatementBatch", Policies.Management)
            .ProducesProblem(StatusCodes.Status409Conflict);
        batches.MapGet("/{id:long}", async (long id, StatementBatches service, CancellationToken cancellationToken) =>
                Problems.From(await service.GetAsync(id, cancellationToken)))
            .Reports<StatementBatchSummary>("GetStatementBatch", Policies.Management)
            .ProducesProblem(StatusCodes.Status404NotFound);
        batches.MapPost("/{id:long}/stop", async (long id, StatementBatches service, CancellationToken cancellationToken) =>
                Problems.From(await service.StopAsync(id, cancellationToken)))
            .Reports<StatementBatchSummary>("StopStatementBatch", Policies.Management)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        batches.MapPost("/{id:long}/continue", async (long id, StatementBatches service, CancellationToken cancellationToken) =>
                Problems.From(await service.ContinueAsync(id, cancellationToken)))
            .Reports<StatementBatchSummary>("ContinueStatementBatch", Policies.Management)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        batches.MapGet("/{id:long}/pdf", async (long id, StatementBatches service, HttpContext context, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "private, no-store";
                var pdf = await service.PdfAsync(id, cancellationToken);
                return pdf.IsSuccess ? TypedResults.Stream(pdf.Value.Content, "application/pdf", pdf.Value.Name) : Problems.From(pdf.Errors);
            })
            .Downloads("DownloadStatementBatchPdf", "application/pdf");
        batches.MapGet("/{id:long}/pictures", async (long id, StatementBatches service, HttpContext context, CancellationToken cancellationToken) =>
            {
                context.Response.Headers.CacheControl = "private, no-store";
                var pictures = await service.PicturesAsync(id, cancellationToken);
                return pictures.IsSuccess
                    ? TypedResults.Stream(output => pictures.Value.WriteAsync(output, cancellationToken), "application/zip", pictures.Value.Name)
                    : Problems.From(pictures.Errors);
            })
            .Downloads("DownloadStatementBatchPictures", "application/zip");
    }

    private static void Downloads(this RouteHandlerBuilder endpoint, string name, string contentType) => endpoint
        .RequirePolicy(Policies.Management)
        .WithName(name)
        .Produces(StatusCodes.Status200OK, contentType: contentType)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

    private static RouteHandlerBuilder Reports<T>(this RouteHandlerBuilder endpoint, string name, string policy) => endpoint
        .RequirePolicy(policy)
        .WithName(name)
        .Produces<T>()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden);

    /// <summary>The period in the query string of every report.</summary>
    internal readonly record struct PeriodQuery(ReportPeriodKind? Period, DateOnly? On, DateOnly? From, DateOnly? To)
    {
        public PeriodChoice Choice => new(Period, On, From, To);
    }

    /// <summary>The lines a report counts, in the query string.</summary>
    internal readonly record struct LineQuery(FundCode? Fund, long? BlockId, bool? WholeBuilding)
    {
        public LineFilter Filter => new(Fund, BlockId, WholeBuilding == true);
    }
}
