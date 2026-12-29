using System.Globalization;
using BuildingHub.Application.Access;
using BuildingHub.Application.Common;
using BuildingHub.Application.Files;
using BuildingHub.Application.Payments;
using BuildingHub.Domain.Calendar;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Files;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Messaging;

/// <summary>What a pressed button was to a form.</summary>
internal enum FormAnswer
{
    /// <summary>Not a button of a form.</summary>
    None,

    /// <summary>An answer; the chat was told what comes next.</summary>
    Handled,

    /// <summary>The person confirmed the form: its owner sends it now.</summary>
    Send,
}

/// <summary>
/// The questions of every form of the bot (<see cref="BotForm"/>): a payer's claim (<see cref="BotClaims"/>) and the manager's
/// records and reviews (<see cref="BotManagerForms"/>). The answers wait in the <see cref="Conversation"/>. Every button names
/// the form it belongs to, so one of an older form does nothing. What a form sends has its idempotency key from the update that
/// began it (ADR 0018), so confirming twice sends once.
/// </summary>
public sealed class BotForms(IAppDb db, BotVisits visits, TenureDebts debts, StoredFiles files, TimeProvider clock)
{
    private const string AnswerPrefix = "v:";

    private const string Today = "t";
    private const string Yesterday = "y";
    private const string NoReceipt = "n";
    private const string Send = "s";
    private const string Cancel = "x";
    private const string MethodPrefix = "m";
    private const string FundPrefix = "f";
    private const string MoneyAccountPrefix = "a";
    private const string PayerPrefix = "p";

    private const int PayersShown = 8;

    /// <summary>Whether <paramref name="choice"/> is a button of a form, which keeps what the chat remembers.</summary>
    internal static bool IsAnswer(string? choice) => choice?.StartsWith(AnswerPrefix, StringComparison.Ordinal) == true;

    /// <summary>The button data that confirms the form.</summary>
    internal static string SendOf(Conversation conversation) => AnswerOf(conversation, Send);

    internal static Choice CancelChoice(BotText text, Conversation conversation) => new(text["Cancel"], AnswerOf(conversation, Cancel));

    /// <summary>The idempotency key of what the form sends: the same whenever it is sent.</summary>
    internal static Guid KeyOf(Conversation conversation) =>
        BotData.Key(string.Create(CultureInfo.InvariantCulture, $"form:{conversation.Messenger}:{conversation.FormUpdateId}"));

    /// <summary>Handles a button of a form.</summary>
    internal async Task<FormAnswer> HandleAsync(BotChat chat, Conversation conversation, long userId, string choice, CancellationToken cancellationToken)
    {
        if (!IsAnswer(choice))
        {
            return FormAnswer.None;
        }

        var parts = choice[AnswerPrefix.Length..].Split(':');
        if (parts.Length != 2 || conversation.FormUpdateId is not { } form || parts[0] != form.ToString(CultureInfo.InvariantCulture))
        {
            await chat.ShowAsync(chat.Text["ClaimClosed"], null, cancellationToken);
            return FormAnswer.Handled;
        }

        var now = clock.GetUtcNow();
        var answer = parts[1];
        if (answer == Cancel)
        {
            var isClaim = conversation.Form == BotForm.Claim;
            conversation.Reset(now);
            await db.SaveAsync(cancellationToken);
            await chat.ShowAsync(chat.Text[isClaim ? "ClaimCancelled" : "FormCancelled"], null, cancellationToken);
            return FormAnswer.Handled;
        }

        if (conversation.Step == ConversationStep.AwaitingStepUp)
        {
            // A button instead of the code: confirming asks for it again.
            conversation.LeaveStepUp(now);
        }

        switch (conversation.Step)
        {
            case ConversationStep.AwaitingConfirmation when answer == Send:
                return FormAnswer.Send;
            case ConversationStep.AwaitingPayer when answer.StartsWith(PayerPrefix, StringComparison.Ordinal)
                && long.TryParse(answer.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var tenure):
                await OnPayerAsync(chat, conversation, userId, tenure, cancellationToken);
                return FormAnswer.Handled;
            case ConversationStep.AwaitingAmount:
                await OnAmountAsync(chat, conversation, userId, answer, cancellationToken);
                return FormAnswer.Handled;
            case ConversationStep.AwaitingDate when answer is Today or Yesterday:
                await OnDateAsync(chat, conversation, userId, today => answer == Today ? today : today.AddDays(-1), cancellationToken);
                return FormAnswer.Handled;
            case ConversationStep.AwaitingMethod when EnumOf<PaymentMethod>(answer, MethodPrefix) is { } method:
                conversation.AnswerMethod(method, now);
                break;
            case ConversationStep.AwaitingFund when EnumOf<FundCode>(answer, FundPrefix) is { } fund:
                conversation.AnswerFund(fund, now);
                break;
            case ConversationStep.AwaitingMoneyAccount when EnumOf<PaidFrom>(answer, MoneyAccountPrefix) is { } account && AccountsOf(conversation).Contains(account):
                conversation.AnswerMoneyAccount(account, now);
                break;
            case ConversationStep.AwaitingReceipt when answer == NoReceipt:
                conversation.AnswerReceipt(null, null, now);
                break;
        }

        // Also for a button of a question that was answered already: the chat shows the one that is open.
        await db.SaveAsync(cancellationToken);
        await AskAsync(chat, conversation, userId, cancellationToken);
        return FormAnswer.Handled;
    }

