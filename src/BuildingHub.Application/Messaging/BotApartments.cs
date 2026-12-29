using BuildingHub.Application.Access;
using BuildingHub.Application.Buildings;
using BuildingHub.Application.Common;
using BuildingHub.Application.Tenancy;
using BuildingHub.Contracts.Building;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Messaging;

/// <summary>An apartment the person owns or lives in, or did until <see cref="LeftOn"/>.</summary>
public sealed record OwnApartment(long TenantId, long TenureId, string Building, string Apartment, TenureKind Kind, DateOnly? LeftOn);

/// <summary>The person's own apartments in every building they may enter, for the bot (R-0021 AC-1), read with the site's data
/// scope, one building at a time. As on the site, those they left stay, after the current ones.</summary>
public sealed class BotApartments(IAppDb db, BotBuildings buildings, DataScopes scopes, TenantScope tenant, TimeProvider clock)
{
    public async Task<IReadOnlyList<OwnApartment>> ListAsync(long userId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var found = new List<OwnApartment>();
        foreach (var building in await buildings.ListAsync(userId, cancellationToken))
        {
            using (tenant.Visit(building.TenantId))
            {
                var today = (await db.Buildings.AsNoTracking().SingleAsync(cancellationToken)).DateOf(now);
                var ids = (await scopes.TenuresOfUserAsync(userId, cancellationToken)).Select(t => t.TenureId).ToList();
                var tenures = await (from t in db.Tenures.AsNoTracking()
                                     join a in db.Apartments.AsNoTracking() on t.ApartmentId equals a.Id
                                     where ids.Contains(t.Id)
                                     select new { t.Id, t.Kind, t.ToDate, a.BlockId, a.Number }).ToListAsync(cancellationToken);
                var blocks = await ShownBlocks.ByIdAsync(db, cancellationToken);
                found.AddRange(tenures.Select(t => new OwnApartment(
                    building.TenantId, t.Id, building.Name, ApartmentLabel.Of(blocks.Find(t.BlockId)?.Name, t.Number), t.Kind, t.ToDate < today ? t.ToDate : null)));
            }
        }

        return [.. found.OrderBy(a => a.LeftOn is not null).ThenBy(a => a.Building, StringComparer.Ordinal).ThenBy(a => a.Apartment, StringComparer.Ordinal).ThenBy(a => a.Kind)];
    }
}
