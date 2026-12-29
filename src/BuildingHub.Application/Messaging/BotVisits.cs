using BuildingHub.Application.Access;
using BuildingHub.Application.Tenancy;
using BuildingHub.Domain.Access;

namespace BuildingHub.Application.Messaging;

/// <summary>The bot working in a building for a person, with the roles they hold there; dispose it to leave.</summary>
internal sealed record BotVisit(BotBuilding Building, IReadOnlySet<Role> Roles, Role ActingRole, IDisposable Tenant, IDisposable Acting) : IDisposable
{
    public void Dispose()
    {
        Acting.Dispose();
        Tenant.Dispose();
    }
}

/// <summary>
/// Enters a building for a flow that needs a role, by the role sets of the site's policies (R-0021 NFR-1, FR-9, FR-10). What the
/// use cases read of the request then says the same as on the site: the roles, for data scopes, and the acting role, for the
/// audit log (R-0004 FR-7).
/// </summary>
public sealed class BotVisits(BotBuildings buildings, UserRoles roles, TenantScope tenant, BotActor actor)
{
    /// <summary>Null when the person may not enter the building or holds none of the <paramref name="allowed"/> roles there now;
    /// the bot does not say which.</summary>
    internal async Task<BotVisit?> EnterAsync(long userId, long tenantId, IReadOnlyList<Role> allowed, CancellationToken cancellationToken)
    {
        if (await buildings.FindAsync(userId, tenantId, cancellationToken) is not { } building)
        {
            return null;
        }

        var visit = tenant.Visit(tenantId);
        IReadOnlySet<Role> held;
        try
        {
            held = (await roles.GetAsync(userId, cancellationToken)).ToHashSet();
        }
        catch
        {
            visit.Dispose();
            throw;
        }

        if (allowed.Where(held.Contains).Select(r => (Role?)r).FirstOrDefault() is not { } acting)
        {
            visit.Dispose();
            return null;
        }

        return new BotVisit(building, held, acting, visit, actor.As(held, acting));
    }
}
