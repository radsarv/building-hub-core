using BuildingHub.Domain.Access;
using BuildingHub.Domain.Identity;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.Platform;
using BuildingHub.Domain.Treasury;

namespace BuildingHub.Domain.Tests.Messaging;

public sealed class MessagingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_one_time_link_is_random_hashed_and_lasts_15_minutes()
    {
        var (link, token) = OneTimeLink.Issue(7, OneTimeLinkPurpose.SignIn, Now);
        var (_, other) = OneTimeLink.Issue(7, OneTimeLinkPurpose.SignIn, Now);

        Assert.Equal(OneTimeLink.TokenLength, token.Length);
        Assert.NotEqual(token, other);
        Assert.Equal(link.TokenHash, OneTimeLink.HashOf(token));
        Assert.DoesNotContain(token, link.TokenHash, StringComparison.Ordinal);
        Assert.True(link.CanBeUsed(Now + OneTimeLink.Lifetime - TimeSpan.FromSeconds(1)));
        Assert.False(link.CanBeUsed(Now + OneTimeLink.Lifetime));
        link.Use(Now);
        Assert.False(link.CanBeUsed(Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("0123456789012345678901234567890123456789+/=")]
    public void Text_that_cannot_be_a_token_has_no_hash(string? token) =>
        Assert.Null(OneTimeLink.HashOf(token));

    [Fact]
    public void A_refused_chat_gives_up_at_once_and_other_failures_back_off()
    {
        var refused = OutboundMessage.Queue(Messenger.Bale, 1, "notice", Now);
        refused.MarkFailed(Now, "403", permanent: true, retryAfter: null);
        Assert.Equal((OutboundStatus.Failed, null), (refused.Status, refused.Text));

        var later = OutboundMessage.Queue(Messenger.Bale, 1, "notice", Now);
        later.MarkFailed(Now, "502", permanent: false, retryAfter: null);
        Assert.Equal(Now + TimeSpan.FromSeconds(30), later.NextAttemptAt);
        later.MarkFailed(Now, "502", permanent: false, retryAfter: null);
        Assert.Equal(Now + TimeSpan.FromSeconds(60), later.NextAttemptAt);
        later.MarkFailed(Now, "429", permanent: false, retryAfter: TimeSpan.FromSeconds(7));
        Assert.Equal(Now + TimeSpan.FromSeconds(7), later.NextAttemptAt);
        for (var i = later.Attempts; i < OutboundMessage.MaxAttempts; i++)
        {
            later.MarkFailed(Now, "502", permanent: false, retryAfter: null);
        }

        Assert.Equal(OutboundStatus.Failed, later.Status);

        var sent = OutboundMessage.Queue(Messenger.Bale, 1, "notice", Now);
        sent.MarkSent(Now);
        Assert.Equal((OutboundStatus.Sent, null, (DateTimeOffset?)Now), (sent.Status, sent.Text, sent.SentAt));
    }

    [Fact]
    public void A_moved_number_leaves_the_person_without_a_mobile_until_a_new_one_is_verified()
    {
        var person = VerifiedPerson.Create("+989120000601", "Sample", "Person", Now).Value;

        person.ReleaseMobile(Now);
        Assert.Equal((null, (DateTimeOffset?)Now), (person.Mobile, person.MobileReleasedAt));

        person.VerifyMobile("+989120000602", Now.AddDays(1), VerificationMethod.Messenger);
        Assert.Equal(("+989120000602", (DateTimeOffset?)null, Now.AddDays(1)), (person.Mobile, person.MobileReleasedAt, person.VerifiedAt));
    }

    [Fact]
    public void A_stale_step_starts_over_and_a_link_ends_once()
    {
        var conversation = new Conversation(Messenger.Bale, 1, 1);
        conversation.AskFirstName("+989120000601", Now);
        Assert.False(conversation.IsStale(Now + Conversation.StepLifetime));
        Assert.True(conversation.IsStale(Now + Conversation.StepLifetime + TimeSpan.FromSeconds(1)));

        var link = MessengerAccount.Link(Messenger.Bale, 1, 1, 9, "+989120000601", Now);
        link.End(Now.AddDays(1));
        link.End(Now.AddDays(2));
        Assert.Equal(Now.AddDays(1), link.EndedAt);
    }

    [Fact]
    public void A_merge_is_decided_once_and_the_merged_person_gives_up_the_mobile()
    {
        var merge = PersonMerge.Request(1, 2, 7, Now);
        Assert.True(merge.IsPending);
        merge.Decide(true, 9, Now.AddHours(1));
        Assert.Equal((PersonMergeStatus.Approved, (long?)9, (DateTimeOffset?)Now.AddHours(1)), (merge.Status, merge.DecidedByUserId, merge.DecidedAt));
        Assert.Throws<InvalidOperationException>(() => merge.Decide(false, 9, Now));

        var person = VerifiedPerson.Create("+989120000701", "Sample", "Merged", Now).Value;
        person.MergeInto(5, Now);
        Assert.Equal((null, (long?)5, (DateTimeOffset?)Now), (person.Mobile, person.MergedIntoId, person.MobileReleasedAt));
    }

    [Fact]
    public void The_totp_and_merge_steps_keep_what_the_bot_needs_next()
    {
        var conversation = new Conversation(Messenger.Bale, 1, 1);
        conversation.Connect(42, Now);
        conversation.AskTotp("+989120000702", Now);
        Assert.Equal((ConversationStep.AwaitingTotp, "+989120000702", (long?)42), (conversation.Step, conversation.ProvedMobile, conversation.ConnectUserId));

        conversation.AskMerge(43, Now);
        Assert.Equal((ConversationStep.AwaitingMergeConfirmation, null, (long?)43), (conversation.Step, conversation.ProvedMobile, conversation.ConnectUserId));
    }

    [Theory]
    [InlineData("123 456", "123456")]
    [InlineData("۱۲۳-۴۵۶", "123456")]
    [InlineData("١٢٣٤٥٦", "123456")]
    [InlineData(null, "")]
    public void Typed_codes_are_read_with_any_digits(string? typed, string read) =>
        Assert.Equal(read, AccountRules.NormalizeCode(typed));

    [Theory]
    [InlineData(null, 3)]
    [InlineData(0, 0)]
    [InlineData(1000, 1000)]
    public void The_platform_limits_the_buildings_one_user_creates(int? given, int kept)
    {
        // The one row is created by the migration; the domain has no public constructor for it.
        var settings = (PlatformSettings)Activator.CreateInstance(typeof(PlatformSettings), nonPublic: true)!;
        Assert.True(settings.Update(60, Messenger.Bale, null, given).IsSuccess);
        Assert.Equal(kept, settings.MaxBuildingsPerUser);
        Assert.False(settings.Update(60, Messenger.Bale, null, 1001).IsSuccess);
        Assert.False(settings.Update(60, Messenger.Bale, null, -1).IsSuccess);
    }

    [Theory]
    [Trait("AC", "R-0021.AC-8")]
    [InlineData(15, 15, false)]
    [InlineData(15, 16, true)]
    [InlineData(0, 0, true)]
    public void A_totp_code_covers_financial_actions_for_the_step_up_period(int period, int minutesLater, bool needsCode)
    {
        var link = MessengerAccount.Link(Messenger.Bale, 1, 1, 1, "+989120000501", Now);
        Assert.True(link.NeedsTotp(TimeSpan.FromMinutes(period), Now));

        link.NoteTotp(Now);

        Assert.Equal(needsCode, link.NeedsTotp(TimeSpan.FromMinutes(period), Now.AddMinutes(minutesLater)));
    }

    [Fact]
    public void A_handle_is_kept_without_its_at_sign_and_only_when_it_is_usable()
    {
        var link = MessengerAccount.Link(Messenger.Bale, 1, 1, 1, "+989120000501", Now);

        Assert.False(link.NoteHandle(null));
        Assert.True(link.NoteHandle("@sample_person"));
        Assert.Equal("sample_person", link.Handle);
        Assert.False(link.NoteHandle("sample_person"));
        Assert.True(link.NoteHandle(new string('a', MessengerAccount.HandleMaxLength + 1)));
        Assert.Null(link.Handle);
    }

    [Fact]
    [Trait("AC", "R-0021.AC-7")]
    public void A_link_code_lasts_15_minutes_and_is_found_by_its_hash()
    {
        var (code, text) = AccessCode.Issue(7, AccessCodePurpose.MessengerLink, Now);

        Assert.Equal(Now.AddMinutes(15), code.ExpiresAt);
        Assert.Equal(code.CodeHash, AccessCode.HashOf(" " + text.ToLowerInvariant() + " "));
        Assert.Null(AccessCode.HashOf("/start"));
        Assert.Null(AccessCode.HashOf(null));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-9")]
    public void A_form_asks_its_questions_in_order_and_takes_no_answer_twice()
    {
        var conversation = new Conversation(Messenger.Bale, 1, 1);
        conversation.StartForm(BotForm.Expense, 11, 2, 3, Now);
        Assert.Equal((ConversationStep.AwaitingAmount, (long?)11, (long?)2, (long?)3), (conversation.Step, conversation.FormUpdateId, conversation.FormTenantId, conversation.FormSubjectId));

        conversation.AnswerAmount(1_000, Now);
        Assert.Throws<InvalidOperationException>(() => conversation.AnswerAmount(2_000, Now));
        conversation.AnswerDate(new DateOnly(2026, 12, 21), Now);
        conversation.AnswerPayee("Sample Shop", Now);
        conversation.AnswerText("Lamp", Now);
        conversation.AnswerMoneyAccount(PaidFrom.CashBox, Now);
        Assert.Equal(ConversationStep.AwaitingReceipt, conversation.Step);
        conversation.AnswerReceipt(null, null, Now);
        Assert.Equal((ConversationStep.AwaitingConfirmation, (long?)1_000), (conversation.Step, conversation.FormRials));

        conversation.Reset(Now);
        Assert.Equal((ConversationStep.Idle, null, null, null, null), (conversation.Step, conversation.Form, conversation.FormRials, conversation.FormPayee, conversation.FormMoneyAccount));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-5")]
    public void A_form_keeps_its_answers_while_a_code_is_asked()
    {
        var conversation = new Conversation(Messenger.Bale, 1, 1);
        conversation.StartForm(BotForm.Rejection, 11, 2, 3, Now);
        conversation.AnswerText("No such transfer", Now);

        conversation.AskStepUp("send", Now);
        Assert.Equal((ConversationStep.AwaitingStepUp, "send", "No such transfer"), (conversation.Step, conversation.PendingData, conversation.FormText));
        Assert.True(conversation.IsStale(Now + Conversation.StepLifetime + TimeSpan.FromSeconds(1)));
        conversation.LeaveStepUp(Now);
        Assert.Equal((ConversationStep.AwaitingConfirmation, null), (conversation.Step, conversation.PendingData));
        Assert.False(conversation.IsStale(Now + Conversation.StepLifetime + TimeSpan.FromSeconds(1)));

        // Without a form the chat waits for nothing afterwards.
        conversation.Reset(Now);
        conversation.AskStepUp("approve", Now);
        conversation.LeaveStepUp(Now);
        Assert.Equal(ConversationStep.Idle, conversation.Step);
    }
}
