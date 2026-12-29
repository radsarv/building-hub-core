using BuildingHub.Application.Access;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Contracts.Messaging;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Identity;
using BuildingHub.Domain.Messaging;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Messaging;

public static class MessengerLinkQueries
{
    /// <summary>The links that work now: open, and verified with the mobile their person has now. A link verified with an
    /// older mobile is suspended (R-0021 FR-6, AC-4) and gets no notice and no approval request.</summary>
    public static IQueryable<MessengerAccount> ActiveLinks(this IAppDb db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.MessengerAccounts.Where(a => a.EndedAt == null && db.VerifiedPersons.Any(p => p.Id == a.PersonId && p.Mobile == a.VerifiedMobile));
    }
}

/// <summary>
/// The signed-in user's own messengers on the site (R-0021 FR-4, FR-7): the linked chats, disconnecting one, and a code
/// that links a chat where the messenger cannot share contacts, and whether a chat gets notices (FR-11). Audited in the platform chain.
/// </summary>
public sealed class MessengerLinks(IAppDb db, IUserAccounts users, MessengerChannels channels, OneTimeLinks links, AuditLog audit, TimeProvider clock)
{
    public async Task<AccountMessengersResponse> GetAsync(long userId, CancellationToken cancellationToken)
    {
        var person = await db.VerifiedPersons.AsNoTracking().SingleOrDefaultAsync(p => p.UserAccountId == userId && p.MergedIntoId == null, cancellationToken);
        var open = person is null
            ? []
            : await db.MessengerAccounts.AsNoTracking().Where(a => a.PersonId == person.Id && a.EndedAt == null).OrderBy(a => a.LinkedAt).ToListAsync(cancellationToken);
        return new AccountMessengersResponse(
            person?.FirstName,
            person?.LastName,
            [.. open.Select(a => new AccountMessenger(
                a.Id,
                (Contracts.Tenancy.Messenger)(int)a.Messenger,
                a.Handle,
                a.LinkedAt,
                a.VerifiedMobile != person!.Mobile,
                a.WantsNotices))],
            person?.Mobile is not null && await UsesCodesAsync(cancellationToken));
    }

    /// <summary>Ends one of the user's links (FR-7). The chat is told, forgets what it was asked, and the sign-in and reset
    /// links it may still hold stop working. Sharing the contact again from the same messenger account links it again.</summary>
    public Task<Result<AccountMessengersResponse>> DisconnectAsync(long userId, long id, CancellationToken cancellationToken) =>
        db.InTransactionAsync<AccountMessengersResponse>(
            async token =>
            {
                var link = await db.MessengerAccounts.SingleOrDefaultAsync(
                    a => a.Id == id && a.EndedAt == null && db.VerifiedPersons.Any(p => p.Id == a.PersonId && p.UserAccountId == userId), token);
                if (link is null)
                {
                    return new DomainError(Contracts.Errors.ErrorCodes.NotFound);
                }

                var now = clock.GetUtcNow();
                link.End(now);
                var conversation = await db.Conversations.SingleOrDefaultAsync(c => c.Messenger == link.Messenger && c.ChatId == link.ChatId, token);
                conversation?.Reset(now);
                await links.RevokeAllAsync(userId, token);
                db.OutboundMessages.Add(OutboundMessage.Queue(link.Messenger, link.ChatId, BotText.For((await users.FindAsync(userId, token))?.Language)["LinkEnded"], now));
                audit.Record("messaging.unlinked", nameof(MessengerAccount), link.Id, new { Messenger = link.Messenger.ToString() });
                await db.SaveAsync(token);
                return await GetAsync(userId, token);
            },
            cancellationToken);