    /// <summary>A message while a form is being written: the answer to the open question, or the receipt.</summary>
    internal async Task OnMessageAsync(BotChat chat, Conversation conversation, long userId, string text, CancellationToken cancellationToken)
    {
        if (chat.Update.File is { } file)
        {
            if (conversation.Step == ConversationStep.AwaitingReceipt)
            {
                await OnFileAsync(chat, conversation, userId, file, cancellationToken);
            }
            else if (conversation.Form is BotForm.Claim or BotForm.Expense or BotForm.OtherIncome)
            {
                // Photos sent together arrive one by one, and a form has one receipt.
                await chat.SendAsync(chat.Text[conversation.Step == ConversationStep.AwaitingConfirmation ? "ReceiptAlreadyKept" : "ReceiptTooEarly"], null, cancellationToken);
            }
            else
            {
                await AskAsync(chat, conversation, userId, cancellationToken);
            }

            return;
        }

        switch (conversation.Step)
        {
            case ConversationStep.AwaitingPayer:
                await FindPayerAsync(chat, conversation, userId, text, cancellationToken);
                break;
            case ConversationStep.AwaitingAmount:
                await OnAmountAsync(chat, conversation, userId, text, cancellationToken);
                break;
            case ConversationStep.AwaitingDate:
                if (SolarHijriDate.TryParse(text, out var typed))
                {
                    await OnDateAsync(chat, conversation, userId, _ => SolarHijriCalendar.ToGregorian(typed), cancellationToken);
                }
                else
                {
                    await AskAsync(chat, conversation, userId, cancellationToken, chat.Text["ClaimDateInvalid"]);
                }

                break;
            case ConversationStep.AwaitingPayee:
                await OnTextAsync(chat, conversation, userId, text, Expense.PayeeNameMaxLength, conversation.AnswerPayee, cancellationToken);
                break;
            case ConversationStep.AwaitingDescription:
                await OnTextAsync(chat, conversation, userId, text, JournalEntry.DescriptionMaxLength, conversation.AnswerText, cancellationToken);
                break;
            case ConversationStep.AwaitingReason:
                await OnTextAsync(chat, conversation, userId, text, ClaimReview.ReasonMaxLength, conversation.AnswerText, cancellationToken);
                break;
            case ConversationStep.AwaitingReceipt when conversation.Form == BotForm.Claim:
                var errors = new List<DomainError>();
                var message = TextRules.RequiredText(text, PaymentClaim.ReceiptTextMaxLength, "receiptText", errors);
                if (errors.Count > 0)
                {
                    await AskAsync(chat, conversation, userId, cancellationToken, chat.Text["ReceiptTextInvalid"]);
                    break;
                }

                conversation.AnswerReceipt(null, message, clock.GetUtcNow());
                await db.SaveAsync(cancellationToken);
                await AskAsync(chat, conversation, userId, cancellationToken);
                break;
            default:
                await AskAsync(chat, conversation, userId, cancellationToken);
                break;
        }
    }

