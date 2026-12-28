using System.Net;
using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Web.Client.Components;
using BuildingHub.Web.Client.Features.Payments;
using BuildingHub.Web.Client.Features.People;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;
using static BuildingHub.Web.Client.Tests.PaymentSamples;
using static BuildingHub.Web.Client.Tests.TreasurySamples;

namespace BuildingHub.Web.Client.Tests.Pages;

/// <summary>What owners and residents see and send of their own (R-0010, R-0011 FR-8 and FR-9, R-0004 FR-5 and FR-10;
/// prototypes/m4/my-home.html, claim.html, my-claim.html, offer.html). Synthetic data only.</summary>
public sealed class OwnPaymentPagesTests : FormTestContext
{
    private static readonly DateOnly Start = new(2026, 3, 21);
    private static readonly PayerAccount ZahraAccount = new(new(Zahra, 0, 0, 0, 0), [], []);
    private static readonly PayerAccount LeilaAccount = new(new(Leila, 2_000_000, 0, 0, 0), [], [Debt(Dey, 2_000_000, new(2030, 1, 1))]);

    private async Task<IRenderedComponent<IComponent>> HomeAsync(params PayerAccount[] accounts)
    {
        await SignInAsync(21, Role.Resident);
        Api.WithOwn(accounts);
        return Home();
    }

    private IRenderedComponent<IComponent> Home()
    {
        var page = Render<MyHomePage>();
        page.WaitForAssertion(() => Assert.Contains("My details", page.Markup, StringComparison.Ordinal));
        return page;
    }

    private static string Text(IRenderedComponent<IComponent> page) => page.Find("h1").ParentElement!.TextContent;

