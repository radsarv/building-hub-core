using BuildingHub.Domain.Common;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.Platform;

namespace BuildingHub.Domain.Messaging;

/// <summary>An update already handled, by messenger and update ID (<c>Messaging.ReceivedUpdate</c>, central; ADR 0018):
/// a retried webhook call or a repeated poll is answered once.</summary>
public sealed class ReceivedUpdate
{
    private ReceivedUpdate()
    {
    }

    public ReceivedUpdate(Messenger messenger, long updateId, DateTimeOffset receivedAt)
    {
        Messenger = messenger;
        UpdateId = updateId;
        ReceivedAt = receivedAt;
    }

    public Messenger Messenger { get; private set; }

    public long UpdateId { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }
}

/// <summary>Where a chat is in a step-by-step exchange with the bot.</summary>
public enum ConversationStep
{
    /// <summary>Nothing asked; commands and buttons are read as they come.</summary>
    Idle,

    /// <summary>The bot asked for the person's first name after the contact share.</summary>
    AwaitingFirstName,

    /// <summary>The bot asked for the last name.</summary>
    AwaitingLastName,

    /// <summary>The proved mobile belongs to an account with TOTP: the bot asked for a current code before it links
    /// the chat (R-0021 FR-5; step T.3c).</summary>
    AwaitingTotp,

    /// <summary>A merge link from the site was opened: the bot asked the person to confirm that the old account and
    /// the chat's verified person are one (ADR 0021 point 9).</summary>
    AwaitingMergeConfirmation,

    /// <summary>The verified person changes their name (R-0021 FR-14): the bot asked for the first name.</summary>
    AwaitingNewFirstName,

    /// <summary>The bot asked for the last name.</summary>
    AwaitingNewLastName,

    /// <summary>The bot showed the new name and asked to confirm it.</summary>
    AwaitingNameConfirmation,

    /// <summary>A financial action waits for a TOTP code (R-0021 FR-5); <see cref="Conversation.PendingData"/> is the
    /// choice to go on with.</summary>
    AwaitingStepUp,

    /// <summary>The person tells of a payment (R-0021 FR-8): the bot asked how much.</summary>
    AwaitingClaimAmount,

    /// <summary>The bot asked on which day.</summary>
    AwaitingClaimDate,

    /// <summary>The bot asked how it was paid.</summary>
    AwaitingClaimMethod,

    /// <summary>The bot asked for the receipt: a photo, a PDF or the bank's message.</summary>
    AwaitingClaimReceipt,

    /// <summary>The bot showed the claim and waits for the button that sends it.</summary>
    AwaitingClaimConfirmation,
}

/// <summary>
/// The state of one private chat with the bot (<c>Messaging.Conversation</c>, central; ADR 0018): the step it is in, the
/// mobile its sender proved by sharing their own contact while the bot asks for the name, and the account a connect
/// link from the site names. Kept per messenger and chat, and only for the messenger user who started it.
/// </summary>
public sealed class Conversation
{
    /// <summary>A step left unanswered for this long starts over.</summary>
    public static readonly TimeSpan StepLifetime = TimeSpan.FromMinutes(30);

    /// <summary>The same for a claim: people look for the receipt, and a slow upload arrives long after the question. Shorter
    /// than the day an uploaded file is kept without a record.</summary>
    public static readonly TimeSpan ClaimLifetime = TimeSpan.FromHours(12);

    /// <summary>The longest button data (64 bytes in every messenger).</summary>
    public const int PendingDataMaxLength = 64;

    /// <summary>The <see cref="PendingData"/> of a chat that sent a right link code and still needs a TOTP code.</summary>
    public const string LinkByCode = "link-code";

    private Conversation()
    {
    }

    public Conversation(Messenger messenger, long chatId, long providerUserId)
    {
        Messenger = messenger;
        ChatId = chatId;
        ProviderUserId = providerUserId;
    }

    public Messenger Messenger { get; private set; }

    public long ChatId { get; private set; }

    public long ProviderUserId { get; private set; }

    public ConversationStep Step { get; private set; }

    /// <summary>The mobile proved by the sender's own contact, normalised, while the bot asks for the name.</summary>
    public string? ProvedMobile { get; private set; }

    public string? FirstName { get; private set; }

    /// <summary>With <see cref="FirstName"/>, the new name that waits for the person's confirmation.</summary>
    public string? LastName { get; private set; }

    /// <summary>What the bot goes on with after a TOTP code: the data of the button that was pressed, or
    /// <see cref="LinkByCode"/>.</summary>
    public string? PendingData { get; private set; }

