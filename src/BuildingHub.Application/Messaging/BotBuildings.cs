using BuildingHub.Application.Access;
using BuildingHub.Application.Billing;
using BuildingHub.Application.Common;
using BuildingHub.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Messaging;

/// <summary>What members may do in a building now.</summary>
public enum BuildingUse
{
    Full,

    /// <summary>Archived, or suspended within its read-only period.</summary>
    ReadOnly,

    /// <summary>Its subscription is unpaid past the grace days, which makes it read-only too (R-0026 FR-8).</summary>
    Unpaid,
}

public sealed record BotBuilding(long TenantId, string? Route, string Name, BuildingUse Use);

/// <summary>
/// The buildings a person may enter in the bot, by the rules the site applies to every request in a building (R-0021 NFR-1):
/// an active membership and a role, and no suspension past its read-only period. Whatever the data of a button says goes
/// through <see cref="FindAsync"/> before the flow works in the building.
/// </summary>
public sealed class BotBuildings(IAppDb db, UserRoles roles, BillingStatus billing, TimeProvider clock)
{
    public async Task<IReadOnlyList<UserBuilding>> ListAsync(long userId, CancellationToken cancellationToken)
    {
        var buildings = await roles.GetBuildingsAsync(userId, cancellationToken);
        var ids = buildings.Select(b => b.TenantId).ToList();
        var now = clock.GetUtcNow();
        var closed = (await db.Tenants.AsNoTracking().Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, t.Status, t.ReadOnlyUntil }).ToListAsync(cancellationToken))
            .Where(t => Tenant.IsClosedAt(t.Status, t.ReadOnlyUntil, now))
            .Select(t => t.Id)
            .ToHashSet();
        return [.. buildings.Where(b => !closed.Contains(b.TenantId))];
    }

    /// <summary>The building, or null when the person may not enter it or it does not exist: the bot does not say which.</summary>
    public async Task<BotBuilding?> FindAsync(long userId, long tenantId, CancellationToken cancellationToken)
    {
        if ((await ListAsync(userId, cancellationToken)).FirstOrDefault(b => b.TenantId == tenantId) is not { } building)
        {
            return null;
        }

        var status = await db.Tenants.AsNoTracking().Where(t => t.Id == tenantId).Select(t => new { t.Status, t.ReadOnlyUntil }).SingleAsync(cancellationToken);
        var use = Tenant.IsReadOnlyAt(status.Status, status.ReadOnlyUntil, clock.GetUtcNow()) ? BuildingUse.ReadOnly
            : (await billing.EvaluateAsync(tenantId, cancellationToken)).IsReadOnly ? BuildingUse.Unpaid
            : BuildingUse.Full;
        return new BotBuilding(tenantId, building.Route, building.Name, use);
    }
}
