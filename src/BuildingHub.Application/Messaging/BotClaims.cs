using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BuildingHub.Application.Common;
using BuildingHub.Application.Files;
using BuildingHub.Application.Payments;
using BuildingHub.Application.Tenancy;
using BuildingHub.Contracts.Payments;
using BuildingHub.Domain.Calendar;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Files;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.Payments;
using Microsoft.EntityFrameworkCore;
using PaymentMethod = BuildingHub.Domain.Payments.PaymentMethod;

namespace BuildingHub.Application.Messaging;

/// <summary>
/// Telling the manager of a payment in the bot (R-0021 FR-8, R-0010 FR-1): how much, when, how, the receipt, and a last look
/// before it is sent through the use case of the site. The answers wait in the <see cref="Conversation"/>. Every button names
/// the claim it belongs to, so one of an older claim does nothing. The claim's idempotency key comes from the update that began
/// it (ADR 0018), so pressing "send" twice sends one claim.
/// </summary>
public sealed class BotClaims(IAppDb db, BotBuildings buildings, OwnPayments payments, StoredFiles files, TenantScope tenant, TimeProvider clock)
{
    private const string StartPrefix = "c:";
    private const string AnswerPrefix = "v:";

    private const string Today = "t";
    private const string Yesterday = "y";
    private const string NoReceipt = "n";
    private const string Send = "s";
    private const string Cancel = "x";
    private const string MethodPrefix = "m";

    internal static string StartOf(long tenantId, long tenureId) => BotData.Of(StartPrefix, tenantId, tenureId);

    /// <summary>Whether <paramref name="choice"/> is a button of this flow, which keeps what the chat remembers.</summary>
    internal static bool IsAnswer(string? choice) => choice?.StartsWith(AnswerPrefix, StringComparison.Ordinal) == true;

    internal static bool IsWriting(Conversation conversation) => conversation.ClaimUpdateId is not null;

    /// <summary>Handles a button of the flow; false for any other.</summary>
    internal async Task<bool> HandleAsync(BotChat chat, Conversation conversation, long userId, string choice, CancellationToken cancellationToken)
    {
        if (BotData.TryRead(choice, StartPrefix, out var ids, 2))
        {
            await StartAsync(chat, conversation, userId, ids[0], ids[1], cancellationToken);
            return true;
        }

        if (!IsAnswer(choice))
        {
            return false;
        }

        var parts = choice[AnswerPrefix.Length..].Split(':');
        if (parts.Length != 2 || conversation.ClaimUpdateId is not { } claim || parts[0] != claim.ToString(CultureInfo.InvariantCulture))
        {
            await chat.ShowAsync(chat.Text["ClaimClosed"], null, cancellationToken);
            return true;
        }

        await OnAnswerAsync(chat, conversation, userId, parts[1], cancellationToken);
        return true;
    }

