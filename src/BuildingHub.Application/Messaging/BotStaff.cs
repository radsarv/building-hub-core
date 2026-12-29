using System.Globalization;
using BuildingHub.Application.Access;
using BuildingHub.Application.Common;
using BuildingHub.Application.Ledger;
using BuildingHub.Application.Payments;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Payments;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using ClaimStatus = BuildingHub.Contracts.Payments.ClaimStatus;

namespace BuildingHub.Application.Messaging;

/// <summary>
/// What the manager, the auditor and past managers read in the bot, and the manager's approval of a claim as it was sent
/// (R-0021 FR-9, FR-10). Reviews with an answer to write, and records of money, are in <see cref="BotManagerForms"/>. Every
/// screen checks the role again (<see cref="BotVisits"/>): a button may be older than the end of a term.
/// </summary>
public sealed class BotStaff(
    IAppDb db,
    BotBuildings buildings,
    BotVisits visits,
    BotStepUp stepUp,
    PaymentClaims claims,
    TenureDebts debts,
    MoneyOverviews money,
    Journal journal,
    ManagerAccounts managers,
    ISiteLinks site,
    TimeProvider clock)
{
    /// <summary>The claims that wait, in the building the person manages or audits.</summary>
    public const string ClaimsData = "k";

    private const string ClaimsPrefix = "kl:";
    private const string ClaimPrefix = "kc:";
    private const string ApprovePrefix = "ka:";
    private const string MoneyPrefix = "km:";
    private const string UnpaidPrefix = "ku:";
    private const string JournalPrefix = "kj:";

    private const int ClaimsPerPage = 8;
    private const int PayersPerPage = 15;
    private const int EntriesPerPage = 8;
    private const int SimilarShown = 3;

    /// <summary>Handles a button of these screens; false for any other. <paramref name="codePassed"/> is true when a right TOTP
    /// code was typed for this very action.</summary>
    internal async Task<bool> HandleAsync(
        BotChat chat, Conversation conversation, MessengerAccount link, long userId, string choice, bool codePassed, CancellationToken cancellationToken)
    {
        long[] ids = [];
        if (choice == ClaimsData)
        {
            await ChooseBuildingAsync(chat, conversation, link, userId, cancellationToken);
        }
        else if (BotData.TryRead(choice, ClaimsPrefix, out ids, 2))
        {
            await ReadAsync(BuildingRoles.ManagementRead, visit => ShowClaimsAsync(chat, visit, ids[1], cancellationToken));
        }
        else if (BotData.TryRead(choice, ClaimPrefix, out ids, 2))
        {
            await ReadAsync(BuildingRoles.ManagementRead, async visit =>
            {
                var claim = await claims.GetAsync(ids[1], cancellationToken);
                await ShowClaimAsync(chat, visit, claim.IsSuccess ? claim.Value : null, null, cancellationToken);
            });
        }
        else if (BotData.TryRead(choice, ApprovePrefix, out ids, 2))
        {
            await ApproveAsync(chat, conversation, link, userId, choice, ids[0], ids[1], codePassed, cancellationToken);
        }
        else if (BotData.TryRead(choice, MoneyPrefix, out ids, 1))
        {
            await ReadAsync(BuildingRoles.ManagementRead, visit => ShowMoneyAsync(chat, visit, cancellationToken));
        }
        else if (BotData.TryRead(choice, UnpaidPrefix, out ids, 2))
        {
            await ReadAsync(BuildingRoles.ManagementRead, visit => ShowUnpaidAsync(chat, visit, ids[1], cancellationToken));
        }
        else if (BotData.TryRead(choice, JournalPrefix, out ids, 2))
        {
            await ReadAsync(BuildingRoles.LedgerRead, visit => ShowJournalAsync(chat, visit, ids[1], cancellationToken));
        }
        else
        {
            return false;
        }

        return true;

        async Task ReadAsync(IReadOnlyList<Role> allowed, Func<BotVisit, Task> show)
        {
            using var visit = await EnterAsync(chat, conversation, link, userId, ids[0], allowed, choice, cancellationToken);
            if (visit is not null)
            {
                await show(visit);
            }
        }
    }

    /// <summary>The buttons of a building for someone with these roles; none for owners and residents.</summary>
    internal static IEnumerable<IReadOnlyList<Choice>> MenuOf(BotText text, BotBuilding building, IReadOnlyCollection<Role> roles)
    {
        var id = building.TenantId;
        if (roles.Any(BuildingRoles.ManagementRead.Contains))
        {
            yield return [new Choice(text["ClaimsToReview"], ClaimsOf(id))];
            yield return [new Choice(text["FundMoney"], BotData.Of(MoneyPrefix, id)), new Choice(text["Unpaid"], BotData.Of(UnpaidPrefix, id, 1))];
        }

        if (roles.Any(BuildingRoles.Management.Contains))
        {
            if (building.Use == BuildingUse.Full)
            {
                yield return [new Choice(text["RecordExpense"], BotManagerForms.CategoriesOf(id)), new Choice(text["RecordCash"], BotManagerForms.CashOf(id))];
                yield return [new Choice(text["RecordIncome"], BotManagerForms.IncomeAccountsOf(id))];
            }
        }
        else if (roles.Any(BuildingRoles.LedgerRead.Contains))
        {
            yield return [new Choice(text["JournalButton"], BotData.Of(JournalPrefix, id, 1))];
        }
    }

    internal static string ClaimsOf(long tenantId) => BotData.Of(ClaimsPrefix, tenantId, 1);

    internal static string ClaimOf(long tenantId, long claimId) => BotData.Of(ClaimPrefix, tenantId, claimId);

    /// <summary>Enters the building with one of the <paramref name="allowed"/> roles, or says why not. A chat that was linked
    /// before its person got a role that needs TOTP shows nothing of it until a code is typed (FR-5); then
    /// <paramref name="data"/> goes on.</summary>
    internal async Task<BotVisit?> EnterAsync(
        BotChat chat, Conversation conversation, MessengerAccount link, long userId, long tenantId, IReadOnlyList<Role> allowed, string data, CancellationToken cancellationToken)
    {
        var visit = await visits.EnterAsync(userId, tenantId, allowed, cancellationToken);
        if (visit is null)
        {
            await chat.ShowAsync(chat.Text["NotAvailable"], null, cancellationToken);
            return null;
        }

        if (!RoleRules.RequiresTotp(visit.ActingRole) || link.TotpAt is not null)
        {
            return visit;
        }

        visit.Dispose();
        conversation.AskStepUp(data, clock.GetUtcNow());
        await stepUp.AskAsync(chat, conversation, userId, new Choice(chat.Text["Cancel"], BotResidents.BuildingsData), cancellationToken);
        return null;
    }

    /// <summary>The same for the manager's work, which a building that can only be read does not take.</summary>
    internal async Task<BotVisit?> EnterToManageAsync(
        BotChat chat, Conversation conversation, MessengerAccount link, long userId, long tenantId, string data, CancellationToken cancellationToken)
    {
        var visit = await EnterAsync(chat, conversation, link, userId, tenantId, BuildingRoles.Management, data, cancellationToken);
        if (visit is not { Building.Use: not BuildingUse.Full })
        {
            return visit;
        }

        visit.Dispose();
        await chat.ShowAsync(chat.Text["BuildingReadOnly"], null, cancellationToken);
        return null;
    }

    private async Task ChooseBuildingAsync(BotChat chat, Conversation conversation, MessengerAccount link, long userId, CancellationToken cancellationToken)
    {
        var read = new List<BotBuilding>();
        foreach (var building in await buildings.ListAsync(userId, cancellationToken))
        {
            using var visit = await visits.EnterAsync(userId, building.TenantId, BuildingRoles.ManagementRead, cancellationToken);
            if (visit is not null)
            {
                read.Add(visit.Building);
            }
        }

        if (read is [var only])
        {
            using var visit = await EnterAsync(chat, conversation, link, userId, only.TenantId, BuildingRoles.ManagementRead, ClaimsOf(only.TenantId), cancellationToken);
            if (visit is not null)
            {
                await ShowClaimsAsync(chat, visit, 1, cancellationToken);
            }

            return;
        }

        await chat.ShowAsync(
            chat.Text[read.Count == 0 ? "NoManagedBuildings" : "ChooseBuilding"],
            read.Count == 0 ? null : new ChoiceKeyboard([.. read.Select(b => (IReadOnlyList<Choice>)[new Choice(BotRows.Label(b.Name), ClaimsOf(b.TenantId))])]),
            cancellationToken);
    }

    private async Task ShowClaimsAsync(BotChat chat, BotVisit visit, long page, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var building = visit.Building;
        var filter = new ClaimFilter(ClaimStatus.Submitted, null, null);
        var waiting = await db.PaymentClaims.CountAsync(c => c.Status == Domain.Payments.ClaimStatus.Submitted, cancellationToken);
        var listed = (await claims.ListAsync(filter, null, "asc", BotRows.Page(page, waiting, ClaimsPerPage), ClaimsPerPage, cancellationToken)).Value;
        var back = new Choice(text["Back"], BotResidents.BuildingOf(building.TenantId));
        if (listed.Total == 0)
        {
            await chat.ShowAsync(text.Format("NoClaimsToReview", building.Name), new ChoiceKeyboard([[back]]), cancellationToken);
            return;
        }

        var rows = listed.Items
            .Select(c => (IReadOnlyList<Choice>)[new Choice(
                BotRows.Label(text.Format("ClaimButton", c.Payer.Apartment, text.Rials(c.Amount), BotText.Day(c.PaidOn))), ClaimOf(building.TenantId, c.Id))])
            .ToList();
        rows.AddPages(text, listed.Page, listed.Total, ClaimsPerPage, p => BotData.Of(ClaimsPrefix, building.TenantId, p));
        rows.AddPage(site, building, "claims", text["OpenOnSite"]);
        rows.Add([back]);
        await chat.ShowAsync(text.Format("ClaimsToReviewTitle", building.Name, listed.Total, text.Rials(listed.TotalAmount)), new ChoiceKeyboard(rows), cancellationToken);
    }

    /// <summary>A claim as the manager reviews it, below <paramref name="heading"/>. Its receipt opens on the site; long numbers
    /// in what the payer wrote are hidden, because bank numbers and phone numbers do not go to chats.</summary>
    internal async Task ShowClaimAsync(BotChat chat, BotVisit visit, ClaimDetails? details, string? heading, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var building = visit.Building;
        var back = new Choice(text["ClaimsToReview"], ClaimsOf(building.TenantId));
        if (details is null)
        {
            await chat.ShowAsync(text["NotAvailable"], new ChoiceKeyboard([[back]]), cancellationToken);
            return;
        }

        var claim = details.Claim;
        List<string> lines =
        [
            .. heading is null ? Array.Empty<string>() : [heading, ""],
            building.Name,
            BotForms.NameOf(text, claim.Payer),
            text.Format("ClaimLine", text.Rials(claim.Amount), BotText.Day(claim.PaidOn), text["PaymentMethod." + claim.Method]),
        ];
        var ended = details.History.LastOrDefault(e => e.Kind is ClaimEventKind.Approved or ClaimEventKind.Rejected or ClaimEventKind.Reversed);
        if (claim.Status != ClaimStatus.Submitted)
        {
            lines.Add(claim.IsReversed ? text["ClaimState.Reversed"]
                : claim.ApprovedAmount is { } approved && approved != claim.Amount ? text.Format("ClaimState.Corrected", text.Rials(approved))
                : text["ClaimState." + claim.Status]);
        }

        if (!string.IsNullOrEmpty(ended?.Reason))
        {
            lines.Add(text.Format("Reason", BotText.HideNumbers(ended.Reason)));
        }

        if (!string.IsNullOrEmpty(details.Reference))
        {
            lines.Add(text.Format("Reference", BotText.HideNumbers(details.Reference)));
        }

        if (details.For.Count > 0)
        {
            lines.Add(text.Format("MeantFor", string.Join(text.IsPersian ? "، " : ", ", details.For.Select(d => BotResidents.DebtName(text, d)))));
        }

        lines.Add(text.Format("ReceiptLine", text[details.Receipt is not null ? "Receipt.File" : details.ReceiptText is not null ? "Receipt.Text" : "Receipt.None"]));
        if (details.ReceiptText is { } message)
        {
            lines.Add(BotText.HideNumbers(message));
        }

        var rows = new List<IReadOnlyList<Choice>>();
        if (claim.Status == ClaimStatus.Submitted)
        {
            var account = await debts.GetAsync(claim.Payer.TenureId, cancellationToken);
            lines.Add("\n" + text.Format("PayerOwes", text.Rials(account.Value.Balance.Owed)));
            if (claim.IsOwn)
            {
                lines.Add(text["OwnClaimWarning"]);
            }

            if (details.Similar.Count > 0)
            {
                lines.Add(text.Format("SimilarWarning", string.Join(
                    text.IsPersian ? "، " : ", ", details.Similar.Take(SimilarShown).Select(s => $"{text.Rials(s.Amount)} ({BotText.Day(s.PaidOn)})"))));
            }

            if (visit.ActingRole == Role.Manager && building.Use == BuildingUse.Full)
            {
                rows.Add([new Choice(text["Approve"], BotData.Of(ApprovePrefix, building.TenantId, claim.Id))]);
                rows.Add(
                [
                    new Choice(text["OtherAmount"], BotManagerForms.CorrectionOf(building.TenantId, claim.Id)),
                    new Choice(text["Reject"], BotManagerForms.RejectionOf(building.TenantId, claim.Id)),
                ]);
            }
        }

        rows.AddPage(site, building, $"claims/{claim.Id.ToString(CultureInfo.InvariantCulture)}", text["OpenClaimOnSite"]);
        rows.Add([back]);
        await chat.ShowAsync(string.Join('\n', lines), new ChoiceKeyboard(rows), cancellationToken);
    }

    /// <summary>Approves a claim with the amount its payer wrote; the oldest debts are paid first. Its idempotency key comes from
    /// the claim, so pressing twice approves once and answers the same (AC-5).</summary>
    private async Task ApproveAsync(
        BotChat chat, Conversation conversation, MessengerAccount link, long userId, string data, long tenantId, long claimId, bool codePassed, CancellationToken cancellationToken)
    {
        using var visit = await EnterToManageAsync(chat, conversation, link, userId, tenantId, data, cancellationToken);
        if (visit is null)
        {
            return;
        }

        if (!codePassed && !await stepUp.AllowsAsync(link, conversation, data, cancellationToken))
        {
            await stepUp.AskAsync(chat, conversation, userId, new Choice(chat.Text["Cancel"], ClaimOf(tenantId, claimId)), cancellationToken);
            return;
        }

        var approved = await claims.ApproveAsync(
            claimId, new ApproveClaimRequest(), BotData.Key(string.Create(CultureInfo.InvariantCulture, $"approve:{tenantId}:{claimId}")), cancellationToken);
        await ShowReviewedAsync(chat, visit, claimId, approved, "ReviewApproved", cancellationToken);
    }

    /// <summary>The claim after a review, or why it was not reviewed.</summary>
    internal async Task ShowReviewedAsync(BotChat chat, BotVisit visit, long claimId, Result<ClaimDetails> reviewed, string done, CancellationToken cancellationToken)
    {
        if (reviewed.IsSuccess)
        {
            await ShowClaimAsync(chat, visit, reviewed.Value, chat.Text[done], cancellationToken);
            return;
        }

        var now = await claims.GetAsync(claimId, cancellationToken);
        await ShowClaimAsync(chat, visit, now.IsSuccess ? now.Value : null, Problem(chat.Text, reviewed.Errors[0].Code), cancellationToken);
    }

    /// <summary>Why the use case refused, for what people can do something about.</summary>
    internal static string Problem(BotText text, string code) => text[code switch
    {
        PaymentErrors.ClaimAlreadyReviewed => "Refused.Reviewed",
        LedgerErrors.PeriodClosed => "Refused.YearClosed",
        LedgerErrors.NoFiscalYear or LedgerErrors.BooksNotStarted => "BooksNotStarted",
        TreasuryErrors.BankAccountRequired => "Refused.NoBankAccount",
        TreasuryErrors.ManagerPaymentDetailsRequired => "Refused.NoPaymentDetails",
        TreasuryErrors.BalanceTooLow => "Refused.BalanceTooLow",
        _ => "Refused.Other",
    }];

    private async Task ShowMoneyAsync(BotChat chat, BotVisit visit, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var building = visit.Building;
        var back = new Choice(text["Back"], BotResidents.BuildingOf(building.TenantId));
        if (!(await db.Buildings.AsNoTracking().SingleAsync(cancellationToken)).IsLive)
        {
            await chat.ShowAsync(text["BooksNotStarted"], new ChoiceKeyboard([[back]]), cancellationToken);
            return;
        }

        var now = await money.GetAsync(cancellationToken);
        List<string> lines = [text.Format("TotalsTitle", building.Name)];
        lines.AddRange(now.Funds.Select(f => text.Format("FundLine", text["Fund." + f.Fund], text.Rials(f.Bank + f.Cash), text.Rials(f.Bank), text.Rials(f.Cash))));
        lines.Add(text.Format("FundLine", text["AllFunds"], text.Rials(now.BankBalance + now.CashBalance), text.Rials(now.BankBalance), text.Rials(now.CashBalance)));
        if (now.OwedToManagers != 0)
        {
            lines.Add("\n" + text.Format("OwedToManagers", text.Rials(now.OwedToManagers)));
        }

        var rows = new List<IReadOnlyList<Choice>>();
        rows.AddPage(site, building, "money", text["OpenOnSite"]);
        rows.Add([back]);
        await chat.ShowAsync(string.Join('\n', lines), new ChoiceKeyboard(rows), cancellationToken);
    }

    /// <summary>Who has overdue debts, by apartment.</summary>
    private async Task ShowUnpaidAsync(BotChat chat, BotVisit visit, long page, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var building = visit.Building;
        var back = new Choice(text["Back"], BotResidents.BuildingOf(building.TenantId));
        var listed = (await debts.ListAsync(PayersShown.Overdue, null, null, null, null, (int)Math.Clamp(page, 1, 10_000), PayersPerPage, cancellationToken)).Value;
        if (listed.Total > 0 && listed.Items.Count == 0)
        {
            listed = (await debts.ListAsync(
                PayersShown.Overdue, null, null, null, null, BotRows.Page(page, listed.Total, PayersPerPage), PayersPerPage, cancellationToken)).Value;
        }

        if (listed.Total == 0)
        {
            await chat.ShowAsync(text.Format("NobodyOverdue", building.Name), new ChoiceKeyboard([[back]]), cancellationToken);
            return;
        }

        var rows = new List<IReadOnlyList<Choice>>();
        rows.AddPages(text, listed.Page, listed.Total, PayersPerPage, p => BotData.Of(UnpaidPrefix, building.TenantId, p));
        rows.AddPage(site, building, "debts", text["OpenOnSite"]);
        rows.Add([back]);
        await chat.ShowAsync(
            text.Format("UnpaidTitle", building.Name, listed.Total, text.Rials(listed.TotalOverdue)) + "\n"
                + string.Join('\n', listed.Items.Select(b => text.Format("TotalLine", BotRows.Label(BotForms.NameOf(text, b.Payer)), text.Rials(b.Overdue)))),
            new ChoiceKeyboard(rows),
            cancellationToken);
    }

    /// <summary>The journal, the last posted first: a past manager reads the entries of their terms (R-0004 FR-4), and what the
    /// building still owes them.</summary>
    private async Task ShowJournalAsync(BotChat chat, BotVisit visit, long page, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var building = visit.Building;
        var isPast = visit.ActingRole == Role.PastManager;
        var listed = (await journal.ListAsync(new JournalFilter(null, null, null, null, null), null, null, (int)Math.Clamp(page, 1, 10_000), EntriesPerPage, cancellationToken)).Value;
        List<string> lines = [text.Format(isPast ? "JournalOfTermsTitle" : "JournalTitle", building.Name)];
        if (isPast)
        {
            lines.Add(text.Format("OwedToYou", text.Rials((await managers.ListAsync(cancellationToken)).Where(a => a.IsOwn).Sum(a => a.Owed))));
        }

        lines.Add("");
        lines.AddRange(listed.Total == 0 ? [text["NoEntries"]]
            : listed.Items.Select(e => text.Format(
                e.IsReversed ? "EntryLineReversed" : "EntryLine",
                BotText.Day(e.Date),
                text["EntryKind." + e.Kind],
                text.Rials(e.Amount),
                BotRows.Label(BotText.HideNumbers(e.Description))).TrimEnd(' ', ':')));
        var rows = new List<IReadOnlyList<Choice>>();
        rows.AddPages(text, listed.Page, listed.Total, EntriesPerPage, p => BotData.Of(JournalPrefix, building.TenantId, p));
        rows.AddPage(site, building, "journal", text["OpenOnSite"]);
        rows.Add([new Choice(text["Back"], BotResidents.BuildingOf(building.TenantId))]);
        await chat.ShowAsync(string.Join('\n', lines), new ChoiceKeyboard(rows), cancellationToken);
    }
}