    /// <summary>The account a connect link from the site named (one-time, consumed when the link was opened).</summary>
    public long? ConnectUserId { get; private set; }

    /// <summary>The update that started the claim being written in the chat, or null when none is. Its buttons carry it, so
    /// that those of an earlier claim do nothing, and the claim's idempotency key comes from it (ADR 0018).</summary>
    public long? ClaimUpdateId { get; private set; }

    /// <summary>The building and the tenure the claim is for. They are checked again whenever they are used.</summary>
    public long? ClaimTenantId { get; private set; }

    public long? ClaimTenureId { get; private set; }

    public long? ClaimRials { get; private set; }

    public DateOnly? ClaimPaidOn { get; private set; }

    public PaymentMethod? ClaimMethod { get; private set; }

    /// <summary>The bank's message, as the person sent it.</summary>
    public string? ClaimReceiptText { get; private set; }

    /// <summary>The uploaded receipt, which belongs to no record yet.</summary>
    public long? ClaimReceiptFileId { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsStale(DateTimeOffset now) => now - UpdatedAt > (ClaimUpdateId is null ? StepLifetime : ClaimLifetime);

    public void Connect(long userId, DateTimeOffset now)
    {
        ConnectUserId = userId;
        UpdatedAt = now;
    }

    public void AskFirstName(string provedMobile, DateTimeOffset now)
    {
        Step = ConversationStep.AwaitingFirstName;
        ProvedMobile = provedMobile;
        FirstName = null;
        UpdatedAt = now;
    }

    public void AskTotp(string provedMobile, DateTimeOffset now, bool byCode = false)
    {
        Step = ConversationStep.AwaitingTotp;
        ProvedMobile = provedMobile;
        FirstName = null;
        PendingData = byCode ? LinkByCode : null;
        UpdatedAt = now;
    }

    /// <summary>A merge link for <paramref name="oldUserId"/> was opened in this chat.</summary>
    public void AskMerge(long oldUserId, DateTimeOffset now)
    {
        Step = ConversationStep.AwaitingMergeConfirmation;
        ProvedMobile = null;
        FirstName = null;
        ConnectUserId = oldUserId;
        UpdatedAt = now;
    }

    public void AskLastName(string firstName, DateTimeOffset now)
    {
        Step = ConversationStep.AwaitingLastName;
        FirstName = firstName;
        UpdatedAt = now;
    }

    public void AskNewFirstName(DateTimeOffset now)
    {
        Reset(now);
        Step = ConversationStep.AwaitingNewFirstName;
    }

    public void AskNewLastName(string firstName, DateTimeOffset now)
    {
        Step = ConversationStep.AwaitingNewLastName;
        FirstName = firstName;
        UpdatedAt = now;
    }

    public void AskNameConfirmation(string lastName, DateTimeOffset now)
    {
        Step = ConversationStep.AwaitingNameConfirmation;
        LastName = lastName;
        UpdatedAt = now;
    }

    public void AskStepUp(string pendingData, DateTimeOffset now)
    {
        Reset(now);
        Step = ConversationStep.AwaitingStepUp;
        PendingData = pendingData;
    }

    /// <summary>The person begins to tell of a payment for a tenure, in place of anything else asked in the chat.</summary>
    public void StartClaim(long updateId, long tenantId, long tenureId, DateTimeOffset now)
    {
        Reset(now);
        Step = ConversationStep.AwaitingClaimAmount;
        (ClaimUpdateId, ClaimTenantId, ClaimTenureId) = (updateId, tenantId, tenureId);
    }

    public void AnswerClaimAmount(long rials, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingClaimAmount, ConversationStep.AwaitingClaimDate, now);
        ClaimRials = rials;
    }

    public void AnswerClaimDate(DateOnly paidOn, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingClaimDate, ConversationStep.AwaitingClaimMethod, now);
        ClaimPaidOn = paidOn;
    }

    public void AnswerClaimMethod(PaymentMethod method, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingClaimMethod, ConversationStep.AwaitingClaimReceipt, now);
        ClaimMethod = method;
    }

    /// <summary>The receipt, both null when the person has none.</summary>
    public void AnswerClaimReceipt(long? fileId, string? text, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingClaimReceipt, ConversationStep.AwaitingClaimConfirmation, now);
        (ClaimReceiptFileId, ClaimReceiptText) = (fileId, text);
    }

    private void Answer(ConversationStep asked, ConversationStep next, DateTimeOffset now)
    {
        if (Step != asked)
        {
            throw new InvalidOperationException($"The chat is at {Step}, not {asked}.");
        }

        Step = next;
        UpdatedAt = now;
    }

    public void Reset(DateTimeOffset now)
    {
        Step = ConversationStep.Idle;
        ProvedMobile = null;
        FirstName = null;
        LastName = null;
        PendingData = null;
        ConnectUserId = null;
        ClaimUpdateId = null;
        ClaimTenantId = null;
        ClaimTenureId = null;
        ClaimRials = null;
        ClaimPaidOn = null;
        ClaimMethod = null;
        ClaimReceiptText = null;
        ClaimReceiptFileId = null;
        UpdatedAt = now;
    }
}