    /// <summary>Turns the notices about charges and claims on or off for one of the user's chats (FR-11).</summary>
    public Task<Result<AccountMessengersResponse>> SetNoticesAsync(long userId, long id, bool wanted, CancellationToken cancellationToken) =>
        db.InTransactionAsync<AccountMessengersResponse>(
            async token =>
            {
                var link = await db.MessengerAccounts.SingleOrDefaultAsync(
                    a => a.Id == id && a.EndedAt == null && db.VerifiedPersons.Any(p => p.Id == a.PersonId && p.UserAccountId == userId), token);
                if (link is null)
                {
                    return new DomainError(Contracts.Errors.ErrorCodes.NotFound);
                }

                if (link.WantsNotices != wanted)
                {
                    link.ChooseNotices(wanted);
                    audit.Record("messaging.notices_chosen", nameof(MessengerAccount), link.Id, new { Messenger = link.Messenger.ToString(), Wanted = wanted });
                    await db.SaveAsync(token);
                }

                return await GetAsync(userId, token);
            },
            cancellationToken);

    /// <summary>A code for the signed-in verified user to type in the chat (FR-4), in place of their earlier one. Refused
    /// while the bot's messenger shares contacts, which proves the number as well.</summary>
    public Task<Result<LinkCodeResponse>> IssueCodeAsync(long userId, CancellationToken cancellationToken) =>
        db.InTransactionAsync<LinkCodeResponse>(
            async token =>
            {
                if (!await db.PlatformSettings.AsNoTracking().AnyAsync(s => s.BotTokenProtected != null, token))
                {
                    return new DomainError(MessagingErrors.BotNotConfigured);
                }

                if (!await UsesCodesAsync(token))
                {
                    return new DomainError(MessagingErrors.LinkCodeNotNeeded);
                }

                if (!await db.VerifiedPersons.AnyAsync(p => p.UserAccountId == userId && p.Mobile != null, token))
                {
                    return new DomainError(IdentityErrors.NotVerified);
                }

                var now = clock.GetUtcNow();
                foreach (var open in await db.AccessCodes
                    .Where(c => c.UserId == userId && c.Purpose == AccessCodePurpose.MessengerLink && c.UsedAt == null && c.RevokedAt == null)
                    .ToListAsync(token))
                {
                    open.Revoke(now);
                }

                var (code, text) = AccessCode.Issue(userId, AccessCodePurpose.MessengerLink, now);
                db.AccessCodes.Add(code);
                await db.SaveAsync(token);
                audit.Record("messaging.link_code_issued", nameof(AccessCode), code.Id, new { code.ExpiresAt });
                await db.SaveAsync(token);
                return new LinkCodeResponse(text, code.ExpiresAt);
            },
            cancellationToken);

    /// <summary>Uses up the code a chat sent and returns its account, or <see cref="MessagingErrors.LinkCodeExpired"/> or
    /// <see cref="MessagingErrors.LinkCodeInvalid"/>. Both are audited and saved.</summary>
    internal async Task<Result<long>> UseCodeAsync(string text, CancellationToken cancellationToken)
    {
        var hash = AccessCode.HashOf(text);
        var code = hash is null
            ? null
            : await db.AccessCodes.FirstOrDefaultAsync(
                c => c.Purpose == AccessCodePurpose.MessengerLink && c.CodeHash == hash && c.UsedAt == null && c.RevokedAt == null, cancellationToken);
        var now = clock.GetUtcNow();
        if (code is null || code.IsExpired(now))
        {
            var reason = code is null ? MessagingErrors.LinkCodeInvalid : MessagingErrors.LinkCodeExpired;
            audit.Record("messaging.link_code_refused", nameof(AccessCode), code?.Id, new { Reason = reason }, code?.UserId);
            await db.SaveAsync(cancellationToken);
            return new DomainError(reason);
        }

        code.Use(now);
        audit.Record("messaging.link_code_used", nameof(AccessCode), code.Id, null, code.UserId);
        // Saved before the chat is linked: the linking transaction starts with a clean context, and a code never works twice.
        await db.SaveAsync(cancellationToken);
        return code.UserId;
    }

    private async Task<bool> UsesCodesAsync(CancellationToken cancellationToken)
    {
        var settings = await db.PlatformSettings.AsNoTracking().SingleAsync(cancellationToken);
        return settings.BotConfigured && channels.For(settings.BotMessenger) is { Capabilities.ContactSharing: false };
    }
}
