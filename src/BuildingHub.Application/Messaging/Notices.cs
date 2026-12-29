using BuildingHub.Application.Access;
using BuildingHub.Application.Buildings;
using BuildingHub.Application.Common;
using BuildingHub.Contracts.Building;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Messaging;

/// <summary>
/// Notices to people's chats with the bot, in the language of their account. They are queued in the transaction of the change
/// they report and sent after it (<see cref="Outbox"/>); the caller saves. What concerns the account itself goes to every chat
/// of the person that works. Notices about money of a building (R-0021 FR-11) go to its active members only, and only to the
/// chats that want them.
/// </summary>
public sealed class Notices(IAppDb db, IUserAccounts users, TimeProvider clock)
{
    /// <summary>Tells the person something about their account; returns how many chats it goes to.</summary>
    internal async Task<int> TellPersonAsync(long personId, Func<BotText, string> write, CancellationToken cancellationToken)
    {
        var chats = await db.ActiveLinks().AsNoTracking().Where(a => a.PersonId == personId).ToListAsync(cancellationToken);
        if (chats.Count > 0)
        {
            var userId = await db.VerifiedPersons.Where(p => p.Id == personId).Select(p => p.UserAccountId).SingleAsync(cancellationToken);
            var account = userId is { } id ? await users.FindAsync(id, cancellationToken) : null;
            var text = write(BotText.For(account?.Language));
            chats.ForEach(c => Queue(c, text));
        }

        return chats.Count;
    }

    /// <summary>Tells every payer of the charge what they owe of it, in one message for all their tenures. Runs in the
    /// building.</summary>
    internal async Task ChargeIssuedAsync(ChargeBatch batch, IReadOnlyCollection<Obligation> debts, CancellationToken cancellationToken)
    {
        var owed = debts.GroupBy(d => d.TenureId).ToDictionary(g => g.Key, g => g.Sum(d => d.AmountRials));
        var tenures = await db.Tenures.AsNoTracking().Include(t => t.CoOwners).Where(t => owed.Keys.Contains(t.Id)).ToListAsync(cancellationToken);
        var parties = tenures.SelectMany(t => t.PeopleIds()).Distinct().ToList();
        var payers = await db.Parties.AsNoTracking()
            .Where(p => parties.Contains(p.Id))
            .Join(db.VerifiedPersons, p => p.PersonId, v => v.Id, (p, v) => new { PartyId = p.Id, v.UserAccountId })
            .Where(p => p.UserAccountId != null)
            .ToDictionaryAsync(p => p.PartyId, p => p.UserAccountId!.Value, cancellationToken);
        if (payers.Count == 0)
        {
            return;
        }

        var building = await db.Buildings.AsNoTracking().Select(b => b.Name).SingleAsync(cancellationToken);
        var labels = await ApartmentsAsync(tenures, cancellationToken);
        var byUser = tenures.OrderBy(t => t.Id)
            .SelectMany(t => t.PeopleIds().Where(payers.ContainsKey).Select(p => (UserId: payers[p], Tenure: t)))
            .Distinct()
            .ToLookup(t => t.UserId, t => t.Tenure);
        await TellMembersAsync(
            byUser.Select(g => g.Key).ToList(),
            (userId, text) => text.Format("ChargeIssued", batch.Name, building) + "\n"
                + string.Join('\n', byUser[userId].Select(t => text.Format("ChargeIssuedLine", labels[t.Id], text.Rials(owed[t.Id])))) + "\n"
                + text.Format("ChargeIssuedDue", BotText.Day(batch.DueDate!.Value)),
            cancellationToken);
    }

