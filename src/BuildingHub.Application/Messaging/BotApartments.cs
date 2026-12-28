using BuildingHub.Application.Access;
using BuildingHub.Application.Buildings;
using BuildingHub.Application.Common;
using BuildingHub.Application.Tenancy;
using BuildingHub.Contracts.Building;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Messaging;

/// <summary>An apartment the person owns or lives in now.</summary>
public sealed record OwnApartment(string Building, string Apartment, TenureKind Kind);

/// <summary>The person's own current apartments in every building they belong to, for the bot (R-0021 AC-1), read with the
/// site's data scope, one building at a time. A building closed to its members is left out, as on the site.</summary>
public sealed class BotApartments(IAppDb db, UserRoles roles, DataScopes scopes, TenantScope tenant, TimeProvider clock)
{
    public async Task<IReadOnlyList<OwnApartment>> ListAsync(long userId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var found = new List<OwnApartment>();
        foreach (var building in await roles.GetBuildingsAsync(userId, cancellationToken))
        {
            var status = await db.Tenants.AsNoTracking().Where(t => t.Id == building.TenantId).Select(t => new { t.Status, t.ReadOnlyUntil }).SingleAsync(cancellationToken);
            if (Tenant.IsClosedAt(status.Status, status.ReadOnlyUntil, now))
            {
                continue;
            }

            using (tenant.Visit(building.TenantId))
            {
                var today = (await db.Buildings.AsNoTracking().SingleAsync(cancellationToken)).DateOf(now);
                var ids = (await scopes.TenuresOfUserAsync(userId, cancellationToken)).Where(t => t.To is null || t.To >= today).Select(t => t.TenureId).ToList();
                var tenures = await (from t in db.Tenures.AsNoTracking()
                                     join a in db.Apartments.AsNoTracking() on t.ApartmentId equals a.Id
                                     where ids.Contains(t.Id)
                                     select new { t.Kind, a.BlockId, a.Number }).ToListAsync(cancellationToken);
                var blocks = await ShownBlocks.ByIdAsync(db, cancellationToken);
                found.AddRange(tenures
                    .Select(t => new OwnApartment(building.Name, ApartmentLabel.Of(blocks.Find(t.BlockId)?.Name, t.Number), t.Kind))
                    .OrderBy(a => a.Apartment, StringComparer.Ordinal).ThenBy(a => a.Kind));
            }
        }

        return found;
    }
}