    [Fact]
    [Trait("AC", "R-0010.NFR-1")]
    public async Task A_resident_sees_what_they_owe_and_the_way_to_tell_a_payment()
    {
        var page = await HomeAsync(SaraAccount);

        Assert.Contains("You owe8,500,000 rials", page.Find(".sum").TextContent, StringComparison.Ordinal);
        Assert.Contains("Overdue5,000,000 rials", page.Find(".sum").TextContent, StringComparison.Ordinal);
        Assert.Equal(["Costs of Azar", "Costs of Dey"], page.FindAll(".debts .head > span:first-child").Select(s => s.TextContent.Trim('\u2068', '\u2069', ' ', '\n').Split('\u2069')[0]));
        Assert.Equal("sample-tower/my-home/pay?tenure=11", Assert.Single(page.FindAll(".pay-row fluent-anchor-button")).GetAttribute("href"));
        Assert.DoesNotContain("Payments", Text(page), StringComparison.Ordinal);
        Assert.DoesNotContain("Nothing after", Text(page), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Payments_show_what_became_of_them_and_the_last_rejection_its_reason()
    {
        await SignInAsync(21, Role.Resident);
        Api.WithOwn(SaraAccount)
            .WithOwnClaims(OwnRejected with { Id = 63 }, OwnWaiting with { Id = 62, Amount = 700 }, OwnCorrected)
            .Json($"GET {OwnPath}/payments", new BuildingHub.Contracts.Common.PagedList<OwnPayment>(
                [OwnPaid with { ReversedOn = Day, ReversalReason = "Counted twice" }, OwnCorrected.Payment!], 1, 200, 2));

        var page = Home();

        // The payment that a claim became is not listed again.
        var rows = page.FindAll("table tbody tr").Select(r => r.TextContent).ToList();
        Assert.Equal(4, rows.Count);
        Assert.Single(rows, r => r.Contains("Waiting for the manager", StringComparison.Ordinal) && r.Contains("Oldest debts first", StringComparison.Ordinal));
        Assert.Single(rows, r => r.Contains("In the books", StringComparison.Ordinal) && r.Contains("Corrected", StringComparison.Ordinal) && r.Contains("4,800,000", StringComparison.Ordinal));
        Assert.Single(rows, r => r.Contains("Counted twice", StringComparison.Ordinal) && r.Contains("and credit", StringComparison.Ordinal));
        Assert.Contains("was rejected: Not in the bank", string.Join(' ', Text(page).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        Assert.Contains("700 rials is waiting for the manager", Text(page), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0004.AC-5")]
    public async Task An_owner_sees_what_the_residents_owe_and_not_themselves()
    {
        await SignInAsync(21, Role.Owner);
        var moved = Debt(Azar with { MoveId = 51 }, 2_000_000, new(2026, 12, 22)) with { IsOverdue = true, Origin = new(Day, null, null, Nima.To!.Value) };
        Api.WithOwn(LeilaAccount with { Debts = [moved, .. LeilaAccount.Debts] }, ZahraAccount)
            .Json($"GET {OwnPath}/other-side", new OtherSide[]
            {
                new(43, [new(TenureKind.Residency, Zahra.From, null, 700, 0, Day), new(TenureKind.Residency, Nima.From, Nima.To, 3_500_000, 3_500_000, Day)]),
                new(42, [new(TenureKind.Ownership, null, null, 2_000_000, 0, Day)]),
            });

        var page = Home();

        var row = Assert.Single(page.FindAll("table tbody tr")).TextContent;
        Assert.Contains("Resident until", row, StringComparison.Ordinal);
        Assert.Contains("3,500,000", row, StringComparison.Ordinal);
        Assert.DoesNotContain("Nima", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Moved to you on", Text(page), StringComparison.Ordinal);
        Assert.Contains("Their debts are not yours", Text(page), StringComparison.Ordinal);

        // With two tenures each has its own button.
        Assert.Equal(["I have paid · \u20684\u2069 · Owner", "I have paid · \u20684\u2069 · Resident"], page.FindAll(".pay-row fluent-anchor-button").Select(b => b.GetAttribute("aria-label")));
    }

    [Fact]
    [Trait("AC", "R-0004.AC-3")]
    public async Task A_former_resident_keeps_their_debts_and_credit()
    {
        var page = await HomeAsync(NimaAccount with { Balance = NimaAccount.Balance with { Credit = 300 } });

        Assert.Contains("Past", page.Find("h2").TextContent, StringComparison.Ordinal);
        Assert.Contains("except your own debts, payments and claims", Text(page), StringComparison.Ordinal);
        Assert.Contains("Your credit is 300 rials", Text(page), StringComparison.Ordinal);
        Assert.Single(page.FindAll(".pay-row"));
    }

    [Fact]
    [Trait("AC", "R-0032.AC-5")]
    public async Task An_opening_debt_is_shown_once_with_what_a_correction_changed()
    {
        await SignInAsync(21, Role.Resident);
        var opening = Debt(OldDebt, 2_500_000, Start.AddDays(-60)) with { Paid = 1_000_000 };
        var item = new OwnOpeningItem(11, 1, OwnOpeningKind.Debt, FundCode.ResidentOperating, 2_500_000, 1_000_000, Start.AddDays(-60), new(Start.AddDays(1), 3_000_000));
        Api.WithOwn(SaraAccount with { Debts = [opening] })
            .Json($"GET {InBuilding}ledger/opening-balances/own", new OwnOpeningBalances(Start, [item, item with { Fund = FundCode.Reserve, Amount = 0 }, item with { Kind = OwnOpeningKind.Credit, Amount = 700, Correction = null }]));

        var page = Home();

        var debt = Assert.Single(page.FindAll(".debts > li")).TextContent;
        Assert.Contains("1,500,000", debt, StringComparison.Ordinal);
        Assert.Contains("The manager corrected this amount on", debt, StringComparison.Ordinal);
        Assert.Contains("3,000,000", debt, StringComparison.Ordinal);
        Assert.Contains("talk to the building", debt, StringComparison.Ordinal);

        // A figure a correction took back, and what was paid in advance, are not debts.
        Assert.Equal(["Opening debt", "Opening prepayment"], page.FindAll(".own-opening h4").Select(h => h.TextContent));
    }

    [Fact]
    public async Task A_claim_is_sent_with_the_chosen_debts_once()
    {
        await SignInAsync(21, Role.Resident);
        var moved = Azar with { MoveId = 51 };
        Api.WithOwn(SaraAccount with { Debts = [AzarDebt with { Debt = moved }, DeyDebt] })
            .Json($"GET {OwnPath}/claim-form", new ClaimForm(new("بانک نمونه", "Sample Bank", ["Sample Tower"], "0100200604", null, "0000990100200601"), true));
        var page = Form("sample-tower/my-home/pay");
        Assert.Contains("0000 9901 0020 0601", page.Markup, StringComparison.Ordinal);
        Assert.Contains("0100200604", page.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("IBAN", page.Markup, StringComparison.Ordinal);

        await ClickAsync(page, "Send to the manager");
        Assert.Contains("Required.", page.Markup, StringComparison.Ordinal);

        await AmountAsync(page, "Amount you paid (rials)", "9000000");
        Assert.Contains("500,000 rials more than you owe", page.Markup, StringComparison.Ordinal);
        Assert.Contains("There is no receipt", page.Markup, StringComparison.Ordinal);
        // Under the buttons, where it cannot move them away from a click that ends the typing.
        Assert.True(page.Markup.IndexOf("There is no receipt", StringComparison.Ordinal) > page.Markup.IndexOf("Send to the manager", StringComparison.Ordinal));
        await PressAsync(page, "Overdue: 5,000,000 rials");
        await DateAsync(page, "Day of payment", new DateOnly(2099, 1, 1));
        await ClickAsync(page, "Send to the manager");
        Assert.Contains("This day has not come yet.", page.Markup, StringComparison.Ordinal);
        Assert.Empty(Api.Posts($"{OwnPath}/claims"));

        await DateAsync(page, "Day of payment", Day);
        await PressAsync(page, "Paste the bank’s message");
        await TypeAreaAsync(page, "The bank's message", "Transfer 5,000,000");
        Assert.DoesNotContain("There is no receipt", page.Markup, StringComparison.Ordinal);
        await PressAsync(page, "Choose the debts");
        await page.InvokeAsync(() => page.FindComponents<FluentCheckbox>()[0].Instance.ValueChanged.InvokeAsync(true));

        Api.Problem($"POST {OwnPath}/claims", HttpStatusCode.ServiceUnavailable, ErrorCodes.Unavailable);
        await ClickAsync(page, "Send to the manager");
        Api.Json($"POST {OwnPath}/claims", OwnWaiting);
        await ClickAsync(page, "Send to the manager");

        Assert.Contains("Your payment of 5,000,000 rials is waiting", page.Markup, StringComparison.Ordinal);
        var sent = Api.Posts($"{OwnPath}/claims").ToList();
        Assert.Equal(2, sent.Count);
        Assert.Equal(sent[0].IdempotencyKey, sent[1].IdempotencyKey);
        Assert.Contains("\"tenureId\":11,\"paidOn\":\"2026-12-01\",\"amount\":5000000", sent[1].Body, StringComparison.Ordinal);
        Assert.Contains("\"for\":[{\"chargeId\":201,\"openingDebtId\":null,\"moveId\":51}]", sent[1].Body, StringComparison.Ordinal);
        Assert.Contains("Transfer 5,000,000", sent[1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_debt_settled_meanwhile_leaves_the_choice()
    {
        await SignInAsync(21, Role.Resident);
        Api.WithOwn(SaraAccount);
        var page = Form("sample-tower/my-home/pay");
        await AmountAsync(page, "Amount you paid (rials)", "6000000");
        await PressAsync(page, "Choose the debts");
        await page.InvokeAsync(() => page.FindComponents<FluentCheckbox>()[0].Instance.ValueChanged.InvokeAsync(true));
        Assert.Contains("The other 1,000,000 rials pays your oldest debts", page.Markup, StringComparison.Ordinal);

        Api.Problem($"POST {OwnPath}/claims", HttpStatusCode.BadRequest, "validation.failed", ("for[0]", ErrorCodes.UnknownReference))
            .Json($"GET {OwnPath}", new[] { SaraAccount with { Debts = [DeyDebt] } });
        await ClickAsync(page, "Send to the manager");

        Assert.Contains("settled meanwhile", page.Markup, StringComparison.Ordinal);
        Assert.False(Assert.Single(page.FindComponents<FluentCheckbox>()).Instance.Value);
    }

    [Fact]
    public async Task With_several_tenures_the_payer_chooses_one()
    {
        await SignInAsync(21, Role.Owner);
        Api.WithOwn(SaraAccount, LeilaAccount, new PayerAccount(new(Nima, 0, 0, 0, 0), [], [])).Json($"POST {OwnPath}/claims", OwnWaiting);
        var page = Form("sample-tower/my-home/pay");
        Assert.Equal([0L, 11L, 43L], page.FindComponent<ChoiceField<long>>().Instance.Items);
        await AmountAsync(page, "Amount you paid (rials)", "100");
        await ClickAsync(page, "Send to the manager");
        Assert.Empty(Api.Posts($"{OwnPath}/claims"));

        await ChooseAsync<long>(page, "Apartment", t => t == 43);
        await ClickAsync(page, "Send to the manager");

        Assert.Contains("\"tenureId\":43", Assert.Single(Api.Posts($"{OwnPath}/claims")).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_claim_says_why_and_is_sent_again_from_what_was_written()
    {
        await SignInAsync(21, Role.Resident);
        Api.WithOwn(SaraAccount).WithOwnClaims(OwnRejected with { For = [Dey] });
        var page = Claim();
        Assert.Contains("Not in the bank", page.Find("fluent-message-bar").TextContent, StringComparison.Ordinal);
        Assert.False(HasButton(page, "Withdraw"));
        var again = page.FindAll("a").Single(a => a.TextContent == "Send again").GetAttribute("href")!;

        var form = Form(again);

        Assert.Equal(5_000_000, form.FindComponent<MoneyInput>().Instance.Value);
        Assert.Equal(Day, form.FindComponent<DateField>().Instance.Value);
        Assert.Equal([false, true], form.FindComponents<FluentCheckbox>().Select(c => c.Instance.Value));
    }

    [Fact]
    [Trait("AC", "R-0010.AC-1")]
    public async Task The_payer_sees_another_amount_and_a_reversal_with_their_reasons()
    {
        await SignInAsync(21, Role.Resident);
        Api.WithOwn(SaraAccount).WithOwnClaims(OwnCorrected);
        var page = Claim();
        Assert.Contains("Payment of 4,800,000 rials", page.Find("h1").TextContent, StringComparison.Ordinal);
        Assert.Contains("5,000,000 rials was sent; the manager approved 4,800,000 rials: The bank shows 4.8", string.Join(' ', page.Find("fluent-message-bar").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
        Assert.Contains("4,800,000", Assert.Single(page.FindAll("table tbody tr")).TextContent, StringComparison.Ordinal);

        Api.WithOwnClaims(OwnCorrected with { Payment = OwnCorrected.Payment! with { ReversedOn = Day, ReversalReason = "Returned" } });
        page = Claim();
        Assert.Contains("Returned", page.Find("fluent-message-bar").TextContent, StringComparison.Ordinal);
        Assert.Contains("are open again", page.Find("fluent-message-bar").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("table"));
    }

    [Fact]
    public async Task Only_the_sender_withdraws_and_a_faster_manager_wins()
    {
        await SignInAsync(21, Role.Resident);
        Api.WithOwn(SaraAccount).WithOwnClaims(OwnWaiting with { CanWithdraw = false, History = [new(ClaimEventKind.Sent, Moment, ClaimActor.Payer, null, 5_000_000, null)] });
        var page = Claim();
        Assert.False(HasButton(page, "Withdraw"));
        Assert.Contains("Only the person who sent it", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Another payer", page.Markup, StringComparison.Ordinal);

        Api.WithOwnClaims(OwnWaiting).Problem($"POST {OwnPath}/claims/61/withdraw", HttpStatusCode.Conflict, ErrorCodes.PaymentClaimAlreadyReviewed);
        page = Claim();
        await ClickAsync(page, "Withdraw");
        await ClickAsync(page, "Withdraw");
        Assert.Contains("approved, rejected or withdrawn already", page.Find("[role=dialog]").TextContent, StringComparison.Ordinal);
        Api.WithOwnClaims(OwnCorrected);
        await ClickAsync(page, "Cancel");
        page.WaitForAssertion(() => Assert.Contains("In the books", page.Find("h1").TextContent, StringComparison.Ordinal));

        Api.WithOwnClaims(OwnWaiting).Json($"POST {OwnPath}/claims/61/withdraw", OwnWaiting with { Status = ClaimStatus.Withdrawn, CanWithdraw = false });
        page = Claim();
        await ClickAsync(page, "Withdraw");
        await ClickAsync(page, "Withdraw");
        Assert.Contains("Withdrawn", page.Find("h1").TextContent, StringComparison.Ordinal);
        Assert.Empty(page.FindAll("[role=dialog]"));
    }

    [Theory]
    [Trait("AC", "R-0011.AC-6")]
    [InlineData(true, "I accept this debt", "Yes, I accept", "2,000,000 rials was added to your debts")]
    [InlineData(false, "I do not accept it", "I do not accept it", "Nothing was added to your debts")]
    public async Task The_new_resident_answers_an_offer(bool accept, string ask, string confirm, string done)
    {
        await SignInAsync(21, Role.Resident);
        Api.WithOwn(ZahraAccount).Json($"GET {OwnPath}/offers", new[] { Offer });
        var home = Home();
        Assert.Contains("take over a debt of 2,000,000 rials from the former resident of apartment 4", home.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/my-home/offers/51", home.Markup, StringComparison.Ordinal);

        var page = OfferPage();
        Assert.Contains("Costs of Azar", page.Markup, StringComparison.Ordinal);
        Api.Problem($"POST {OwnPath}/offers/51/answer", HttpStatusCode.Conflict, ErrorCodes.ClaimPending);
        await ClickAsync(page, ask);
        await ClickAsync(page, confirm);
        Assert.Contains("still checking a payment", page.Find("[role=dialog]").TextContent, StringComparison.Ordinal);

        Api.Json($"POST {OwnPath}/offers/51/answer", new OwnDebtOfferAnswer(51, accept, accept ? 2_000_000 : 0));
        await ClickAsync(page, confirm);

        Assert.Contains(done, page.Markup, StringComparison.Ordinal);
        Assert.Equal(accept ? "{\"accept\":true}" : "{\"accept\":false}", Api.Posts($"{OwnPath}/offers/51/answer").Last().Body);
        Assert.False(HasButton(page, "I accept this debt"));
    }

    [Fact]
    public async Task An_offer_that_was_withdrawn_says_so()
    {
        await SignInAsync(21, Role.Resident);
        Api.WithOwn(ZahraAccount).Json($"GET {OwnPath}/offers", new[] { Offer }).Problem($"POST {OwnPath}/offers/51/answer", HttpStatusCode.Conflict, ErrorCodes.DebtMoveAnswered);
        var page = OfferPage();
        await ClickAsync(page, "I accept this debt");
        await ClickAsync(page, "Yes, I accept");
        Api.Json($"GET {OwnPath}/offers", Array.Empty<OwnDebtOffer>());

        await ClickAsync(page, "Cancel");

        page.WaitForAssertion(() => Assert.Contains("no longer waiting", page.Markup, StringComparison.Ordinal));
        Assert.False(HasButton(page, "I accept this debt"));
    }

    private IRenderedComponent<IComponent> Form(string address)
    {
        Open(address);
        var page = Render<SendClaimPage>();
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Send to the manager")));
        return page;
    }

    private IRenderedComponent<IComponent> Claim()
    {
        var page = Render<OwnClaimPage>(p => p.Add(c => c.Id, 61));
        page.WaitForAssertion(() => Assert.Contains("Payment of", page.Find("h1").TextContent, StringComparison.Ordinal));
        return page;
    }

    private IRenderedComponent<IComponent> OfferPage()
    {
        var page = Render<DebtOfferPage>(p => p.Add(o => o.Id, 51));
        page.WaitForAssertion(() => Assert.True(HasButton(page, "I accept this debt")));
        return page;
    }
}
