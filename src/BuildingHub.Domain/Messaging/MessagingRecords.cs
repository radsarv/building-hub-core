using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.Platform;
using BuildingHub.Domain.Treasury;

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

    /// <summary>A form is being written (<see cref="BotForm"/>): the bot asked whose payment it is.</summary>
    AwaitingPayer,

    /// <summary>The bot asked how much.</summary>
    AwaitingAmount,

    /// <summary>The bot asked on which day.</summary>
    AwaitingDate,

    /// <summary>The bot asked how it was paid.</summary>
    AwaitingMethod,

    /// <summary>The bot asked for the fund.</summary>
    AwaitingFund,

    /// <summary>The bot asked who was paid.</summary>
    AwaitingPayee,

    /// <summary>The bot asked what it was for.</summary>
    AwaitingDescription,

    /// <summary>The bot asked for the reason, which the payer reads.</summary>
    AwaitingReason,

    /// <summary>The bot asked what the money came from or went into.</summary>
    AwaitingMoneyAccount,

    /// <summary>The bot asked for the receipt: a photo, a PDF or, for a claim, the bank's message.</summary>
    AwaitingReceipt,

    /// <summary>The bot showed the answers and waits for the button that sends them.</summary>
    AwaitingConfirmation,
}

/// <summary>What a person writes in a chat step by step, and what <see cref="Conversation.FormSubjectId"/> then names.</summary>
public enum BotForm
{
    /// <summary>A payment told to the manager (R-0021 FR-8), for a tenure.</summary>
    Claim,

    /// <summary>The manager approves a claim with another amount (FR-9).</summary>
    Correction,

    /// <summary>The manager rejects a claim.</summary>
    Rejection,

    /// <summary>An expense of a cost category.</summary>
    Expense,

    /// <summary>Cash the manager received from a tenure, which is the first question.</summary>
    CashPayment,

    /// <summary>Other income on an income account.</summary>
    OtherIncome,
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

    /// <summary>The same for a form: people look for the receipt, and a slow upload arrives long after the question. Shorter
    /// than the day an uploaded file is kept without a record.</summary>
    public static readonly TimeSpan FormLifetime = TimeSpan.FromHours(12);

    /// <summary>The questions of each form, in order; the confirmation follows the last.</summary>
    private static readonly Dictionary<BotForm, ConversationStep[]> Questions = new()
    {
        [BotForm.Claim] = [ConversationStep.AwaitingAmount, ConversationStep.AwaitingDate, ConversationStep.AwaitingMethod, ConversationStep.AwaitingReceipt],
        [BotForm.Correction] = [ConversationStep.AwaitingAmount, ConversationStep.AwaitingReason],
        [BotForm.Rejection] = [ConversationStep.AwaitingReason],
        [BotForm.Expense] =
        [
            ConversationStep.AwaitingAmount, ConversationStep.AwaitingDate, ConversationStep.AwaitingPayee, ConversationStep.AwaitingDescription,
            ConversationStep.AwaitingMoneyAccount, ConversationStep.AwaitingReceipt,
        ],
        [BotForm.CashPayment] = [ConversationStep.AwaitingPayer, ConversationStep.AwaitingAmount, ConversationStep.AwaitingDate],
        [BotForm.OtherIncome] =
        [
            ConversationStep.AwaitingFund, ConversationStep.AwaitingAmount, ConversationStep.AwaitingDate, ConversationStep.AwaitingDescription,
            ConversationStep.AwaitingMoneyAccount, ConversationStep.AwaitingReceipt,
        ],
    };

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

    /// <summary>The form being written in the chat, or null when none is.</summary>
    public BotForm? Form { get; private set; }

    /// <summary>The update that started the form. Its buttons carry it, so that those of an earlier form do nothing, and the
    /// idempotency key of what it sends comes from it (ADR 0018).</summary>
    public long? FormUpdateId { get; private set; }

    /// <summary>The building and the record the form is for (<see cref="BotForm"/>). They are checked again whenever they are
    /// used.</summary>
    public long? FormTenantId { get; private set; }

    public long? FormSubjectId { get; private set; }

    public long? FormRials { get; private set; }

