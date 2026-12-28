using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Messaging;
using BuildingHub.Application.Tenancy;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Identity;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Access;

/// <summary>
/// A verified person's own name (R-0021 FR-14, R-0023 FR-9b; ADR 0021 point 5): only the person changes it, in the bot or
/// on the site. The account and every building record linked to the person take the new name, and each building sees the
/// change for 30 days. A manager or the administrator can only ask the person, in their chat, to correct it. Audited in the
/// platform chain and in the chain of each building, without the names.
/// </summary>
public sealed class PersonNameChanges(IAppDb db, IUserAccounts users, AuditLog audit, TenantScope tenant, TimeProvider clock)
{
    /// <summary>Changes the name of the person who owns <paramref name="userId"/> and returns it as it is now.</summary>
    public Task<Result<string>> ChangeAsync(long userId, string? firstName, string? lastName, CancellationToken cancellationToken) =>
        db.InTransactionAsync<string>(
            async token =>
            {
                var person = await db.VerifiedPersons.SingleOrDefaultAsync(p => p.UserAccountId == userId && p.MergedIntoId == null, token);
                if (person is null)
                {
                    return new DomainError(IdentityErrors.NotVerified);
                }

                var (oldFirst, oldLast) = (person.FirstName, person.LastName);
                var errors = person.Rename(firstName, lastName);
                if (errors.Count > 0)
                {
                    return Result.Failure<string>(errors);
                }

                List<string> changed = [];
                if (person.FirstName != oldFirst)
                {
                    changed.Add("firstName");
                }

                if (person.LastName != oldLast)
                {
                    changed.Add("lastName");
                }

                if (changed.Count == 0)
                {
                    return person.DisplayName;
                }

                await users.RenameAsync(userId, person.DisplayName, token);
                var buildings = await db.Parties.IgnoreQueryFilters().Where(p => p.PersonId == person.Id).Select(p => p.TenantId).Distinct().Order().ToListAsync(token);
                audit.Record("identity.name_changed", nameof(VerifiedPerson), person.Id, new { Fields = changed, Buildings = buildings.Count }, userId);
                await db.SaveAsync(token);
                var now = clock.GetUtcNow();
                foreach (var building in buildings)
                {
                    using (tenant.Visit(building))
                    {
                        foreach (var party in await db.Parties.Where(p => p.PersonId == person.Id).ToListAsync(token))
                        {
                            party.TakeName(person.FirstName, person.LastName, now);
                            audit.Record("identity.name_changed", nameof(BuildingParty), party.Id, new { Fields = changed }, userId);
                        }

                        await db.SaveAsync(token);
                    }
                }

                return person.DisplayName;
            },
            cancellationToken);

    /// <summary>The building's manager asks the person linked to a record to correct their name, at most once a day.</summary>
    public Task<Result<bool>> AskForPartyAsync(long partyId, CancellationToken cancellationToken) =>
        db.InTransactionAsync<bool>(
            async token =>
            {
                var party = await db.Parties.SingleOrDefaultAsync(p => p.Id == partyId, token);
                if (party is null)
                {
                    return new DomainError(Contracts.Errors.ErrorCodes.NotFound);
                }

                if (party.PersonId is not { } personId)
                {
                    return new DomainError(MessagingErrors.NoLinkedChat);
                }

                var now = clock.GetUtcNow();
                if (!party.CanAskForName(now))
                {
                    return new DomainError(PartyErrors.NameRequestedRecently);
                }

                var building = await db.Buildings.AsNoTracking().Select(b => b.Name).SingleAsync(token);
                if (await db.NotifyPersonAsync(personId, BotText.For(null).Format("NameRequestedByBuilding", building, party.DisplayName), now, token) == 0)
                {
                    return new DomainError(MessagingErrors.NoLinkedChat);
                }

                party.AskForName(now);
                audit.Record("parties.name_requested", nameof(BuildingParty), party.Id);
                await db.SaveAsync(token);
                return true;
            },
            cancellationToken);

    /// <summary>The administrator asks the person who owns <paramref name="userId"/> to correct their name.</summary>
    public Task<Result<bool>> AskForUserAsync(long userId, CancellationToken cancellationToken) =>
        db.InTransactionAsync<bool>(
            async token =>
            {
                if (await users.FindAsync(userId, token) is null)
                {
                    return new DomainError(Contracts.Errors.ErrorCodes.NotFound);
                }

                var person = await db.VerifiedPersons.AsNoTracking().SingleOrDefaultAsync(p => p.UserAccountId == userId && p.MergedIntoId == null, token);
                if (person is null
                    || await db.NotifyPersonAsync(person.Id, BotText.For(null).Format("NameRequestedByPlatform", person.DisplayName), clock.GetUtcNow(), token) == 0)
                {
                    return new DomainError(MessagingErrors.NoLinkedChat);
                }

                audit.Record("identity.name_requested", nameof(VerifiedPerson), person.Id, new { UserId = userId });
                await db.SaveAsync(token);
                return true;
            },
            cancellationToken);
}
