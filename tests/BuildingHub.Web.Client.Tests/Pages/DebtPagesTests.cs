using System.Net;
using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Web.Client.Components;
using BuildingHub.Web.Client.Features.Payments;
using Bunit;
using Microsoft.AspNetCore.Components;
using static BuildingHub.Web.Client.Tests.PaymentSamples;
using static BuildingHub.Web.Client.Tests.TreasurySamples;

namespace BuildingHub.Web.Client.Tests.Pages;

/// <summary>Debts, credit and the tenures to settle (R-0011, R-0002 FR-7; prototypes/m4/debts.html, tenure.html, settle.html,
/// to-settle.html). Synthetic data only.</summary>
public sealed class DebtPagesTests : FormTestContext
{
    private static readonly PayerAccount WithCredit = SaraAccount with
    {
        Balance = SaraAccount.Balance with { Credit = 500_000 },
        CreditByFund = [new(FundCode.ResidentOperating, 500_000)],
    };

    [Fact]
    [Trait("AC", "R-0011.AC-1")]
    public async Task The_manager_uses_the_credit_of_everybody_at_once()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithPayments().Json($"GET {CreditPath}/usable", new[] { new UsableCredit(Sara, 500_000, 500_000, 8_000_000, []) })
           .Json($"POST {CreditPath}/apply-all", new[] { Used });
        var page = Render<DebtsPage>();
        page.WaitForAssertion(() => Assert.Contains("500,000 rials could pay debts", page.Markup, StringComparison.Ordinal));
        var rows = page.FindAll("tbody tr").Select(r => r.TextContent).ToList();
        Assert.Contains("Payment waiting", rows[0], StringComparison.Ordinal);
        Assert.Contains("Former", rows[1], StringComparison.Ordinal);
        Assert.Contains("12,000,000 rials", page.Find(".sum").TextContent, StringComparison.Ordinal);
        Assert.Contains("sample-tower/claims/61", Links(page));

        await PressAsync(page, "Use their credit");
        await ClickAsync(page, "Use it");

        Assert.NotNull(Assert.Single(Api.Posts($"{CreditPath}/apply-all")).IdempotencyKey);
        Assert.Empty(page.FindAll("[role=dialog]"));
        Assert.Contains("500,000 rials of credit was used for debts. Payers: 1.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Debts_are_filtered_and_an_auditor_changes_nothing()
    {
        await SignInAsync(1, Role.Auditor);
        Api.WithPayments();
        var page = Render<DebtsPage>();
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("tbody tr").Count));
        Assert.DoesNotContain(Api.Requests, r => r.Path.Contains("usable", StringComparison.Ordinal));

        await ChooseAsync<PayersShown>(page, "Show", s => s == PayersShown.Deactivated);
        await TypeAsync(page, "Search by name or apartment", "Sara");
        Assert.Contains("show=Deactivated&search=Sara", Api.Requests[^1].Path, StringComparison.Ordinal);
        Assert.Contains("Deactivated (rials)", page.Markup, StringComparison.Ordinal);