    public DateOnly? FormDate { get; private set; }

    public PaymentMethod? FormMethod { get; private set; }

    public FundCode? FormFund { get; private set; }

    public string? FormPayee { get; private set; }

    /// <summary>The description or the reason.</summary>
    public string? FormText { get; private set; }

    /// <summary>What an expense was paid from, or where an income came in, which is never the manager.</summary>
    public PaidFrom? FormMoneyAccount { get; private set; }

    /// <summary>The bank's message, as the person sent it.</summary>
    public string? FormReceiptText { get; private set; }

    /// <summary>The uploaded receipt, which belongs to no record yet.</summary>
    public long? FormReceiptFileId { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsStale(DateTimeOffset now) => now - UpdatedAt > (Form is null || Step == ConversationStep.AwaitingStepUp ? StepLifetime : FormLifetime);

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

    /// <summary>Waits for a TOTP code before going on with <paramref name="pendingData"/>. A form that was to be sent keeps its
    /// answers meanwhile.</summary>
    public void AskStepUp(string pendingData, DateTimeOffset now)
    {
        if (Form is null)
        {
            Reset(now);
        }

        Step = ConversationStep.AwaitingStepUp;
        PendingData = pendingData;
        UpdatedAt = now;
    }

    /// <summary>Goes back to where the chat was before the code was asked: at the confirmation of its form, if it has one.</summary>
    public void LeaveStepUp(DateTimeOffset now)
    {
        if (Step != ConversationStep.AwaitingStepUp)
        {
            throw new InvalidOperationException($"The chat is at {Step}.");
        }

        Step = Form is null ? ConversationStep.Idle : ConversationStep.AwaitingConfirmation;
        PendingData = null;
        UpdatedAt = now;
    }

    /// <summary>The person begins a form, in place of anything else asked in the chat.</summary>
    public void StartForm(BotForm form, long updateId, long tenantId, long? subjectId, DateTimeOffset now)
    {
        Reset(now);
        Step = Questions[form][0];
        (Form, FormUpdateId, FormTenantId, FormSubjectId) = (form, updateId, tenantId, subjectId);
    }

    public void AnswerPayer(long tenureId, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingPayer, now);
        FormSubjectId = tenureId;
    }

    public void AnswerAmount(long rials, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingAmount, now);
        FormRials = rials;
    }

    public void AnswerDate(DateOnly date, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingDate, now);
        FormDate = date;
    }

    public void AnswerMethod(PaymentMethod method, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingMethod, now);
        FormMethod = method;
    }

    public void AnswerFund(FundCode fund, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingFund, now);
        FormFund = fund;
    }

    public void AnswerPayee(string name, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingPayee, now);
        FormPayee = name;
    }

    /// <summary>The description or the reason, whichever was asked.</summary>
    public void AnswerText(string text, DateTimeOffset now)
    {
        Answer(Step == ConversationStep.AwaitingReason ? Step : ConversationStep.AwaitingDescription, now);
        FormText = text;
    }

    public void AnswerMoneyAccount(PaidFrom account, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingMoneyAccount, now);
        FormMoneyAccount = account;
    }

    /// <summary>The receipt, both null when the person has none.</summary>
    public void AnswerReceipt(long? fileId, string? text, DateTimeOffset now)
    {
        Answer(ConversationStep.AwaitingReceipt, now);
        (FormReceiptFileId, FormReceiptText) = (fileId, text);
    }

    private void Answer(ConversationStep asked, DateTimeOffset now)
    {
        if (Step != asked || Form is not { } form)
        {
            throw new InvalidOperationException($"The chat is at {Step}, not {asked}.");
        }

        var next = Array.IndexOf(Questions[form], asked) + 1;
        Step = next < Questions[form].Length ? Questions[form][next] : ConversationStep.AwaitingConfirmation;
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
        Form = null;
        FormUpdateId = null;
        FormTenantId = null;
        FormSubjectId = null;
        FormRials = null;
        FormDate = null;
        FormMethod = null;
        FormFund = null;
        FormPayee = null;
        FormText = null;
        FormMoneyAccount = null;
        FormReceiptText = null;
        FormReceiptFileId = null;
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
