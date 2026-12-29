using System.Globalization;
using BuildingHub.Application.Charges;
using BuildingHub.Application.Common;
using BuildingHub.Application.Payments;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Messaging;
using Microsoft.EntityFrameworkCore;
using AccountType = BuildingHub.Domain.Ledger.AccountType;

namespace BuildingHub.Application.Messaging;

/// <summary>
/// What the manager writes in the bot (R-0021 FR-9): another amount for a claim or its rejection, an expense, cash from a payer,
/// and other income. <see cref="BotForms"/> asks the questions; this starts the forms and sends them through the use cases of the
/// site, after a TOTP code when the last one is too old (FR-5).
/// </summary>
public sealed class BotManagerForms(
    IAppDb db,
    BotStaff staff,
    BotForms forms,
    BotStepUp stepUp,
    PaymentClaims claims,
    TenurePayments payments,
    Expenses expenses,
    OtherIncomes incomes,
    CostCategories categories,
    ISiteLinks site,
    TimeProvider clock)
{
    private const string CategoriesPrefix = "ke:";
    private const string ExpensePrefix = "kx:";
    private const string CashPrefix = "kp:";
    private const string IncomeAccountsPrefix = "ki:";
    private const string IncomePrefix = "kn:";
    private const string CorrectionPrefix = "ko:";
    private const string RejectionPrefix = "kr:";

    private const int PerPage = 8;

    internal static string CategoriesOf(long tenantId) => BotData.Of(CategoriesPrefix, tenantId, 1);

    internal static string IncomeAccountsOf(long tenantId) => BotData.Of(IncomeAccountsPrefix, tenantId, 1);

    internal static string CashOf(long tenantId) => BotData.Of(CashPrefix, tenantId);

    internal static string CorrectionOf(long tenantId, long claimId) => BotData.Of(CorrectionPrefix, tenantId, claimId);

    internal static string RejectionOf(long tenantId, long claimId) => BotData.Of(RejectionPrefix, tenantId, claimId);

    /// <summary>Handles a button that starts one of these forms; false for any other.</summary>
    internal async Task<bool> HandleAsync(BotChat chat, Conversation conversation, MessengerAccount link, long userId, string choice, CancellationToken cancellationToken)
    {
        if (BotData.TryRead(choice, CategoriesPrefix, out var ids, 2))
        {
            await ManageAsync(async visit => await ShowOptionsAsync(
                chat, visit, "ChooseCategory", await CategoriesAsync(chat.Text, cancellationToken), ids[1], CategoriesPrefix, ExpensePrefix, cancellationToken));
        }
        else if (BotData.TryRead(choice, IncomeAccountsPrefix, out ids, 2))
        {
            await ManageAsync(async visit => await ShowOptionsAsync(
                chat, visit, "ChooseIncomeAccount", await IncomeAccountsAsync(chat.Text, cancellationToken), ids[1], IncomeAccountsPrefix, IncomePrefix, cancellationToken));
        }
        else if (BotData.TryRead(choice, ExpensePrefix, out ids, 2))
        {
            await StartAsync(BotForm.Expense, ids[1], async () => (await CategoriesAsync(chat.Text, cancellationToken)).Any(c => c.Id == ids[1]));
        }
        else if (BotData.TryRead(choice, IncomePrefix, out ids, 2))
        {
            await StartAsync(BotForm.OtherIncome, ids[1], async () => (await IncomeAccountsAsync(chat.Text, cancellationToken)).Any(a => a.Id == ids[1]));
        }
        else if (BotData.TryRead(choice, CashPrefix, out ids, 1))
        {
            await StartAsync(BotForm.CashPayment, null, () => Task.FromResult(true));
        }
        else if (BotData.TryRead(choice, CorrectionPrefix, out ids, 2))
        {
            await StartAsync(BotForm.Correction, ids[1], () => IsWaitingAsync(ids[1], cancellationToken));
        }
        else if (BotData.TryRead(choice, RejectionPrefix, out ids, 2))
        {
            await StartAsync(BotForm.Rejection, ids[1], () => IsWaitingAsync(ids[1], cancellationToken));
        }
        else
        {
            return false;
        }

        return true;

        async Task ManageAsync(Func<BotVisit, Task> work)
        {
            using var visit = await staff.EnterToManageAsync(chat, conversation, link, userId, ids[0], choice, cancellationToken);
            if (visit is null)
            {
                return;
            }

            if (!(await db.Buildings.AsNoTracking().SingleAsync(cancellationToken)).IsLive)
            {
                await chat.ShowAsync(chat.Text["BooksNotStarted"], null, cancellationToken);
                return;
            }

            await work(visit);
        }

        async Task StartAsync(BotForm form, long? subject, Func<Task<bool>> exists)
        {
            var started = false;
            await ManageAsync(async _ =>
            {
                started = await exists();
                if (!started)
                {
                    await chat.ShowAsync(chat.Text["NotAvailable"], null, cancellationToken);
                }
            });
            if (started)
            {
                conversation.StartForm(form, chat.Update.UpdateId, ids[0], subject, clock.GetUtcNow());
                await db.SaveAsync(cancellationToken);
                await forms.AskAsync(chat, conversation, userId, cancellationToken);
            }
        }
    }

    /// <summary>Sends the confirmed form, or asks for a TOTP code first. <paramref name="codePassed"/> is true when a right one was
    /// typed for this very form.</summary>
    internal async Task SendAsync(BotChat chat, Conversation conversation, MessengerAccount link, long userId, bool codePassed, CancellationToken cancellationToken)
    {
        using var visit = await forms.OpenAsync(chat, conversation, userId, cancellationToken);
        if (visit is null)
        {
            return;
        }

        if (!codePassed && !await stepUp.AllowsAsync(link, conversation, BotForms.SendOf(conversation), cancellationToken))
        {
            await stepUp.AskAsync(chat, conversation, userId, BotForms.CancelChoice(chat.Text, conversation), cancellationToken);
            return;
        }

        var form = conversation.FormUpdateId!.Value;
        var key = BotForms.KeyOf(conversation);
        var subject = conversation.FormSubjectId!.Value;
        switch (conversation.Form)
        {
            case BotForm.Correction:
                var corrected = await claims.ApproveAsync(subject, new ApproveClaimRequest(conversation.FormRials, conversation.FormText), key, cancellationToken);
                await forms.FinishAsync(chat, form, cancellationToken);
                await staff.ShowReviewedAsync(chat, visit, subject, corrected, "ReviewApproved", cancellationToken);
                break;
            case BotForm.Rejection:
                var rejected = await claims.RejectAsync(subject, new RejectClaimRequest(conversation.FormText), key, cancellationToken);
                await forms.FinishAsync(chat, form, cancellationToken);
                await staff.ShowReviewedAsync(chat, visit, subject, rejected, "ReviewRejected", cancellationToken);
                break;
            case BotForm.Expense:
                await SendExpenseAsync(chat, visit, conversation, form, subject, key, cancellationToken);
                break;
            case BotForm.CashPayment:
                await SendCashAsync(chat, visit, conversation, form, subject, key, cancellationToken);
                break;
            case BotForm.OtherIncome:
                await SendIncomeAsync(chat, visit, conversation, form, subject, key, cancellationToken);
                break;
            default:
                throw new InvalidOperationException($"{conversation.Form} is not the manager's.");
        }
    }

    private async Task SendExpenseAsync(BotChat chat, BotVisit visit, Conversation form, long formId, long categoryId, Guid key, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var fund = await db.CostCategories.AsNoTracking().Where(c => c.Id == categoryId).Select(c => c.Fund).SingleAsync(cancellationToken);
        var recorded = await expenses.RecordAsync(
            new RecordExpenseRequest(
                form.FormDate!.Value,
                categoryId,
                (FundCode)(int)fund,
                form.FormRials!.Value,
                form.FormText,
                (PaidFrom)(int)form.FormMoneyAccount!.Value,
                PayeeName: form.FormPayee,
                FileIds: form.FormReceiptFileId is { } file ? [file] : null),
            key,
            cancellationToken);
        await forms.FinishAsync(chat, formId, cancellationToken);
        if (!recorded.IsSuccess)
        {
            await RefuseAsync(chat, visit, recorded.Errors, "expenses/new", cancellationToken);
            return;
        }

        var expense = recorded.Value.Expense.Expense;
        List<string> lines =
        [
            text.Format("ExpenseRecorded", text.Pick(expense.Category.NameFa, expense.Category.NameEn), text.Rials(expense.Amount), BotText.Day(expense.Date), expense.Payee),
            .. recorded.Value.Warnings.Select(w => text.Format("ExpenseWarning." + w.Kind, text.Rials(w.Amount ?? 0))),
        ];
        await DoneAsync(chat, visit, string.Join('\n', lines), $"expenses/{expense.Id.ToString(CultureInfo.InvariantCulture)}", cancellationToken);
    }

    private async Task SendCashAsync(BotChat chat, BotVisit visit, Conversation form, long formId, long tenureId, Guid key, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var recorded = await payments.RecordAsync(
            new RecordPaymentRequest(tenureId, form.FormDate!.Value, form.FormRials!.Value, PaymentMethod.Cash), key, cancellationToken);
        await forms.FinishAsync(chat, formId, cancellationToken);
        if (!recorded.IsSuccess)
        {
            await RefuseAsync(chat, visit, recorded.Errors, "payments/new", cancellationToken);
            return;
        }

        var payment = recorded.Value.Payment;
        var said = text.Format("CashRecorded", BotForms.NameOf(text, payment.Payer), text.Rials(payment.Amount), BotText.Day(payment.PaidOn));
        await DoneAsync(
            chat,
            visit,
            payment.Credit > 0 ? said + "\n" + text.Format("BecameCredit", text.Rials(payment.Credit)) : said,
            $"payments/{payment.Id.ToString(CultureInfo.InvariantCulture)}",
            cancellationToken);
    }

    private async Task SendIncomeAsync(BotChat chat, BotVisit visit, Conversation form, long formId, long accountId, Guid key, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var recorded = await incomes.RecordAsync(
            new RecordOtherIncomeRequest(
                form.FormDate!.Value,
                accountId,
                (FundCode)(int)form.FormFund!.Value,
                form.FormRials!.Value,
                form.FormText,
                form.FormMoneyAccount == Domain.Treasury.PaidFrom.Bank ? MoneyAccountKind.Bank : MoneyAccountKind.CashBox,
                FileIds: form.FormReceiptFileId is { } file ? [file] : null),
            key,
            cancellationToken);
        await forms.FinishAsync(chat, formId, cancellationToken);
        if (!recorded.IsSuccess)
        {
            await RefuseAsync(chat, visit, recorded.Errors, "income", cancellationToken);
            return;
        }

        var income = recorded.Value;
        await DoneAsync(
            chat,
            visit,
            text.Format("IncomeRecorded", text.Pick(income.Category.NameFa, income.Category.NameEn), text.Rials(income.Amount), BotText.Day(income.Date)),
            $"income/{income.Id.ToString(CultureInfo.InvariantCulture)}",
            cancellationToken);
    }

    private Task RefuseAsync(BotChat chat, BotVisit visit, IReadOnlyList<DomainError> errors, string path, CancellationToken cancellationToken) =>
        DoneAsync(chat, visit, BotStaff.Problem(chat.Text, errors[0].Code), path, cancellationToken);

    private async Task DoneAsync(BotChat chat, BotVisit visit, string message, string path, CancellationToken cancellationToken)
    {
        var rows = new List<IReadOnlyList<Choice>>();
        rows.AddPage(site, visit.Building, path, chat.Text["OpenOnSite"]);
        rows.Add([new Choice(chat.Text["Back"], BotResidents.BuildingOf(visit.Building.TenantId))]);
        await chat.ShowAsync(message, new ChoiceKeyboard(rows), cancellationToken);
    }

    private static async Task ShowOptionsAsync(
        BotChat chat, BotVisit visit, string question, IReadOnlyList<(long Id, string Name)> options, long page, string listPrefix, string startPrefix, CancellationToken cancellationToken)
    {
        var tenantId = visit.Building.TenantId;
        var shown = BotRows.Page(page, options.Count, PerPage);
        var rows = options.Skip((shown - 1) * PerPage).Take(PerPage)
            .Select(o => (IReadOnlyList<Choice>)[new Choice(BotRows.Label(o.Name), BotData.Of(startPrefix, tenantId, o.Id))])
            .ToList();
        rows.AddPages(chat.Text, shown, options.Count, PerPage, p => BotData.Of(listPrefix, tenantId, p));
        rows.Add([new Choice(chat.Text["Back"], BotResidents.BuildingOf(tenantId))]);
        await chat.ShowAsync(chat.Text[options.Count == 0 ? "NothingToChoose" : question], new ChoiceKeyboard(rows), cancellationToken);
    }

    /// <summary>The cost categories an expense may have.</summary>
    private async Task<IReadOnlyList<(long Id, string Name)>> CategoriesAsync(BotText text, CancellationToken cancellationToken) =>
        [.. (await categories.ListAsync(cancellationToken)).Where(c => c.IsActive && c.ExpenseAccount is not null).Select(c => (c.Id, text.Pick(c.NameFa, c.NameEn)))];

    /// <summary>The income accounts the system does not post to itself.</summary>
    private async Task<IReadOnlyList<(long Id, string Name)>> IncomeAccountsAsync(BotText text, CancellationToken cancellationToken) =>
        [.. (await db.Accounts.AsNoTracking().Where(a => a.Type == AccountType.Income && a.IsActive && !a.IsSystem).OrderBy(a => a.Code)
            .Select(a => new { a.Id, a.NameFa, a.NameEn }).ToListAsync(cancellationToken)).Select(a => (a.Id, text.Pick(a.NameFa, a.NameEn)))];

    private Task<bool> IsWaitingAsync(long claimId, CancellationToken cancellationToken) =>
        db.PaymentClaims.AnyAsync(c => c.Id == claimId && c.Status == Domain.Payments.ClaimStatus.Submitted, cancellationToken);
}
