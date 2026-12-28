using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Payments;
using BuildingHub.Web.Client.Api;

namespace BuildingHub.Web.Client.Session;

/// <summary>How many claims wait for the manager of the building entered (R-0010 FR-3). The menu shows it to who reads them;
/// a page that reviews or records one refreshes it.</summary>
public sealed class WaitingClaims(ApiClient api, SessionState session, TimeProvider clock)
{
    private DateTimeOffset _loadedAt = DateTimeOffset.MinValue;
    private string? _route;
    private int _count;

    public event Action? Changed;

    /// <summary>The count for the building entered, or 0 when it is not known.</summary>
    public int Count => session.Route == _route ? _count : 0;

    /// <summary>Asks the server again, unless the count is recent and <paramref name="force"/> is false. A failure keeps the
    /// count shown: it is a hint, and the list loads its own data.</summary>
    public async Task RefreshAsync(bool force = false)
    {
        if (session.Route is not { } route || !session.HasAny(Role.Manager, Role.Auditor, Role.Administrator)
            || (!force && route == _route && clock.GetUtcNow() - _loadedAt < SupportCounts.MaxAge))
        {
            return;
        }

        if (route != _route)
        {
            (_route, _count) = (route, 0);
        }

        _loadedAt = clock.GetUtcNow();
        var result = await api.ListPaymentClaimsAsync(new ClaimQuery(ClaimStatus.Submitted), 1, 1);
        if (result.Value is { } waiting && route == _route && waiting.Total != _count)
        {
            _count = waiting.Total;
            Changed?.Invoke();
        }
    }
}
