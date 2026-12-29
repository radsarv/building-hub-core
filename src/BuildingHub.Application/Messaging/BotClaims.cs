using BuildingHub.Application.Access;
using BuildingHub.Application.Common;
using BuildingHub.Application.Payments;
using BuildingHub.Contracts.Payments;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Messaging;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Messaging;

/// <summary>
/// Telling the manager of a payment in the bot (R-0021 FR-8, R-0010 FR-1): how much, when, how, the receipt, and a last look
/// before it is sent through the use case of the site. <see cref="BotForms"/> asks the questions.
/// </summary>
public sealed class BotClaims(IAppDb db, BotVisits visits, BotForms forms, OwnPayments payments, TimeProvider clock)
{
    private const string StartPrefix = "c:";

    internal static string StartOf(long tenantId, long tenureId) => BotData.Of(StartPrefix, tenantId, tenureId);

    /// <summary>Handles the button that starts a claim; false for any other.</summary>
    internal async Task<bool> HandleAsync(BotChat chat, Conversation conversation, long userId, string choice, CancellationToken cancellationToken)
    {
        if (!BotData.TryRead(choice, StartPrefix, out var ids, 2))
        {
            return false;
        }

        await StartAsync(chat, conversation, userId, ids[0], ids[1], cancellationToken);
        return true;
    }

    private async Task StartAsync(BotChat chat, Conversation conversation, long userId, long tenantId, long tenureId, CancellationToken cancellationToken)
    {
        string? refused;
        PayerBalance? balance = null;
        string? name = null;
        using (var visit = await visits.EnterAsync(userId, tenantId, BuildingRoles.OwnTenures, cancellationToken))
        {
            name = visit?.Building.Name;
            refused = visit is null ? "NotAvailable"
                : visit.Building.Use != BuildingUse.Full ? "BuildingReadOnly"
                : !(await db.Buildings.AsNoTracking().SingleAsync(cancellationToken)).IsLive ? "BooksNotStarted"
                : null;
            if (refused is null)
            {
                balance = (await payments.AccountsAsync(cancellationToken)).FirstOrDefault(a => a.Balance.Payer.TenureId == tenureId)?.Balance;
            }
        }

        if (balance is null)
        {
            await chat.ShowAsync(chat.Text[refused ?? "NotAvailable"], null, cancellationToken);
            return;
        }

        conversation.StartForm(BotForm.Claim, chat.Update.UpdateId, tenantId, tenureId, clock.GetUtcNow());
        await db.SaveAsync(cancellationToken);
        await BotForms.AskAmountAsync(
            chat,
            conversation,
            chat.Text.Format("ApartmentTitle", name!, balance.Payer.Apartment) + "\n" + chat.Text.Format("Owed", chat.Text.Rials(balance.Owed)),
            balance.Owed,
            cancellationToken);
    }

    /// <summary>Sends the confirmed claim.</summary>
    internal async Task SendAsync(BotChat chat, Conversation conversation, long userId, CancellationToken cancellationToken)
    {
        var (form, tenant, tenure) = (conversation.FormUpdateId!.Value, conversation.FormTenantId!.Value, conversation.FormSubjectId!.Value);
        Result<OwnClaim> sent;
        using (var visit = await forms.OpenAsync(chat, conversation, userId, cancellationToken))
        {
            if (visit is null)
            {
                return;
            }

            sent = await payments.SendAsync(
                new SendClaimRequest(
                    tenure,
                    conversation.FormDate!.Value,
                    conversation.FormRials!.Value,
                    (PaymentMethod)(int)conversation.FormMethod!.Value,
                    ReceiptText: conversation.FormReceiptText,
                    ReceiptFileId: conversation.FormReceiptFileId),
                BotForms.KeyOf(conversation),
                cancellationToken);
        }

        await forms.FinishAsync(chat, form, cancellationToken);
        await chat.ShowAsync(
            sent.IsSuccess ? chat.Text["ClaimSent"] + "\n\n" + BotResidents.Describe(chat.Text, sent.Value)
                : chat.Text[sent.Errors[0].Code is LedgerErrors.NoFiscalYear or LedgerErrors.BooksNotStarted ? "BooksNotStarted" : "ClaimNotSent"],
            new ChoiceKeyboard([[new Choice(chat.Text["MyClaims"], BotResidents.ClaimsOf(tenant, tenure))]]),
            cancellationToken);
    }
}