        var payer = await OpenAsync(NimaAccount);
        foreach (var action in new[] { "Record payment", "Move the debt…", "Write off…", "Deactivate…" })
        {
            Assert.False(HasButton(payer, action), action);
        }
    }

    [Fact]
    [Trait("AC", "R-0011.AC-1")]
    public async Task Credit_pays_debts_of_its_payer_and_can_be_taken_back()
    {
        await SignInAsync(1, Role.Manager);
        var change = new CreditChange(CreditChangeKind.Application, 81, Day, -500_000, 0, null, [Azar], null, null, 92, false);
        var opening = new CreditChange(CreditChangeKind.Opening, null, Day, 500_000, 500_000, null, [], null, null, null, false);
        Api.WithPayments().WithPayer(WithCredit, change, opening)
           .Json($"GET {CreditPath}/usable", new[] { new UsableCredit(Sara, 500_000, 500_000, 8_000_000, [new(Azar, 500_000)]) })
           .Json($"POST {CreditPath}/apply", Used)
           .Json($"POST {CreditPath}/applications/81/reverse", Used with { Reversal = Reversal });
        var page = await OpenAsync(null);
        Assert.Contains("A payment of 5,000,000 rials of this payer is waiting.", page.Markup, StringComparison.Ordinal);
        Assert.False(HasButton(page, "Move the debt…"));

        await ClickAsync(page, "Use credit");
        await AmountAsync(page, "Amount (rials)", "600000");
        Assert.Contains("Only 500,000 rials can be used.", page.Markup, StringComparison.Ordinal);
        await ClickAsync(page, "Use it");
        Assert.Empty(Api.Posts($"{CreditPath}/apply"));
        await AmountAsync(page, "Amount (rials)", "400000");
        Assert.Contains(Api.Requests, r => r.Path.EndsWith("usable?tenureId=11&amount=400000", StringComparison.Ordinal));
        await ClickAsync(page, "Use it");
        Assert.Equal("{\"tenureId\":11,\"amount\":400000}", Assert.Single(Api.Posts($"{CreditPath}/apply")).Body);
        Assert.Contains("500,000 rials of credit was used.", page.Markup, StringComparison.Ordinal);

        Assert.Contains("sample-tower/credit/application/81", Links(page));
        await PressAsync(page, "Take back: Used for \u2068Costs of Azar\u2069");
        await TypeAreaAsync(page, "Reason", "Meant for repairs");
        await ClickAsync(page, "Take back");

        Assert.Contains("\"reason\":\"Meant for repairs\"", Assert.Single(Api.Posts($"{CreditPath}/applications/81/reverse")).Body, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("[role=dialog]"));
        Assert.Contains("It was taken back.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0011.AC-2")]
    public async Task Credit_is_paid_back_or_goes_to_another_apartment_of_the_same_people()
    {
        await SignInAsync(1, Role.Manager);
        var account = WithCredit with { CreditByFund = [new(FundCode.ResidentOperating, 300_000), new(FundCode.Reserve, 200_000)] };
        var other = Sara with { TenureId = 21, Apartment = "2", TenureKind = TenureKind.Ownership };
        Api.WithPayments().WithPayer(account)
           .Json($"POST {CreditPath}/refund", Used with { Kind = CreditUseKind.Refund, Amount = 200_000 })
           .Json($"GET {Debts}/11/transfer-targets", new[] { new PayerBalance(other, 0, 0, 0, 0) })
           .Json($"POST {CreditPath}/transfer", Used with { Kind = CreditUseKind.Transfer, Amount = 100_000, To = other });
        var page = await OpenAsync(null);

        await ClickAsync(page, "Pay back");
        Assert.Contains("still owes 8,500,000 rials", page.Markup, StringComparison.Ordinal);
        await ChooseAsync<FundCode>(page, "From fund", f => f == FundCode.Reserve);
        Assert.Contains("Credit: 200,000 rials", page.Markup, StringComparison.Ordinal);
        await ClickAsync(page, "Record");
        var refund = Assert.Single(Api.Posts($"{CreditPath}/refund")).Body;
        Assert.Contains("\"amount\":200000,\"paidFrom\":\"Bank\",\"fund\":\"Reserve\"", refund, StringComparison.Ordinal);

        await ClickAsync(page, "Transfer");
        await AmountAsync(page, "Amount (rials)", "100000");
        await TypeAsync(page, "Reason", "Asked by them");
        await ClickAsync(page, "Transfer");
        Assert.Contains("\"fromTenureId\":11,\"toTenureId\":21,\"amount\":100000,\"reason\":\"Asked by them\",\"fund\":\"ResidentOperating\"", Assert.Single(Api.Posts($"{CreditPath}/transfer")).Body, StringComparison.Ordinal);
        Assert.Contains("100,000 rials is now credit of apartment \u20682\u2069.", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/debts/21", Links(page));

        Api.Json($"GET {Debts}/11/transfer-targets", Array.Empty<PayerBalance>());
        await ClickAsync(page, "Transfer");
        Assert.Contains("There is nowhere to transfer to", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0011.AC-4")]
    [Trait("AC", "R-0002.AC-3")]
    public async Task Debts_of_a_resident_who_left_move_to_the_owner()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithPayments().Problem($"POST {Moves}", HttpStatusCode.Conflict, ErrorCodes.ClaimPending);
        var page = await OpenAsync(NimaAccount);
        Assert.Contains("Former resident", page.Find("h1").TextContent, StringComparison.Ordinal);
        Assert.Contains("The resident now is \u2068Zahra Sample\u2069", page.Markup, StringComparison.Ordinal);

        await ClickAsync(page, "Move the debt…");
        await TypeAreaAsync(page, "Reason", "Left without paying");
        await ClickAsync(page, "Move to the owner");
        Assert.Contains("Review it first", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/claims", Links(page));

        Api.Json($"POST {Moves}", MovedToOwner).Json($"GET {Moves}", new PagedList<DebtMoveDetails>([MovedToOwner], 1, 100, 1))
           .Json($"POST {Moves}/51/reverse", MovedToOwner with { Reversal = Reversal });
        await ClickAsync(page, "Move to the owner");
        Assert.Equal("{\"tenureId\":41,\"to\":\"Owner\",\"reason\":\"Left without paying\"}", Api.Posts(Moves).Last().Body);
        Assert.Contains("3,500,000 rials moved to \u2068Leila Sample\u2069", page.Markup, StringComparison.Ordinal);

        await PressAsync(page, page.FindAll("button").Select(b => b.GetAttribute("aria-label")).Single(l => l?.StartsWith("Take back: Debts moved", StringComparison.Ordinal) == true)!);
        await TypeAreaAsync(page, "Reason", "A mistake");
        await ClickAsync(page, "Take back");
        Assert.Single(Api.Posts($"{Moves}/51/reverse"));
    }

    [Fact]
    [Trait("AC", "R-0011.AC-6")]
    public async Task The_new_resident_is_asked_and_the_manager_records_the_answer_or_withdraws()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithPayments().Json($"POST {Moves}", Offered);
        var page = await OpenAsync(NimaAccount);
        await ClickAsync(page, "Move the debt…");
        await page.InvokeAsync(() => page.FindComponents<RadioField<MoveReceiver>>().Single().Instance.ValueChanged.InvokeAsync(MoveReceiver.Resident));
        await TypeAreaAsync(page, "Reason", "Agreed by phone");
        Api.Json($"GET {Moves}", new PagedList<DebtMoveDetails>([Offered], 1, 100, 1));
        await ClickAsync(page, "Ask the new resident");
        Assert.Contains("was offered to \u2068Zahra Sample\u2069", page.Markup, StringComparison.Ordinal);
        Assert.False(HasButton(page, "Move the debt…"));

        await PressAsync(page, "Record the answer");
        await ClickAsync(page, "Record");
        Assert.Contains("A note or a signed file is required.", page.Find(".dialog").TextContent + page.Find(".dialog").InnerHtml, StringComparison.Ordinal);
        Assert.Empty(Api.Posts($"{Moves}/51/answer"));
        await page.InvokeAsync(() => page.FindComponents<RadioField<bool?>>().Single().Instance.ValueChanged.InvokeAsync(false));
        await TypeAsync(page, "Note", "In person");
        Api.Json($"POST {Moves}/51/answer", MovedToOwner with { Status = DebtMoveStatus.Denied, Asked = Zahra });
        await ClickAsync(page, "Record");
        Assert.Equal("{\"accept\":false,\"note\":\"In person\",\"fileId\":null}", Assert.Single(Api.Posts($"{Moves}/51/answer")).Body);

        Api.Json($"POST {Moves}/51/withdraw", Offered with { Status = DebtMoveStatus.Withdrawn });
        await PressAsync(page, "Withdraw the offer");
        await TypeAreaAsync(page, "Reason", "Paid meanwhile");
        await ClickAsync(page, "Withdraw");
        Assert.Equal("{\"reason\":\"Paid meanwhile\"}", Assert.Single(Api.Posts($"{Moves}/51/withdraw")).Body);
    }

    [Fact]
    [Trait("AC", "R-0011.FR-7")]
    public async Task What_somebody_left_is_written_off_from_the_reserve()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithPayments().Problem($"POST {WriteOffs}", HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest, ("amount", ErrorCodes.BalanceTooLow));
        var page = await OpenAsync(NimaAccount);
        await ClickAsync(page, "Write off…");
        Assert.Contains("The reserve has only 0 rials", page.Markup, StringComparison.Ordinal);
        await TypeAreaAsync(page, "Reason", "Left the country");
        await AmountAsync(page, "Amount (rials)", "3500001");
        await ClickAsync(page, "Write off");
        Assert.Empty(Api.Posts(WriteOffs));
        await AmountAsync(page, "Amount (rials)", "2000000");
        await ClickAsync(page, "Write off");
        Assert.Contains("does not have this much", page.Markup, StringComparison.Ordinal);

        Api.Json($"POST {WriteOffs}", WrittenOff).Json($"GET {WriteOffs}", new PagedList<WriteOffDetails>([WrittenOff], 1, 100, 1));
        await ClickAsync(page, "Write off");
        Assert.Contains("\"tenureId\":41", Api.Posts(WriteOffs).Last().Body, StringComparison.Ordinal);
        Assert.Contains("2,000,000 rials was written off.", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Left the country", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/write-offs/31", Links(page));
    }

    [Fact]
    [Trait("AC", "R-0011.AC-8")]
    public async Task Only_an_old_debt_is_deactivated_and_made_effective_again()
    {
        await SignInAsync(1, Role.Manager);
        var off = NimaAccount with { Debts = [NimaAccount.Debts[0] with { Deactivation = new(Moment, "Sample User", "Not collectable") }, NimaAccount.Debts[1]] };
        Api.WithPayments().Json($"POST {Debts}/41/deactivate", off).Json($"POST {Debts}/41/reactivate", NimaAccount);
        var page = await OpenAsync(NimaAccount);
        Assert.Equal("Deactivate Opening debt", Assert.Single(page.FindAll(".debts button")).GetAttribute("aria-label"));

        await PressAsync(page, "Deactivate Opening debt");
        await TypeAreaAsync(page, "Reason", "Not collectable");
        Api.WithPayer(off);
        await ClickAsync(page, "Deactivate");
        Assert.Equal("{\"reason\":\"Not collectable\",\"chargeId\":null,\"openingDebtId\":7,\"moveId\":null}", Assert.Single(Api.Posts($"{Debts}/41/deactivate")).Body);
        Assert.Contains("Deactivated debts", page.Markup, StringComparison.Ordinal);

        await PressAsync(page, "Make Opening debt effective again");
        await TypeAreaAsync(page, "Reason", "They came back");
        await ClickAsync(page, "Make effective");
        Assert.Single(Api.Posts($"{Debts}/41/reactivate"));
    }

    [Fact]
    public async Task A_debt_moved_here_is_told_apart_from_the_payers_own()
    {
        await SignInAsync(1, Role.Manager);
        var moved = Debt(Azar with { MoveId = 51 }, 3_500_000, new(2024, 1, 1)) with { Origin = new(Day, null, null, new(2026, 12, 1)), Paid = 500_000 };
        Api.WithPayments().Json($"POST {Debts}/43/deactivate", NimaAccount)
           .WithPayer(new(new(Leila, 8_000_000, 0, 0, 0), [], [moved, AzarDebt]));
        var page = Render<PayerPage>(p => p.Add(x => x.TenureId, 43));
        page.WaitForAssertion(() => Assert.Contains("(moved here)", page.Markup, StringComparison.Ordinal));
        Assert.Contains("from the resident who left on", page.Markup, StringComparison.Ordinal);
        Assert.Contains("500,000 of 3,500,000 rials paid", page.Markup, StringComparison.Ordinal);

        await PressAsync(page, "Deactivate \u2068Costs of Azar\u2069 (moved here)");
        await TypeAreaAsync(page, "Reason", "Old");
        await ClickAsync(page, "Deactivate");

        Assert.Contains("\"chargeId\":201,\"openingDebtId\":null,\"moveId\":51", Assert.Single(Api.Posts($"{Debts}/43/deactivate")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0002.AC-3")]
    public async Task Who_left_and_is_not_settled_is_listed()
    {
        await SignInAsync(1, Role.Auditor);
        var kaveh = new PayerBalance(Nima with { TenureId = 44, Payers = ["Kaveh Sample"] }, 0, 0, 900_000, 0);
        Api.WithPayments().Json($"GET {Debts}", BalancesOf(NimaAccount.Balance, kaveh)).Json($"GET {Moves}", new PagedList<DebtMoveDetails>([Offered], 1, 200, 1));

        var page = Render<ToSettlePage>();

        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("tbody tr").Count));
        Assert.Contains(Api.Requests, r => r.Path.Contains("debts?show=Former", StringComparison.Ordinal));
        var rows = page.FindAll("tbody tr").Select(r => r.TextContent).ToList();
        Assert.Contains("Offered to the new resident, waiting", rows[0], StringComparison.Ordinal);
        Assert.Contains("Has credit", rows[1], StringComparison.Ordinal);
        Assert.Contains("900,000", rows[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_records_behind_journal_entries_have_pages()
    {
        await SignInAsync(1, Role.Auditor);
        Api.WithPayments()
           .Json($"GET {CreditPath}/refunds/82", Used with { Kind = CreditUseKind.Refund, Paid = [], PaidFrom = MoneyAccountKind.CashBox, File = TreasurySamples.File, Note = "Asked for it", Reversal = Reversal })
           .Json($"GET {WriteOffs}/31", WrittenOff)
           .Json($"GET {Moves}/51", MovedToOwner with { Asked = Zahra, Status = DebtMoveStatus.Denied, End = new(Moment, "Sample User", true, "In person", TreasurySamples.File) });

        var credit = Render<CreditUsePage>(p => p.Add(x => x.Kind, "refund").Add(x => x.Id, 82));
        credit.WaitForAssertion(() => Assert.Contains("Asked for it", credit.Markup, StringComparison.Ordinal));
        Assert.Contains("Cash box", credit.Markup, StringComparison.Ordinal);
        Assert.Contains("Taken back", credit.Find("h1").TextContent, StringComparison.Ordinal);
        Assert.Contains("sample-tower/journal/92", Links(credit));

        var writeOff = Render<WriteOffPage>(p => p.Add(x => x.Id, 31));
        writeOff.WaitForAssertion(() => Assert.Contains("Left the country", writeOff.Markup, StringComparison.Ordinal));
        Assert.Contains("sample-tower/debts/41", Links(writeOff));

        var move = Render<MovePage>(p => p.Add(x => x.Id, 51));
        move.WaitForAssertion(() => Assert.Contains("Not accepted; moved to the owner", move.Find("h1").TextContent, StringComparison.Ordinal));
        Assert.Contains("recorded by the manager", move.Markup, StringComparison.Ordinal);
        Assert.Contains("In person", move.Markup, StringComparison.Ordinal);
    }

    /// <summary>The page of a payer; null for the resident of apartment 1 as the test has set them up.</summary>
    private async Task<IRenderedComponent<PayerPage>> OpenAsync(PayerAccount? account)
    {
        var page = Render<PayerPage>(p => p.Add(x => x.TenureId, account?.Balance.Payer.TenureId ?? 11));
        await page.WaitForAssertionAsync(() => Assert.NotEmpty(page.FindAll(".debts")));
        return page;
    }

    private static string?[] Links(IRenderedComponent<IComponent> page) => [.. page.FindAll("a").Select(a => a.GetAttribute("href"))];
}
