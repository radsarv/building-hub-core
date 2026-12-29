using BuildingHub.Application.Access;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Domain.Messaging;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Messaging;

/// <summary>
/// TOTP codes typed in the bot (R-0021 FR-5): to link the chat of an account that has TOTP, and again before a financial
/// action when the last code of the chat is older than the administrator's step-up period. An approval in the same chat
/// proves nothing there, so only a code counts (FR-16). A flow calls <see cref="AllowsAsync"/> before a financial action;
/// when it answers false, the chat was put to wait for a code and <see cref="PlatformBot"/> goes on with the action's button
/// data once the code is right.
/// </summary>
public sealed class BotStepUp(IAppDb db, IUserAccounts users, AuditLog audit, TimeProvider clock)
{
    /// <summary>True when the last code still covers the action. Otherwise the chat waits for one, and remembers
    /// <paramref name="data"/>. The caller saves and asks for the code.</summary>
    public async Task<bool> AllowsAsync(MessengerAccount link, Conversation conversation, string data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(conversation);
        var minutes = await db.PlatformSettings.AsNoTracking().Select(s => s.StepUpMinutes).SingleAsync(cancellationToken);
        var now = clock.GetUtcNow();
        if (!link.NeedsTotp(TimeSpan.FromMinutes(minutes), now))
        {
            return true;
        }

        conversation.AskStepUp(data, now);
        return false;
    }

    /// <summary>Asks for the code the chat now waits for (<see cref="AllowsAsync"/>), with a button that goes <paramref name="back"/>.
    /// Without TOTP on the account no code can come: then nothing is waited for. The caller did not save yet.</summary>
    internal async Task AskAsync(BotChat chat, Conversation conversation, long userId, Choice back, CancellationToken cancellationToken)
    {
        var enabled = (await users.FindAsync(userId, cancellationToken))?.TotpEnabled == true;
        if (!enabled)
        {
            conversation.Reset(clock.GetUtcNow());
        }

        await db.SaveAsync(cancellationToken);
        await chat.ShowAsync(chat.Text[enabled ? "AskStepUp" : "EnrolTotpFirst"], new ChoiceKeyboard([[back]]), cancellationToken);
    }

    /// <summary>Checks a code typed in the chat. A wrong one counts as a failed sign-in and is audited, so the account
    /// locks out as on the site; a lockout ends what the chat was doing.</summary>
    public async Task<TotpCheck> CheckAsync(Conversation conversation, long userId, string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        var check = await users.CheckTotpAsync(userId, text, cancellationToken);
        if (check is TotpCheck.Invalid or TotpCheck.LockedOut)
        {
            audit.Record("access.totp_failed", "UserAccount", userId, new { Messenger = conversation.Messenger.ToString(), LockedOut = check == TotpCheck.LockedOut }, userId);
            if (check == TotpCheck.LockedOut)
            {
                conversation.Reset(clock.GetUtcNow());
            }

            await db.SaveAsync(cancellationToken);
        }

        return check;
    }
}