    /// <summary>Tells the active manager that a payer sent a claim (R-0021 FR-11), unless they sent it themselves. Runs in the
    /// building.</summary>
    internal async Task ClaimSentAsync(PaymentClaim claim, CancellationToken cancellationToken)
    {
        var manager = await db.ManagementTerms.AsNoTracking().Where(t => t.EndedAt == null).Select(t => (long?)t.UserId).SingleOrDefaultAsync(cancellationToken);
        if (claim.IsRecordedByManager || manager is not { } userId || userId == claim.SentByUserId)
        {
            return;
        }

        var building = await db.Buildings.AsNoTracking().Select(b => b.Name).SingleAsync(cancellationToken);
        var tenure = await db.Tenures.AsNoTracking().SingleAsync(t => t.Id == claim.TenureId, cancellationToken);
        var apartment = (await ApartmentsAsync([tenure], cancellationToken))[tenure.Id];
        await TellMembersAsync(
            [userId], (_, text) => text.Format("ClaimReceived", building, apartment, text.Rials(claim.AmountRials), BotText.Day(claim.PaidOn)), cancellationToken);
    }

    /// <summary>Tells the one who sent the claim that the manager approved it, perhaps with another amount, or rejected it. A
    /// claim the manager recorded for a payer, or reviewed as their own, tells nobody. Runs in the building.</summary>
    internal async Task ClaimReviewedAsync(PaymentClaim claim, ClaimReview review, CancellationToken cancellationToken)
    {
        if (claim.IsRecordedByManager || review.Action == ClaimAction.Withdrawn || review.ByUserId == claim.SentByUserId)
        {
            return;
        }

        var building = await db.Buildings.AsNoTracking().Select(b => b.Name).SingleAsync(cancellationToken);
        var tenure = await db.Tenures.AsNoTracking().SingleAsync(t => t.Id == claim.TenureId, cancellationToken);
        var apartment = (await ApartmentsAsync([tenure], cancellationToken))[tenure.Id];
        var (key, approved) = review.Action == ClaimAction.Rejected ? ("ClaimRejected", 0L)
            : review.ApprovedRials == claim.AmountRials ? ("ClaimApproved", claim.AmountRials)
            : ("ClaimCorrected", review.ApprovedRials!.Value);
        await TellMembersAsync(
            [claim.SentByUserId],
            (_, text) => text.Format(key, text.Rials(claim.AmountRials), BotText.Day(claim.PaidOn), building, apartment, text.Rials(approved), review.Reason ?? ""),
            cancellationToken);
    }

    private async Task TellMembersAsync(IReadOnlyCollection<long> userIds, Func<long, BotText, string> write, CancellationToken cancellationToken)
    {
        var chats = await db.ActiveLinks().AsNoTracking()
            .Where(a => a.WantsNotices)
            .Join(db.VerifiedPersons.Where(p => p.UserAccountId != null && userIds.Contains(p.UserAccountId.Value)), a => a.PersonId, p => p.Id, (a, p) => new { Chat = a, UserId = p.UserAccountId!.Value })
            .Where(c => db.Memberships.Any(m => m.UserId == c.UserId && m.Status == MembershipStatus.Active))
            .ToListAsync(cancellationToken);
        var accounts = await users.FindManyAsync([.. chats.Select(c => c.UserId).Distinct()], cancellationToken);
        foreach (var user in chats.GroupBy(c => c.UserId))
        {
            var text = write(user.Key, BotText.For(accounts.GetValueOrDefault(user.Key)?.Language));
            foreach (var chat in user)
            {
                Queue(chat.Chat, text);
            }
        }
    }

    private async Task<Dictionary<long, string>> ApartmentsAsync(IReadOnlyCollection<Tenure> tenures, CancellationToken cancellationToken)
    {
        var ids = tenures.Select(t => t.ApartmentId).Distinct().ToList();
        var apartments = await db.Apartments.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var blocks = await ShownBlocks.ByIdAsync(db, cancellationToken);
        return tenures.ToDictionary(t => t.Id, t => ApartmentLabel.Of(blocks.Find(apartments[t.ApartmentId].BlockId)?.Name, apartments[t.ApartmentId].Number));
    }

    private void Queue(MessengerAccount chat, string text) => db.OutboundMessages.Add(OutboundMessage.Queue(chat.Messenger, chat.ChatId, text, clock.GetUtcNow()));
}