public enum OutboundStatus
{
    Pending,
    Sent,

    /// <summary>Given up: the messenger refused for good (the person never started the bot, or blocked it), or the
    /// attempts ran out.</summary>
    Failed,
}

/// <summary>
/// A notice waiting to be sent to a chat (<c>Messaging.OutboundMessage</c>, central; ADR 0018): written in the same
/// transaction as the change it reports, sent after commit by a worker, retried with growing delays and the messenger's
/// <c>retry_after</c>. It never carries a sign-in or reset link: those are sent at once and never stored. The text is
/// cleared once sent or failed, so the table keeps no personal data longer than needed.
/// </summary>
public sealed class OutboundMessage : TrackedEntity
{
    public const int MaxAttempts = 8;
    public const int TextMaxLength = 4096;

    private OutboundMessage()
    {
    }

    public Messenger Messenger { get; private set; }

    public long ChatId { get; private set; }

    public string? Text { get; private set; }

    public OutboundStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset NextAttemptAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>The messenger's last error code and description, without the text or the chat.</summary>
    public string? LastError { get; private set; }

    public static OutboundMessage Queue(Messenger messenger, long chatId, string text, DateTimeOffset now) => new()
    {
        Messenger = messenger,
        ChatId = chatId,
        Text = text.Length > TextMaxLength ? text[..TextMaxLength] : text,
        NextAttemptAt = now,
    };

    public void MarkSent(DateTimeOffset now)
    {
        Status = OutboundStatus.Sent;
        SentAt = now;
        Attempts++;
        Text = null;
    }

    /// <summary>Counts a failed attempt. A permanent refusal, or the last attempt, gives up; otherwise the next attempt
    /// waits for <paramref name="retryAfter"/> when the messenger gave one, else 30 seconds doubled per attempt.</summary>
    public void MarkFailed(DateTimeOffset now, string error, bool permanent, TimeSpan? retryAfter)
    {
        Attempts++;
        LastError = error.Length > 200 ? error[..200] : error;
        if (permanent || Attempts >= MaxAttempts)
        {
            Status = OutboundStatus.Failed;
            Text = null;
            return;
        }

        NextAttemptAt = now + (retryAfter ?? TimeSpan.FromSeconds(30 * Math.Pow(2, Attempts - 1)));
    }
}

public static class MessagingErrors
{
    /// <summary>The shared contact is not the sender's own (R-0021 AC-2, R-0023 AC-10).</summary>
    public const string ContactNotOwn = "messaging.contact_not_own";

    /// <summary>The webhook's secret is wrong or the messenger is not the platform bot's.</summary>
    public const string UnknownWebhook = "messaging.unknown_webhook";

    /// <summary>The platform bot has no token yet.</summary>
    public const string BotNotConfigured = "messaging.bot_not_configured";

    /// <summary>The messenger refused the token or could not be reached.</summary>
    public const string BotUnreachable = "messaging.bot_unreachable";

    /// <summary>The link code is older than 15 minutes (R-0021 AC-7).</summary>
    public const string LinkCodeExpired = "messaging.link_code_expired";

    /// <summary>The link code is unknown, used or replaced by a newer one.</summary>
    public const string LinkCodeInvalid = "messaging.link_code_invalid";

    /// <summary>The bot's messenger shares contacts, so a chat is linked with the contact button and not with a code
    /// (R-0021 FR-4).</summary>
    public const string LinkCodeNotNeeded = "messaging.link_code_not_needed";

    /// <summary>The step-up period is not 0 to 60 minutes (R-0021 AC-9).</summary>
    public const string StepUpPeriodOutOfRange = "messaging.step_up_period_out_of_range";

    /// <summary>The person has no chat with the bot that could receive the message.</summary>
    public const string NoLinkedChat = "messaging.no_linked_chat";
}
