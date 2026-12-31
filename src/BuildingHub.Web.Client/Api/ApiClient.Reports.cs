using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Reports;
using BuildingHub.Web.Client.Formatting;

namespace BuildingHub.Web.Client.Api;

/// <summary>The reports and statements of the building entered (R-0014).</summary>
public sealed partial class ApiClient
{
    public Task<ApiResult<BuildingSummary>> GetBuildingSummaryAsync(ReportQuery query, CancellationToken cancellationToken = default) =>
        ReportAsync<BuildingSummary>("summary", query, cancellationToken);

    public Task<ApiResult<BlockSummary>> GetBlockSummaryAsync(ReportQuery query, CancellationToken cancellationToken = default) =>
        ReportAsync<BlockSummary>("blocks", query, cancellationToken);

    public Task<ApiResult<IncomeStatement>> GetIncomeStatementAsync(ReportQuery query, CancellationToken cancellationToken = default) =>
        ReportAsync<IncomeStatement>("income-statement", query, cancellationToken);

    public Task<ApiResult<BalanceSheet>> GetBalanceSheetAsync(ReportQuery query, CancellationToken cancellationToken = default) =>
        ReportAsync<BalanceSheet>("balance-sheet", query, cancellationToken);

    /// <summary>The expenses as owners and residents see them, without receipts and the names of people.</summary>
    public Task<ApiResult<ExpenseReport>> GetExpenseReportAsync(ReportQuery query, CancellationToken cancellationToken = default) =>
        ReportAsync<ExpenseReport>("expenses", query, cancellationToken);

    public Task<ApiResult<TrialBalanceResponse>> GetTrialBalanceAsync(ReportQuery query, CancellationToken cancellationToken = default) =>
        ReportAsync<TrialBalanceResponse>("trial-balance", query, cancellationToken);

    public Task<ApiResult<GeneralLedger>> GetGeneralLedgerAsync(ReportQuery query, CancellationToken cancellationToken = default) =>
        ReportAsync<GeneralLedger>("general-ledger", query, cancellationToken);

    public Task<ApiResult<AccountLedger>> GetAccountLedgerAsync(string code, ReportQuery query, CancellationToken cancellationToken = default) =>
        ReportAsync<AccountLedger>("accounts/" + Uri.EscapeDataString(code), query, cancellationToken);

    /// <summary>What an owner or resident was charged and paid; with <paramref name="own"/> one of the user's own tenures.</summary>
    public Task<ApiResult<TenureLedger>> GetTenureLedgerAsync(long tenureId, bool own, ReportQuery query, CancellationToken cancellationToken = default) =>
        ReportAsync<TenureLedger>(own ? $"own/tenures/{tenureId}" : $"tenures/{tenureId}", query, cancellationToken);

    /// <summary>Who has overdue debts today; <paramref name="sort"/> is <c>since</c>, <c>amount</c> or <c>apartment</c>.</summary>
    public Task<ApiResult<UnpaidList>> GetUnpaidAsync(
        UnpaidShown show, long? blockId, string sort, bool descending, int page, int pageSize, CancellationToken cancellationToken = default) =>
        GetAsync<UnpaidList>(
            InBuilding("reports/unpaid") + Query(
                ("show", show.ToString()), ("blockId", blockId), ("sort", sort), ("dir", descending ? "desc" : "asc"), ("page", page), ("pageSize", pageSize)),
            cancellationToken);

    /// <summary>The apartments with overdue debts, for owners and residents while a rule allows it.</summary>
    public Task<ApiResult<UnpaidApartments>> GetUnpaidApartmentsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<UnpaidApartments>(InBuilding("reports/unpaid/apartments"), cancellationToken);

    public Task<ApiResult<TenureStatement>> GetStatementAsync(long tenureId, CancellationToken cancellationToken = default) =>
        GetAsync<TenureStatement>(InBuilding($"reports/statements/{tenureId}"), cancellationToken);

    /// <summary>A statement as a file, for sharing it and for its text.</summary>
    public Task<ApiResult<byte[]>> GetStatementFileAsync(long tenureId, StatementFormat format, CancellationToken cancellationToken = default) =>
        GetAsync<byte[]>(StatementPath(tenureId, format), cancellationToken);

    /// <summary>The address of a statement as a file, for a link the browser opens with the session's cookie. It is in the
    /// language of the page.</summary>
    public string StatementAddress(long tenureId, StatementFormat format) => Prefix + StatementPath(tenureId, format);

    public Task<ApiResult<PagedList<StatementBatchSummary>>> ListStatementBatchesAsync(int page, int pageSize, CancellationToken cancellationToken = default) =>
        GetAsync<PagedList<StatementBatchSummary>>(InBuilding("reports/statement-batches") + Query(("page", page), ("pageSize", pageSize)), cancellationToken);

    public Task<ApiResult<StatementBatchPayers>> GetStatementBatchPayersAsync(long? blockId, CancellationToken cancellationToken = default) =>
        GetAsync<StatementBatchPayers>(InBuilding("reports/statement-batches/payers") + Query(("blockId", blockId)), cancellationToken);

    public Task<ApiResult<StatementBatchSummary>> GetStatementBatchAsync(long id, CancellationToken cancellationToken = default) =>
        GetAsync<StatementBatchSummary>(InBuilding($"reports/statement-batches/{id}"), cancellationToken);

    public Task<ApiResult<StatementBatchSummary>> StartStatementBatchAsync(StartStatementBatchRequest request) =>
        PostAsync<StatementBatchSummary>(InBuilding("reports/statement-batches"), request);

    public Task<ApiResult<StatementBatchSummary>> StopStatementBatchAsync(long id) =>
        PostAsync<StatementBatchSummary>(InBuilding($"reports/statement-batches/{id}/stop"));

    public Task<ApiResult<StatementBatchSummary>> ContinueStatementBatchAsync(long id) =>
        PostAsync<StatementBatchSummary>(InBuilding($"reports/statement-batches/{id}/continue"));

    /// <summary>The address of the zip of pictures of a batch, or of its one PDF.</summary>
    public string StatementBatchAddress(long id, bool pictures) =>
        Prefix + InBuilding($"reports/statement-batches/{id}/{(pictures ? "pictures" : "pdf")}");

    private string StatementPath(long tenureId, StatementFormat format) =>
        InBuilding($"reports/statements/{tenureId}") + Query(("format", format.ToString()), ("language", UiLanguage.Code));

    private Task<ApiResult<T>> ReportAsync<T>(string report, ReportQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return GetAsync<T>(InBuilding("reports/" + report) + query, cancellationToken);
    }
}
