using BuildingHub.Domain.Common;
using BuildingHub.Domain.Platform;

namespace BuildingHub.Domain.Messaging;

/// <summary>
/// A messenger account that verified a mobile in the platform bot (<c>Messaging.MessengerAccount</c>, central; ADR 0018,
/// ADR 0021 point 2). The messenger's own user ID identifies the sender of every update; handles never do. A link is
/// open while <see cref="EndedAt"/> is null: then the account acts as <see cref="PersonId"/> in the bot. One open link
/// per messenger user, and per verified person and messenger. A link ends when the number moves to another messenger
/// account (fault 6), when the person's number changes on it, or when the person disconnects it on the site (R-0021 FR-7);
/// the row stays as history. An open link whose <see cref="VerifiedMobile"/> is not the person's mobile any more is
/// suspended: it shows and receives nothing until its holder shares the new number (R-0021 FR-6, AC-4).
/// </summary>
public sealed class MessengerAccount : TrackedEntity
{
    public const int HandleMaxLength = 64;

    private MessengerAccount()
    {
        VerifiedMobile = "";
    }

    public Messenger Messenger { get; private set; }

    /// <summary>The messenger's user ID (64-bit; Bale documents it may exceed 2^31).</summary>
    public long ProviderUserId { get; private set; }

    /// <summary>The private chat with the bot, where answers and notices go.</summary>
    public long ChatId { get; private set; }

    public long PersonId { get; private set; }

    /// <summary>The mobile the contact share proved, in the normalised form; kept when the link ends.</summary>
    public string VerifiedMobile { get; private set; }

    public DateTimeOffset LinkedAt { get; private set; }

    /// <summary>The user name the messenger last gave for the sender, without <c>@</c>: a hint, so that people recognise
    /// their own links on the site. It is optional, its holder changes it, and it never identifies anyone (ADR 0018).</summary>
    public string? Handle { get; private set; }

    /// <summary>When a right TOTP code was last typed in this chat: to link it, or to confirm a financial action
    /// (R-0021 FR-5).</summary>
    public DateTimeOffset? TotpAt { get; private set; }

    /// <summary>Whether the chat gets the notices one can turn off: charges, and what became of one's claims (R-0021 FR-11).
    /// What concerns the account itself is always sent.</summary>
    public bool WantsNotices { get; private set; } = true;

    public DateTimeOffset? EndedAt { get; private set; }

    public bool IsOpen => EndedAt is null;

    public static MessengerAccount Link(Messenger messenger, long providerUserId, long chatId, long personId, string verifiedMobile, DateTimeOffset now) =>
        new()
        {
            Messenger = messenger,
            ProviderUserId = providerUserId,
            ChatId = chatId,
            PersonId = personId,
            VerifiedMobile = verifiedMobile,
            LinkedAt = now,
        };

    /// <summary>Ends the link; its history needs no user name.</summary>
    public void End(DateTimeOffset now)
    {
        EndedAt ??= now;
        Handle = null;
    }

    /// <summary>Keeps the sender's current user name; returns whether it changed.</summary>
    public bool NoteHandle(string? handle)
    {
        var text = handle?.Trim().TrimStart('@');
        var next = string.IsNullOrEmpty(text) || text.Length > HandleMaxLength ? null : text;
        var changed = next != Handle;
        Handle = next;
        return changed;
    }

    public void ChooseNotices(bool wanted) => WantsNotices = wanted;

    public void NoteTotp(DateTimeOffset now) => TotpAt = now;

    /// <summary>Whether a financial action needs a TOTP code first: the last one is older than
    /// <paramref name="period"/>, and always when the period is zero (R-0021 FR-5, AC-3, AC-8).</summary>
    public bool NeedsTotp(TimeSpan period, DateTimeOffset now) =>
        period <= TimeSpan.Zero || TotpAt is not { } at || now - at > period;
}