    /// <summary>The building when the form can go on in it now, for the role it needs; otherwise says why not and forgets the
    /// form. Dispose it to leave the building.</summary>
    internal async Task<BotVisit?> OpenAsync(BotChat chat, Conversation conversation, long userId, CancellationToken cancellationToken)
    {
        var visit = await visits.EnterAsync(userId, conversation.FormTenantId!.Value, RolesOf(conversation.Form!.Value), cancellationToken);
        if (visit is { Building.Use: BuildingUse.Full })
        {
            return visit;
        }

        visit?.Dispose();
        conversation.Reset(clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await chat.ShowAsync(chat.Text[visit is null ? "NotAvailable" : "BuildingReadOnly"], null, cancellationToken);
        return null;
    }

    internal static IReadOnlyList<Domain.Access.Role> RolesOf(BotForm form) => form == BotForm.Claim ? BuildingRoles.OwnTenures : BuildingRoles.Management;

    /// <summary>Forgets the form that began with <paramref name="form"/> after it was sent. A use case's transaction drops what
    /// was tracked, so the conversation is read again; when this is not reached, confirming again finds what was sent.</summary>
    internal async Task FinishAsync(BotChat chat, long form, CancellationToken cancellationToken)
    {
        var conversation = await ReadAsync(chat, cancellationToken);
        if (conversation.FormUpdateId == form)
        {
            conversation.Reset(clock.GetUtcNow());
            await db.SaveAsync(cancellationToken);
        }
    }

    private Task<Conversation> ReadAsync(BotChat chat, CancellationToken cancellationToken) =>
        db.Conversations.SingleAsync(c => c.Messenger == chat.Messenger && c.ChatId == chat.Update.ChatId, cancellationToken);

    private async Task FindPayerAsync(BotChat chat, Conversation conversation, long userId, string text, CancellationToken cancellationToken)
    {
        IReadOnlyList<Contracts.Payments.PayerBalance> found;
        using (var visit = await OpenAsync(chat, conversation, userId, cancellationToken))
        {
            if (visit is null)
            {
                return;
            }

            found = await debts.FindPayersAsync(text, PayersShown + 1, cancellationToken);
        }

        await ShowPayersAsync(chat, conversation, found, chat.Text[found.Count == 0 ? "PayerNotFound" : found.Count > PayersShown ? "PayerMany" : "ChoosePayer"], cancellationToken);
    }

    private static Task<ChannelResult<bool>> ShowPayersAsync(
        BotChat chat, Conversation conversation, IReadOnlyList<Contracts.Payments.PayerBalance> payers, string question, CancellationToken cancellationToken)
    {
        var rows = payers.Take(PayersShown)
            .Select(p => (IReadOnlyList<Choice>)[Answer(conversation, BotRows.Label(NameOf(chat.Text, p.Payer)), PayerPrefix + p.Payer.TenureId.ToString(CultureInfo.InvariantCulture))])
            .ToList();
        rows.Add([CancelChoice(chat.Text, conversation)]);
        return chat.ShowAsync(question, new ChoiceKeyboard(rows), cancellationToken);
    }

    /// <summary>An apartment with its owner or resident.</summary>
    internal static string NameOf(BotText text, Contracts.Payments.PayerReference payer) => text.Format(
        payer.Payers.Count == 0 ? "PayerUnnamed" : "Payer",
        payer.Apartment,
        text["Role." + (payer.TenureKind == Contracts.People.TenureKind.Ownership ? "Owner" : "Resident")],
        string.Join(text.IsPersian ? "، " : ", ", payer.Payers));

    private async Task OnPayerAsync(BotChat chat, Conversation conversation, long userId, long tenureId, CancellationToken cancellationToken)
    {
        Contracts.Payments.PayerBalance? balance;
        using (var visit = await OpenAsync(chat, conversation, userId, cancellationToken))
        {
            if (visit is null)
            {
                return;
            }

            balance = (await debts.AccountsAsync([tenureId], cancellationToken)).SingleOrDefault()?.Balance;
        }

        if (balance is null)
        {
            await AskAsync(chat, conversation, userId, cancellationToken);
            return;
        }

        conversation.AnswerPayer(tenureId, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await AskAmountAsync(
            chat, conversation, NameOf(chat.Text, balance.Payer) + "\n" + chat.Text.Format("PayerOwes", chat.Text.Rials(balance.Owed)), balance.Owed, cancellationToken);
    }

    /// <summary>Asks how much, below <paramref name="heading"/> and with a button for all that is owed.</summary>
    internal static Task<ChannelResult<bool>> AskAmountAsync(BotChat chat, Conversation conversation, string heading, long owed, CancellationToken cancellationToken)
    {
        var rows = new List<IReadOnlyList<Choice>>();
        if (owed > 0)
        {
            rows.Add([Answer(conversation, chat.Text.Rials(owed), owed.ToString(CultureInfo.InvariantCulture))]);
        }

        rows.Add([CancelChoice(chat.Text, conversation)]);
        return chat.ShowAsync(heading + "\n\n" + chat.Text["AskAmount." + conversation.Form], new ChoiceKeyboard(rows), cancellationToken);
    }

    private async Task OnAmountAsync(BotChat chat, Conversation conversation, long userId, string text, CancellationToken cancellationToken)
    {
        var day = SolarHijriCalendar.MinDate;
        if (!RialText.TryParse(text, out var rials) || Payment.CheckReceived(day, day, rials, PaymentMethod.Cash).Count > 0)
        {
            await AskAsync(chat, conversation, userId, cancellationToken, chat.Text["ClaimAmountInvalid"]);
            return;
        }

        if (conversation.Form == BotForm.Correction)
        {
            using var visit = await OpenAsync(chat, conversation, userId, cancellationToken);
            if (visit is null)
            {
                return;
            }

            if (await db.PaymentClaims.AnyAsync(c => c.Id == conversation.FormSubjectId && c.AmountRials == rials, cancellationToken))
            {
                await AskAsync(chat, conversation, userId, cancellationToken, chat.Text["SameAmount"]);
                return;
            }
        }

        conversation.AnswerAmount(rials, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await AskAsync(chat, conversation, userId, cancellationToken);
    }

    private async Task OnDateAsync(BotChat chat, Conversation conversation, long userId, Func<DateOnly, DateOnly> dayOf, CancellationToken cancellationToken)
    {
        DateOnly today;
        DateOnly start;
        using (var visit = await OpenAsync(chat, conversation, userId, cancellationToken))
        {
            if (visit is null)
            {
                return;
            }

            var settings = await db.Buildings.AsNoTracking().SingleAsync(cancellationToken);
            (today, start) = (settings.DateOf(clock.GetUtcNow()), settings.GoLiveDate);
        }

        var date = dayOf(today);
        if (date > today)
        {
            await AskAsync(chat, conversation, userId, cancellationToken, chat.Text["ClaimDateFuture"]);
            return;
        }

        if (date < start)
        {
            await AskAsync(chat, conversation, userId, cancellationToken, chat.Text.Format("ClaimDateTooEarly", BotText.Day(start)));
            return;
        }

        conversation.AnswerDate(date, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await AskAsync(chat, conversation, userId, cancellationToken);
    }

    private async Task OnTextAsync(
        BotChat chat, Conversation conversation, long userId, string text, int maxLength, Action<string, DateTimeOffset> answer, CancellationToken cancellationToken)
    {
        var errors = new List<DomainError>();
        var clean = TextRules.RequiredText(text, maxLength, "text", errors);
        if (errors.Count > 0)
        {
            await AskAsync(chat, conversation, userId, cancellationToken, chat.Text.Format("TextInvalid", maxLength.ToString(CultureInfo.InvariantCulture)));
            return;
        }

        answer(clean, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await AskAsync(chat, conversation, userId, cancellationToken);
    }

    /// <summary>The receipt as a photo or a file, checked and cleaned like an upload on the site (R-0017).</summary>
    private async Task OnFileAsync(BotChat chat, Conversation conversation, long userId, IncomingFile file, CancellationToken cancellationToken)
    {
        long tenantId;
        using (var visit = await OpenAsync(chat, conversation, userId, cancellationToken))
        {
            if (visit is null)
            {
                return;
            }

            tenantId = visit.Building.TenantId;
        }

        // A download can take many seconds (spike of M4B step B.1).
        await chat.SendAsync(chat.Text["ReceiptReceived"], null, cancellationToken);
        var form = conversation.FormUpdateId;
        db.Detach(conversation);
        var downloaded = await chat.Channel.DownloadFileAsync(file, StoredFile.MaxSize, cancellationToken);
        Result<Contracts.Files.FileItem>? stored = downloaded.Ok ? await files.UploadAsync(downloaded.Value!, file.Name, cancellationToken) : null;
        var limit = await files.MaxSizeAsync(tenantId, cancellationToken);

        // Another photo or a button may have changed the chat meanwhile.
        conversation = await ReadAsync(chat, cancellationToken);
        if (conversation.FormUpdateId != form || conversation.Step != ConversationStep.AwaitingReceipt)
        {
            await chat.SendAsync(chat.Text[conversation.FormUpdateId == form ? "ReceiptAlreadyKept" : "ClaimClosed"], null, cancellationToken);
            return;
        }

        if (downloaded.Error == ChannelResult.FileTooLarge || (stored is { IsSuccess: true } && stored.Value.Size > limit))
        {
            await AskAsync(chat, conversation, userId, cancellationToken, chat.Text.Format("ReceiptTooLarge", (limit / 1024).ToString("#,0", CultureInfo.InvariantCulture)));
            return;
        }

        if (stored is null)
        {
            await AskAsync(chat, conversation, userId, cancellationToken, chat.Text["ReceiptNotDownloaded"]);
            return;
        }

        if (!stored.IsSuccess)
        {
            await AskAsync(chat, conversation, userId, cancellationToken, chat.Text[stored.Errors[0].Code == FileErrors.TooManyUnused ? "ReceiptTooMany" : "ReceiptUnreadable"]);
            return;
        }

        var caption = conversation.Form == BotForm.Claim ? TextRules.OptionalText(chat.Update.Caption, PaymentClaim.ReceiptTextMaxLength, "receiptText", []) : null;
        conversation.AnswerReceipt(stored.Value.Id, caption, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await AskAsync(chat, conversation, userId, cancellationToken);
    }

    /// <summary>Asks the open question, after what was wrong with the last answer.</summary>
    internal async Task AskAsync(BotChat chat, Conversation conversation, long userId, CancellationToken cancellationToken, string? problem = null)
    {
        var text = chat.Text;
        var form = conversation.Form!.Value;
        string question;
        List<IReadOnlyList<Choice>> rows = [];
        switch (conversation.Step)
        {
            case ConversationStep.AwaitingPayer:
                await AskPayerAsync(chat, conversation, userId, cancellationToken);
                return;
            case ConversationStep.AwaitingAmount:
                question = text["AskAmount." + form];
                break;
            case ConversationStep.AwaitingDate:
                question = text.Format(form == BotForm.Claim ? "AskClaimDate" : "AskDay", text.Rials(conversation.FormRials!.Value));
                rows.Add([Answer(conversation, text["Today"], Today), Answer(conversation, text["Yesterday"], Yesterday)]);
                break;
            case ConversationStep.AwaitingMethod:
                question = text["AskClaimMethod"];
                rows.AddRange(Options(Enum.GetValues<PaymentMethod>(), "PaymentMethod.", MethodPrefix));
                break;
            case ConversationStep.AwaitingFund:
                question = text["AskFund"];
                rows.AddRange(Options(Enum.GetValues<FundCode>(), "Fund.", FundPrefix));
                break;
            case ConversationStep.AwaitingPayee:
                question = text["AskPayee"];
                break;
            case ConversationStep.AwaitingDescription:
                question = text["AskDescription." + form];
                break;
            case ConversationStep.AwaitingReason:
                question = text["AskReason"];
                break;
            case ConversationStep.AwaitingMoneyAccount:
                question = text["AskMoneyAccount." + form];
                rows.AddRange(Options(AccountsOf(conversation), "MoneyAccount.", MoneyAccountPrefix));
                break;
            case ConversationStep.AwaitingReceipt:
                question = text[form == BotForm.Claim ? "AskReceipt" : "AskInvoice"];
                rows.Add([Answer(conversation, text["NoReceipt"], NoReceipt)]);
                break;
            case ConversationStep.AwaitingConfirmation:
                if (await SummaryAsync(chat, conversation, userId, cancellationToken) is not { } summary)
                {
                    return;
                }

                question = summary;
                rows.Add([Answer(conversation, text["Send." + form], Send)]);
                break;
            default:
                throw new InvalidOperationException($"No question at {conversation.Step}.");
        }

        rows.Add([CancelChoice(text, conversation)]);
        await chat.ShowAsync(problem is null ? question : problem + "\n\n" + question, new ChoiceKeyboard(rows), cancellationToken);

        IEnumerable<IReadOnlyList<Choice>> Options<T>(IEnumerable<T> values, string name, string prefix)
            where T : struct, Enum =>
            values.Select(v => (IReadOnlyList<Choice>)[Answer(conversation, text[name + v], prefix + Convert.ToInt32(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture))]);
    }

    /// <summary>Asks for the apartment; a small building gets a button for each payer.</summary>
    private async Task AskPayerAsync(BotChat chat, Conversation conversation, long userId, CancellationToken cancellationToken)
    {
        IReadOnlyList<Contracts.Payments.PayerBalance> payers;
        using (var visit = await OpenAsync(chat, conversation, userId, cancellationToken))
        {
            if (visit is null)
            {
                return;
            }

            payers = await debts.FindPayersAsync(null, PayersShown + 1, cancellationToken);
        }

        await ShowPayersAsync(chat, conversation, payers.Count > PayersShown ? [] : payers, chat.Text["AskPayer"], cancellationToken);
    }

    /// <summary>All answers, for a last look; null when the building or the record is not there for the person any more, which they
    /// were told.</summary>
    private async Task<string?> SummaryAsync(BotChat chat, Conversation conversation, long userId, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var receipt = text[conversation.FormReceiptFileId is not null ? "Receipt.File" : conversation.FormReceiptText is not null ? "Receipt.Text" : "Receipt.None"];
        if (conversation.Form == BotForm.Claim)
        {
            return text.Format("ClaimSummary", Amount(), Day(), text["PaymentMethod." + conversation.FormMethod], receipt);
        }

        using var visit = await OpenAsync(chat, conversation, userId, cancellationToken);
        if (visit is null)
        {
            return null;
        }

        var subject = conversation.FormSubjectId!.Value;
        switch (conversation.Form)
        {
            case BotForm.Expense:
                var category = await db.CostCategories.AsNoTracking().SingleAsync(c => c.Id == subject, cancellationToken);
                return text.Format(
                    "ExpenseSummary",
                    text.Pick(category.NameFa, category.NameEn),
                    text["Fund." + category.Fund],
                    Amount(),
                    Day(),
                    conversation.FormPayee!,
                    conversation.FormText!,
                    text["MoneyAccount." + conversation.FormMoneyAccount],
                    receipt);
            case BotForm.OtherIncome:
                var account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == subject, cancellationToken);
                return text.Format(
                    "IncomeSummary",
                    text.Pick(account.NameFa, account.NameEn),
                    text["Fund." + conversation.FormFund],
                    Amount(),
                    Day(),
                    conversation.FormText!,
                    text["MoneyAccount." + conversation.FormMoneyAccount],
                    receipt);
            case BotForm.CashPayment:
                return text.Format("CashSummary", await PayerAsync(subject), Amount(), Day());
            default:
                var claim = await db.PaymentClaims.AsNoTracking().SingleAsync(c => c.Id == subject, cancellationToken);
                var payer = await PayerAsync(claim.TenureId);
                return conversation.Form == BotForm.Rejection
                    ? text.Format("RejectionSummary", payer, text.Rials(claim.AmountRials), BotText.Day(claim.PaidOn), conversation.FormText!)
                    : text.Format("CorrectionSummary", payer, text.Rials(claim.AmountRials), BotText.Day(claim.PaidOn), Amount(), conversation.FormText!);
        }

        string Amount() => text.Rials(conversation.FormRials!.Value);

        string Day() => BotText.Day(conversation.FormDate!.Value);

        async Task<string> PayerAsync(long tenureId) => NameOf(text, (await debts.PayersAsync([tenureId], cancellationToken)).Single().Reference);
    }

    /// <summary>Income never comes in at the manager.</summary>
    private static PaidFrom[] AccountsOf(Conversation conversation) =>
        conversation.Form == BotForm.Expense ? [PaidFrom.Bank, PaidFrom.CashBox, PaidFrom.Manager] : [PaidFrom.Bank, PaidFrom.CashBox];

    private static Choice Answer(Conversation conversation, string label, string answer) => new(label, AnswerOf(conversation, answer));

    private static string AnswerOf(Conversation conversation, string answer) =>
        $"{AnswerPrefix}{conversation.FormUpdateId!.Value.ToString(CultureInfo.InvariantCulture)}:{answer}";

    private static T? EnumOf<T>(string answer, string prefix)
        where T : struct, Enum =>
        answer.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(answer.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && Enum.IsDefined(typeof(T), number)
            ? (T)Enum.ToObject(typeof(T), number)
            : null;
}
