using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Reports;
using BuildingHub.Web.Client.Api;
using BuildingHub.Web.Client.Resources;
using BuildingHub.Web.Client.Session;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;

namespace BuildingHub.Web.Client.Features.Reports;

/// <summary>What the frame around a report needs from its page.</summary>
public interface IReportPage
{
    Role[] Readers { get; }

    ReportQuery Query { get; }

    /// <summary>The period of the report on the page. It stays while another one is loading, so the buttons keep their place and
    /// the focus.</summary>
    ReportPeriod? Period { get; }

    bool Loading { get; }

    /// <summary>False while something has to be chosen first, such as an account.</summary>
    bool CanLoad { get; }

    bool HasReport { get; }

    ApiProblem? Problem { get; }

    /// <summary>Goes to the same report with other choices.</summary>
    void Show(ReportQuery query);

    Task LoadAsync();
}

/// <summary>
/// A report with a period (R-0014 FR-3, FR-4). The address has every choice, so the period is kept from one report to the next
/// and the back button works; a page only says which report it loads and draws it.
/// </summary>
public abstract class ReportPage<T> : ComponentBase, IReportPage
    where T : class
{
    private (ReportQuery Query, object? Subject)? _shown;
    private int _request;

    [Inject] protected IStringLocalizer<Strings> L { get; set; } = null!;

    [Inject] protected ApiClient Api { get; set; } = null!;

    [Inject] protected SessionState Session { get; set; } = null!;

    [Inject] protected NavigationManager Navigation { get; set; } = null!;

    /// <summary>The route of the building, entered by the layout.</summary>
    [Parameter] public string Building { get; set; } = string.Empty;

    [SupplyParameterFromQuery(Name = "period")] public string? PeriodText { get; set; }

    [SupplyParameterFromQuery(Name = "on")] public string? OnText { get; set; }

    [SupplyParameterFromQuery(Name = "from")] public string? FromText { get; set; }

    [SupplyParameterFromQuery(Name = "to")] public string? ToText { get; set; }

    [SupplyParameterFromQuery(Name = "fund")] public string? FundText { get; set; }

    [SupplyParameterFromQuery(Name = "blockId")] public string? BlockText { get; set; }

    [SupplyParameterFromQuery(Name = "wholeBuilding")] public string? WholeBuildingText { get; set; }

    [SupplyParameterFromQuery(Name = "categoryId")] public string? CategoryText { get; set; }

    [SupplyParameterFromQuery(Name = "page")] public string? PageText { get; set; }

    public virtual Role[] Readers => ReportText.Everyone;

    public ReportQuery Query { get; private set; } = new();

    public ReportPeriod? Period { get; private set; }

    public bool Loading { get; private set; }

    public bool HasReport => Report is not null && !Loading;

    public ApiProblem? Problem { get; private set; }

    protected T? Report { get; private set; }

    /// <summary>What the report is about besides its query, such as an account; it loads again when that changes.</summary>
    protected virtual object? Subject => null;

    public virtual bool CanLoad => true;

    protected abstract Task<ApiResult<T>> FetchAsync(ReportQuery query);

    protected abstract ReportPeriod PeriodOf(T report);

    public void Show(ReportQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        Navigation.NavigateTo(new Uri(Navigation.Uri).GetLeftPart(UriPartial.Path) + query);
    }

    public async Task LoadAsync()
    {
        var request = ++_request;
        Loading = true;
        var result = await FetchAsync(Query);
        if (request != _request)
        {
            // Another period was chosen meanwhile; its answer counts.
            return;
        }

        (Loading, Problem, Report) = (false, result.Problem, result.Value);
        if (result.Value is { } report)
        {
            Period = PeriodOf(report);
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        Query = ReportQuery.Parse(PeriodText, OnText, FromText, ToText, FundText, BlockText, WholeBuildingText, CategoryText, PageText);
        if (_shown == (Query, Subject) || !Session.HasAny(Readers))
        {
            return;
        }

        _shown = (Query, Subject);
        if (CanLoad)
        {
            await LoadAsync();
        }
        else
        {
            _request++;
            (Loading, Problem, Report) = (false, null, null);
        }
    }

    /// <summary>The address of another report with the same period.</summary>
    protected string Href(string report) => Session.Href("reports/" + report) + Query.PeriodOnly;
}