    private async Task StartAsync(BotChat chat, Conversation conversation, long userId, long tenantId, long tenureId, CancellationToken cancellationToken)
    {
        if (await OpenBuildingAsync(chat, userId, tenantId, cancellationToken) is not { } building)
        {
            return;
        }

        PayerBalance? balance;
        using (tenant.Visit(building.TenantId))
        {
            if (!(await db.Buildings.AsNoTracking().SingleAsync(cancellationToken)).IsLive)
            {
                await chat.ShowAsync(chat.Text["BooksNotStarted"], null, cancellationToken);
                return;
            }

            balance = (await payments.AccountsAsync(cancellationToken)).FirstOrDefault(a => a.Balance.Payer.TenureId == tenureId)?.Balance;
        }

        if (balance is null)
        {
            await chat.ShowAsync(chat.Text["NotAvailable"], null, cancellationToken);
            return;
        }

        conversation.StartClaim(chat.Update.UpdateId, tenantId, tenureId, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        var rows = new List<IReadOnlyList<Choice>>();
        if (balance.Owed > 0)
        {
            rows.Add([Answer(conversation, chat.Text.Rials(balance.Owed), balance.Owed.ToString(CultureInfo.InvariantCulture))]);
        }

        rows.Add([CancelChoice(chat, conversation)]);
        await chat.ShowAsync(
            chat.Text.Format("ApartmentTitle", building.Name, balance.Payer.Apartment) + "\n" + chat.Text.Format("Owed", chat.Text.Rials(balance.Owed)) + "\n\n" + chat.Text["AskClaimAmount"],
            new ChoiceKeyboard(rows),
            cancellationToken);
    }

    private async Task OnAnswerAsync(BotChat chat, Conversation conversation, long userId, string answer, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        switch (conversation.Step, answer)
        {
            case (_, Cancel):
                conversation.Reset(now);
                await db.SaveAsync(cancellationToken);
                await chat.ShowAsync(chat.Text["ClaimCancelled"], null, cancellationToken);
                return;
            case (ConversationStep.AwaitingClaimAmount, _):
                await OnAmountAsync(chat, conversation, answer, cancellationToken);
                return;
            case (ConversationStep.AwaitingClaimDate, Today or Yesterday):
                await OnDateAsync(chat, conversation, userId, today => answer == Today ? today : today.AddDays(-1), cancellationToken);
                return;
            case (ConversationStep.AwaitingClaimMethod, _) when MethodOf(answer) is { } method:
                conversation.AnswerClaimMethod(method, now);
                break;
            case (ConversationStep.AwaitingClaimReceipt, NoReceipt):
                conversation.AnswerClaimReceipt(null, null, now);
                break;
            case (ConversationStep.AwaitingClaimConfirmation, Send):
                await SendAsync(chat, conversation, userId, cancellationToken);
                return;
        }

        // Also for a button of a question that was answered already: the chat shows the one that is open.
        await db.SaveAsync(cancellationToken);
        await AskAsync(chat, conversation, cancellationToken);
    }

    /// <summary>A message while a claim is being written: the answer to the open question, or the receipt.</summary>
    internal async Task OnMessageAsync(BotChat chat, Conversation conversation, long userId, string text, CancellationToken cancellationToken)
    {
        if (chat.Update.File is { } file)
        {
            if (conversation.Step == ConversationStep.AwaitingClaimReceipt)
            {
                await OnFileAsync(chat, conversation, userId, file, cancellationToken);
                return;
            }

            // Photos sent together arrive one by one, and a claim has one receipt.
            await chat.SendAsync(
                chat.Text[conversation.Step == ConversationStep.AwaitingClaimConfirmation ? "ReceiptAlreadyKept" : "ReceiptTooEarly"], null, cancellationToken);
            return;
        }

        switch (conversation.Step)
        {
            case ConversationStep.AwaitingClaimAmount:
                await OnAmountAsync(chat, conversation, text, cancellationToken);
                break;
            case ConversationStep.AwaitingClaimDate:
                if (SolarHijriDate.TryParse(text, out var typed))
                {
                    await OnDateAsync(chat, conversation, userId, _ => SolarHijriCalendar.ToGregorian(typed), cancellationToken);
                }
                else
                {
                    await AskAsync(chat, conversation, cancellationToken, "ClaimDateInvalid");
                }

                break;
            case ConversationStep.AwaitingClaimReceipt:
                var errors = new List<DomainError>();
                var message = TextRules.RequiredText(text, PaymentClaim.ReceiptTextMaxLength, "receiptText", errors);
                if (errors.Count > 0)
                {
                    await AskAsync(chat, conversation, cancellationToken, "ReceiptTextInvalid");
                    break;
                }

                conversation.AnswerClaimReceipt(null, message, clock.GetUtcNow());
                await db.SaveAsync(cancellationToken);
                await AskAsync(chat, conversation, cancellationToken);
                break;
            default:
                await AskAsync(chat, conversation, cancellationToken);
                break;
        }
    }

    private async Task OnAmountAsync(BotChat chat, Conversation conversation, string text, CancellationToken cancellationToken)
    {
        var day = SolarHijriCalendar.MinDate;
        if (!RialText.TryParse(text, out var rials) || Payment.CheckReceived(day, day, rials, PaymentMethod.Cash).Count > 0)
        {
            await AskAsync(chat, conversation, cancellationToken, "ClaimAmountInvalid");
            return;
        }

        conversation.AnswerClaimAmount(rials, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await AskAsync(chat, conversation, cancellationToken);
    }

    private async Task OnDateAsync(BotChat chat, Conversation conversation, long userId, Func<DateOnly, DateOnly> dayOf, CancellationToken cancellationToken)
    {
        if (await OpenBuildingAsync(chat, userId, conversation.ClaimTenantId!.Value, cancellationToken) is not { } building)
        {
            return;
        }

        DateOnly today;
        DateOnly start;
        using (tenant.Visit(building.TenantId))
        {
            var settings = await db.Buildings.AsNoTracking().SingleAsync(cancellationToken);
            (today, start) = (settings.DateOf(clock.GetUtcNow()), settings.GoLiveDate);
        }

        var paidOn = dayOf(today);
        if (paidOn > today)
        {
            await AskAsync(chat, conversation, cancellationToken, "ClaimDateFuture");
            return;
        }

        if (paidOn < start)
        {
            await AskAsync(chat, conversation, cancellationToken, "ClaimDateTooEarly", BotText.Day(start));
            return;
        }

        conversation.AnswerClaimDate(paidOn, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await AskAsync(chat, conversation, cancellationToken);
    }

    /// <summary>The receipt as a photo or a file, checked and cleaned like an upload on the site (R-0017).</summary>
    private async Task OnFileAsync(BotChat chat, Conversation conversation, long userId, IncomingFile file, CancellationToken cancellationToken)
    {
        if (await OpenBuildingAsync(chat, userId, conversation.ClaimTenantId!.Value, cancellationToken) is not { } building)
        {
            return;
        }

        // A download can take many seconds (spike of M4B step B.1).
        await chat.SendAsync(chat.Text["ReceiptReceived"], null, cancellationToken);
        var claim = conversation.ClaimUpdateId;
        db.Detach(conversation);
        var downloaded = await chat.Channel.DownloadFileAsync(file, StoredFile.MaxSize, cancellationToken);
        Result<Contracts.Files.FileItem>? stored = downloaded.Ok ? await files.UploadAsync(downloaded.Value!, file.Name, cancellationToken) : null;
        var limit = await files.MaxSizeAsync(building.TenantId, cancellationToken);

        // Another photo or a button may have changed the chat meanwhile.
        conversation = await db.Conversations.SingleAsync(c => c.Messenger == chat.Messenger && c.ChatId == chat.Update.ChatId, cancellationToken);
        if (conversation.ClaimUpdateId != claim || conversation.Step != ConversationStep.AwaitingClaimReceipt)
        {
            await chat.SendAsync(chat.Text[conversation.ClaimUpdateId == claim ? "ReceiptAlreadyKept" : "ClaimClosed"], null, cancellationToken);
            return;
        }

        if (downloaded.Error == ChannelResult.FileTooLarge || (stored is { IsSuccess: true } && stored.Value.Size > limit))
        {
            await AskAsync(chat, conversation, cancellationToken, "ReceiptTooLarge", (limit / 1024).ToString("#,0", CultureInfo.InvariantCulture));
            return;
        }

        if (stored is null)
        {
            await AskAsync(chat, conversation, cancellationToken, "ReceiptNotDownloaded");
            return;
        }

        if (!stored.IsSuccess)
        {
            await AskAsync(chat, conversation, cancellationToken, stored.Errors[0].Code == FileErrors.TooManyUnused ? "ReceiptTooMany" : "ReceiptUnreadable");
            return;
        }

        var caption = TextRules.OptionalText(chat.Update.Caption, PaymentClaim.ReceiptTextMaxLength, "receiptText", []);
        conversation.AnswerClaimReceipt(stored.Value.Id, caption, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await AskAsync(chat, conversation, cancellationToken);
    }

    private async Task SendAsync(BotChat chat, Conversation conversation, long userId, CancellationToken cancellationToken)
    {
        if (await OpenBuildingAsync(chat, userId, conversation.ClaimTenantId!.Value, cancellationToken) is not { } building)
        {
            return;
        }

        var (claim, tenure) = (conversation.ClaimUpdateId!.Value, conversation.ClaimTenureId!.Value);
        Result<OwnClaim> sent;
        using (tenant.Visit(building.TenantId))
        {
            sent = await payments.SendAsync(
                new SendClaimRequest(
                    tenure,
                    conversation.ClaimPaidOn!.Value,
                    conversation.ClaimRials!.Value,
                    (Contracts.Payments.PaymentMethod)(int)conversation.ClaimMethod!.Value,
                    ReceiptText: conversation.ClaimReceiptText,
                    ReceiptFileId: conversation.ClaimReceiptFileId),
                KeyOf(chat.Messenger, claim),
                cancellationToken);
        }

        // The use case's transaction dropped what was tracked. When this is not reached, pressing "send" again finds the claim.
        conversation = await db.Conversations.SingleAsync(c => c.Messenger == chat.Messenger && c.ChatId == chat.Update.ChatId, cancellationToken);
        if (conversation.ClaimUpdateId == claim)
        {
            conversation.Reset(clock.GetUtcNow());
            await db.SaveAsync(cancellationToken);
        }

        await chat.ShowAsync(
            sent.IsSuccess ? chat.Text["ClaimSent"] + "\n\n" + BotResidents.Describe(chat.Text, sent.Value)
                : chat.Text[sent.Errors[0].Code is LedgerErrors.NoFiscalYear or LedgerErrors.BooksNotStarted ? "BooksNotStarted" : "ClaimNotSent"],
            new ChoiceKeyboard([[new Choice(chat.Text["MyClaims"], BotResidents.ClaimsOf(building.TenantId, tenure))]]),
            cancellationToken);
    }

    /// <summary>The building when claims can be sent in it now; otherwise says why not and forgets the claim.</summary>
    private async Task<BotBuilding?> OpenBuildingAsync(BotChat chat, long userId, long tenantId, CancellationToken cancellationToken)
    {
        var building = await buildings.FindAsync(userId, tenantId, cancellationToken);
        if (building is { Use: BuildingUse.Full })
        {
            return building;
        }

        var conversation = await db.Conversations.SingleAsync(c => c.Messenger == chat.Messenger && c.ChatId == chat.Update.ChatId, cancellationToken);
        if (IsWriting(conversation))
        {
            conversation.Reset(clock.GetUtcNow());
            await db.SaveAsync(cancellationToken);
        }

        await chat.ShowAsync(chat.Text[building is null ? "NotAvailable" : "BuildingReadOnly"], null, cancellationToken);
        return null;
    }

    /// <summary>Asks the open question, after what was wrong with the last answer.</summary>
    private static Task<ChannelResult<bool>> AskAsync(BotChat chat, Conversation conversation, CancellationToken cancellationToken, string? problem = null, params object[] values)
    {
        var text = chat.Text;
        var (question, rows) = conversation.Step switch
        {
            ConversationStep.AwaitingClaimAmount => (text["AskClaimAmount"], new List<IReadOnlyList<Choice>>()),
            ConversationStep.AwaitingClaimDate => (
                text.Format("AskClaimDate", text.Rials(conversation.ClaimRials!.Value)),
                [[Answer(conversation, text["Today"], Today), Answer(conversation, text["Yesterday"], Yesterday)]]),
            ConversationStep.AwaitingClaimMethod => (
                text["AskClaimMethod"],
                [.. Enum.GetValues<PaymentMethod>().Select(m => (IReadOnlyList<Choice>)
                    [Answer(conversation, text["PaymentMethod." + m], MethodPrefix + ((int)m).ToString(CultureInfo.InvariantCulture))])]),
            ConversationStep.AwaitingClaimReceipt => (text["AskReceipt"], [[Answer(conversation, text["NoReceipt"], NoReceipt)]]),
            ConversationStep.AwaitingClaimConfirmation => (Summary(text, conversation), [[Answer(conversation, text["SendClaim"], Send)]]),
            _ => throw new InvalidOperationException($"No claim question at {conversation.Step}."),
        };
        rows.Add([CancelChoice(chat, conversation)]);
        return chat.ShowAsync(problem is null ? question : text.Format(problem, values) + "\n\n" + question, new ChoiceKeyboard(rows), cancellationToken);
    }

    private static string Summary(BotText text, Conversation claim) => text.Format(
        "ClaimSummary",
        text.Rials(claim.ClaimRials!.Value),
        BotText.Day(claim.ClaimPaidOn!.Value),
        text["PaymentMethod." + claim.ClaimMethod],
        text[claim.ClaimReceiptFileId is not null ? "Receipt.File" : claim.ClaimReceiptText is not null ? "Receipt.Text" : "Receipt.None"]);

    private static Choice Answer(Conversation conversation, string label, string answer) =>
        new(label, $"{AnswerPrefix}{conversation.ClaimUpdateId!.Value.ToString(CultureInfo.InvariantCulture)}:{answer}");

    private static Choice CancelChoice(BotChat chat, Conversation conversation) => Answer(conversation, chat.Text["Cancel"], Cancel);

    private static PaymentMethod? MethodOf(string answer) =>
        answer.StartsWith(MethodPrefix, StringComparison.Ordinal)
            && int.TryParse(answer.AsSpan(MethodPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && Enum.IsDefined((PaymentMethod)number)
            ? (PaymentMethod)number
            : null;

    /// <summary>The idempotency key of the claim begun by the update: the same whenever it is sent.</summary>
    private static Guid KeyOf(Domain.Platform.Messenger messenger, long updateId)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"claim:{messenger}:{updateId}")), hash);
        return new Guid(hash[..16]);
    }
}
