using System.Net;
using BuildingHub.Contracts.Access;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Web.Client.Components;
using BuildingHub.Web.Client.Features.Payments;
using BuildingHub.Web.Client.Layout;
using BuildingHub.Web.Client.Session;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using static BuildingHub.Web.Client.Tests.PaymentSamples;
using static BuildingHub.Web.Client.Tests.TreasurySamples;

namespace BuildingHub.Web.Client.Tests.Pages;

/// <summary>Claims and payments as the manager works with them (R-0010, R-0011 FR-1; prototypes/m4/claims.html,
/// claim-review.html, record-payment.html, payments.html, payment.html). Synthetic data only.</summary>
public sealed class PaymentPagesTests : FormTestContext
{
    [Fact]
    [Trait("AC", "R-0010.AC-3")]
    public async Task Claims_that_wait_come_first_and_the_oldest_on_top()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithPayments().Json($"GET {Claims}", ClaimsOf(Waiting with { IsOwn = true, HasReceipt = false }));

        var page = Render<ClaimsPage>();

        page.WaitForAssertion(() => Assert.Single(page.FindAll("tbody tr")));
        Assert.Contains("status=Submitted&sort=changedAt&dir=asc", Api.Requests[^1].Path, StringComparison.Ordinal);
        var row = page.Find("tbody tr").TextContent;
        Assert.Contains("Sara Sample", row, StringComparison.Ordinal);
        Assert.Contains("Manager's own", row, StringComparison.Ordinal);
        Assert.Contains("No receipt", row, StringComparison.Ordinal);
        Assert.Equal("sample-tower/claims/61", page.Find("tbody a").GetAttribute("href"));
        Assert.True(HasButton(page, "Waiting (1)"));

        Api.Json($"GET {Claims}", ClaimsOf(Waiting with { Status = ClaimStatus.Approved, ApprovedAmount = 4_800_000, IsReversed = true }));
        await PressAsync(page, "All");
        page.WaitForAssertion(() => Assert.Contains("Corrected", page.Find("tbody tr").TextContent, StringComparison.Ordinal));
        Assert.Contains("Reversed", page.Find("tbody tr").TextContent, StringComparison.Ordinal);
        await ChooseAsync<string>(page, "Status", s => s == "Rejected");
        Assert.Contains("status=Rejected&sort=changedAt&dir=desc", Api.Requests[^1].Path, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0010.AC-1")]
    public async Task The_manager_approves_a_claim_and_goes_to_the_next()
    {
        await SignInAsync(1, Role.Manager);
        var page = await OpenClaimAsync(WaitingDetails);
        Assert.Contains("778102", page.Markup, StringComparison.Ordinal);
        Assert.Equal("5,000,000", page.FindAll("table tbody tr")[0].QuerySelectorAll("td")[3].TextContent);
        Assert.DoesNotContain(page.FindComponents<TextField>(), f => f.Instance.Label == "Reason");

        Api.Json($"POST {Claims}/61/approve", Reviewed(ClaimStatus.Approved, 5_000_000))
           .Json($"GET {Claims}", new ClaimList([Waiting with { Id = 62 }], 1, 1, 3, 9));
        await ClickAsync(page, "Approve");

        var post = Assert.Single(Api.Posts($"{Claims}/61/approve"));
        Assert.NotNull(post.IdempotencyKey);
        Assert.Equal("{\"amount\":null,\"reason\":null,\"receivedIn\":\"Bank\",\"split\":null,\"note\":null,\"entryDate\":null}", post.Body);
        page.WaitForAssertion(() => Assert.Contains("Next one waiting", page.Markup, StringComparison.Ordinal));
        Assert.Contains("sample-tower/claims/62", Links(page));
        Assert.Contains("sample-tower/payments/71", Links(page));
        Assert.Contains("2 more", page.Markup, StringComparison.Ordinal);
        Assert.False(HasButton(page, "Approve"));
        Assert.Equal(3, Services.GetRequiredService<WaitingClaims>().Count);
    }

    [Fact]
    [Trait("AC", "R-0010.AC-4")]
    public async Task Another_amount_needs_a_reason_the_payer_sees()
    {
        await SignInAsync(1, Role.Manager);
        var page = await OpenClaimAsync(WaitingDetails with { Claim = Waiting with { Method = PaymentMethod.Cash } });
        await AmountAsync(page, "Amount received (rials)", "4800000");

        Assert.Equal("4,800,000", page.FindAll("table tbody tr")[0].QuerySelectorAll("td")[3].TextContent);
        await ClickAsync(page, "Approve with this amount");
        Assert.Empty(Api.Posts($"{Claims}/61/approve"));
        Assert.Contains("Write why", page.Markup, StringComparison.Ordinal);

        Api.Json($"POST {Claims}/61/approve", Reviewed(ClaimStatus.Approved, 4_800_000));
        await TypeAsync(page, "Reason", "The bank shows less");
        await ClickAsync(page, "Approve with this amount");

        Assert.Contains("\"amount\":4800000,\"reason\":\"The bank shows less\",\"receivedIn\":\"CashBox\"", Assert.Single(Api.Posts($"{Claims}/61/approve")).Body, StringComparison.Ordinal);
        Assert.Contains("Approved with 4,800,000 rials. The payer sees", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0010.AC-2")]
    public async Task The_manager_splits_a_payment_between_debts()
    {
        await SignInAsync(1, Role.Manager);
        var page = await OpenClaimAsync(WaitingDetails with { For = [Dey] });
        Assert.Equal(["Costs of Dey", "Costs of Azar"], page.FindAll("table tbody tr:not(.total) td:first-child").Select(c => c.TextContent.Trim('\u2068', '\u2069')));

        await PressAsync(page, "Split it myself");
        await AmountAsync(page, "\u2068Costs of Azar\u2069, this payment", "2500000");
        Assert.Contains("which is 1,000,000 rials more", page.Markup, StringComparison.Ordinal);
        await ClickAsync(page, "Approve");
        Assert.Empty(Api.Posts($"{Claims}/61/approve"));

        await AmountAsync(page, "\u2068Costs of Dey\u2069, this payment", "2000000");
        Assert.Contains("The remaining 500,000 rials becomes credit", page.Markup, StringComparison.Ordinal);
        Api.Json($"POST {Claims}/61/approve", Reviewed(ClaimStatus.Approved, 5_000_000));
        await ClickAsync(page, "Approve");

        Assert.Contains(
            "\"split\":[{\"amount\":2000000,\"chargeId\":202,\"openingDebtId\":null,\"moveId\":null},{\"amount\":2500000,\"chargeId\":201,\"openingDebtId\":null,\"moveId\":null}]",
            Assert.Single(Api.Posts($"{Claims}/61/approve")).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_claim_that_may_be_sent_twice_leads_to_the_other_one()
    {
        await SignInAsync(1, Role.Manager);
        var page = await OpenClaimAsync(WaitingDetails with
        {
            Claim = Waiting with { IsOwn = true },
            Similar = [new(60, null, Day, 5_000_000, "778102"), new(null, 70, Day, 5_000_000, null)],
        });

        Assert.Contains("with reference \u2068778102\u2069", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/claims/60", Links(page));
        Assert.Contains("sample-tower/payments/70", Links(page));
        Assert.Contains("for your own apartment", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejection_has_a_reason_and_records_nothing()
    {
        await SignInAsync(1, Role.Manager);
        var page = await OpenClaimAsync(WaitingDetails);
        await ClickAsync(page, "Reject…");
        await ClickAsync(page, "Reject");
        Assert.Empty(Api.Posts($"{Claims}/61/reject"));

        Api.Json($"POST {Claims}/61/reject", Reviewed(ClaimStatus.Rejected, null));
        await TypeAreaAsync(page, "Reason", "Not in the bank");
        await ClickAsync(page, "Reject");

        Assert.Equal("{\"reason\":\"Not in the bank\"}", Assert.Single(Api.Posts($"{Claims}/61/reject")).Body);
        Assert.Empty(page.FindAll("[role=dialog]"));
        Assert.Contains("Rejected. The payer sees your reason.", page.Markup, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0010.AC-5")]
    public async Task A_claim_reviewed_in_another_window_shows_the_result()
    {
        await SignInAsync(1, Role.Manager);
        var page = await OpenClaimAsync(WaitingDetails);
        Api.Problem($"POST {Claims}/61/approve", HttpStatusCode.Conflict, ErrorCodes.PaymentClaimAlreadyReviewed)
           .Json($"GET {Claims}/61", Reviewed(ClaimStatus.Approved, 5_000_000));
        await ClickAsync(page, "Approve");
        Assert.Contains("already", page.Find("[role=alert]").TextContent, StringComparison.Ordinal);

        await PressAsync(page, "See the result");

        page.WaitForAssertion(() => Assert.Contains("Payment of 5,000,000 rials", page.Find("h1").TextContent, StringComparison.Ordinal));
        Assert.False(HasButton(page, "Approve"));
    }

    [Fact]
    public async Task The_day_of_the_entry_is_asked_only_when_the_year_is_closed()
    {
        await SignInAsync(1, Role.Manager);
        var page = await OpenClaimAsync(WaitingDetails);
        Assert.DoesNotContain(page.FindComponents<DateField>(), f => f.Instance.Label == "Day of the journal entry");
        Api.Problem($"POST {Claims}/61/approve", HttpStatusCode.Conflict, ErrorCodes.PeriodClosed);
        await ClickAsync(page, "Approve");
        Assert.Empty(page.FindAll("[role=alert]"));

        Api.Json($"POST {Claims}/61/approve", Reviewed(ClaimStatus.Approved, 5_000_000));
        await ClickAsync(page, "Approve");
        Assert.Single(Api.Posts($"{Claims}/61/approve"));
        await DateAsync(page, "Day of the journal entry", new(2027, 4, 4));
        await ClickAsync(page, "Approve");

        Assert.Contains("\"entryDate\":\"2027-04-04\"", Api.Posts($"{Claims}/61/approve").Last().Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Role.Auditor)]
    [InlineData(Role.Administrator)]
    public async Task Others_read_claims_and_payments_without_changing_them(Role role)
    {
        await SignInAsync(1, role);
        var claim = await OpenClaimAsync(WaitingDetails with { Claim = Waiting with { IsOwn = true } });
        Assert.False(HasButton(claim, "Approve"));
        Assert.False(HasButton(claim, "Reject…"));
        Assert.Contains("Manager's own", claim.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("your own apartment", claim.Markup, StringComparison.Ordinal);

        var payment = Render<PaymentPage>(p => p.Add(x => x.Id, 71));
        payment.WaitForAssertion(() => Assert.Contains("What it paid", payment.Markup, StringComparison.Ordinal));
        Assert.False(HasButton(payment, "Reverse payment"));
        Assert.False(HasButton(Render<PaymentsPage>(), "Record payment"));
    }

    [Fact]
    [Trait("AC", "R-0011.AC-1")]
    public async Task The_manager_records_money_they_have_seen()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithPayments().Json($"POST {PaymentsPath}", PaidDetails with { Payment = Paid with { ReceivedIn = MoneyAccountKind.CashBox } });
        Open("sample-tower/payments/new?tenure=11");
        var page = Render<RecordPaymentPage>();
        page.WaitForAssertion(() => Assert.Contains("Owes 8,500,000 rials, of which 5,000,000 rials is overdue.", page.Markup, StringComparison.Ordinal));

        // Who left and is settled is not offered; who left and still owes is.
        var payers = page.FindComponents<ChoiceField<long>>().Single(f => f.Instance.Label == "Payer").Instance;
        Assert.Equal([0, 11, 41, 42], payers.Items);
        Assert.Contains("left on", payers.Text(41), StringComparison.Ordinal);

        await AmountAsync(page, "Amount (rials)", "9000000");
        Assert.Contains("The remaining 500,000 rials becomes credit", page.Markup, StringComparison.Ordinal);
        await page.InvokeAsync(() => page.FindComponents<RadioField<PaymentMethod>>().Single().Instance.ValueChanged.InvokeAsync(PaymentMethod.Cash));
        await ClickAsync(page, "Record payment");

        var post = Assert.Single(Api.Posts(PaymentsPath));
        Assert.NotNull(post.IdempotencyKey);
        Assert.Contains("\"tenureId\":11", post.Body, StringComparison.Ordinal);
        Assert.Contains("\"amount\":9000000,\"method\":\"Cash\",\"receivedIn\":\"CashBox\",\"split\":null", post.Body, StringComparison.Ordinal);
        page.WaitForAssertion(() => Assert.Contains("was recorded in the cash box", page.Markup, StringComparison.Ordinal));
        Assert.Contains("They still owe 8,500,000 rials.", page.Markup, StringComparison.Ordinal);

        await ClickAsync(page, "Record another");
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Record payment")));
    }

    [Fact]
    [Trait("AC", "R-0010.FR-2")]
    public async Task Money_the_manager_has_not_seen_waits_among_the_claims()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithPayments().Json($"POST {Claims}", WaitingDetails);
        var page = Render<RecordPaymentPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindComponents<MoneyInput>()));
        await ClickAsync(page, "Record payment");
        Assert.Contains("Required", page.Markup, StringComparison.OrdinalIgnoreCase);

        await ChooseAsync<long>(page, "Payer", id => id == 11);
        await AmountAsync(page, "Amount (rials)", "5000000");
        await DateAsync(page, "Day of payment", new(2026, 3, 1));
        Assert.Contains("The books started on", page.Markup, StringComparison.Ordinal);
        await page.InvokeAsync(() => page.FindComponents<RadioField<bool>>().Single().Instance.ValueChanged.InvokeAsync(false));
        await ClickAsync(page, "Keep for checking");
        Assert.Empty(Api.Posts(Claims));
        await DateAsync(page, "Day of payment", Day);
        await ClickAsync(page, "Keep for checking");

        Assert.Contains("\"tenureId\":11,\"paidOn\":\"2026-12-01\",\"amount\":5000000", Assert.Single(Api.Posts(Claims)).Body, StringComparison.Ordinal);
        Assert.Contains("The debts have not changed.", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/claims/61", page.FindAll("fluent-anchor-button").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public async Task Payments_are_filtered_and_the_total_leaves_out_reversed_ones()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithPayments().Json($"GET {PaymentsPath}", new PaymentList([Paid, Paid with { Id = 72, IsReversed = true, For = [], Credit = 6_000_000 }], 1, 50, 2, 6_000_000));
        var page = Render<PaymentsPage>();
        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("tbody tr").Count));
        var rows = page.FindAll("tbody tr").Select(r => r.TextContent).ToList();
        Assert.Contains("and credit", rows[0], StringComparison.Ordinal);
        Assert.Contains("Reversed", rows[1], StringComparison.Ordinal);
        Assert.Contains("6,000,000", rows[2], StringComparison.Ordinal);

        await ChooseAsync<string>(page, "Into", i => i == "CashBox");
        await ChooseAsync<long>(page, "Apartment", a => a == 1);

        Assert.Contains("apartmentId=1&receivedIn=CashBox", Api.Requests[^1].Path, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("AC", "R-0010.AC-6")]
    public async Task A_payment_is_reversed_unless_its_credit_was_used()
    {
        await SignInAsync(1, Role.Manager);
        Api.WithPayments().Problem($"POST {PaymentsPath}/71/reverse", HttpStatusCode.Conflict, ErrorCodes.CreditUsed);
        var page = Render<PaymentPage>(p => p.Add(x => x.Id, 71));
        page.WaitForAssertion(() => Assert.Contains("Costs of Azar", page.Markup, StringComparison.Ordinal));
        Assert.Contains("Credit · Resident operating fund", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/claims/61", Links(page));
        Assert.Contains("sample-tower/journal/91", Links(page));

        await ClickAsync(page, "Reverse payment");
        await TypeAreaAsync(page, "Reason", "Wrong building");
        await ClickAsync(page, "Reverse");
        Assert.Contains("Go to the credit of this payer", page.Markup, StringComparison.Ordinal);

        Api.Json($"POST {PaymentsPath}/71/reverse", PaidDetails with { Payment = Paid with { IsReversed = true }, Reversal = Reversal, ReversedBy = "Sample User" });
        await ClickAsync(page, "Reverse");

        Assert.Empty(page.FindAll("[role=dialog]"));
        Assert.Contains("open again", page.Markup, StringComparison.Ordinal);
        Assert.Contains("sample-tower/journal/95", Links(page));
        Assert.False(HasButton(page, "Reverse payment"));
    }

    [Theory]
    [Trait("AC", "R-0010.FR-3")]
    [InlineData(Role.Manager, true)]
    [InlineData(Role.Auditor, true)]
    [InlineData(Role.Owner, false)]
    [InlineData(Role.PastManager, false)]
    public async Task The_menu_shows_how_many_claims_wait(Role role, bool shown)
    {
        await SignInAsync(1, role);
        Api.Json($"GET {Claims}", new ClaimList([], 1, 1, 3, 0));

        var menu = Render<NavMenu>();

        if (shown)
        {
            menu.WaitForAssertion(() => Assert.Contains("3 waiting", menu.Find("a[href='sample-tower/claims']").TextContent, StringComparison.Ordinal));
        }
        else
        {
            Assert.Empty(menu.FindAll("a[href='sample-tower/claims']"));
            Assert.DoesNotContain(Api.Requests, r => r.Path.StartsWith(Claims, StringComparison.Ordinal));
        }
    }

    private async Task<IRenderedComponent<ClaimPage>> OpenClaimAsync(ClaimDetails claim)
    {
        Api.WithPayments().Json($"GET {Claims}/61", claim);
        var page = Render<ClaimPage>(p => p.Add(c => c.Id, 61));
        await page.WaitForAssertionAsync(() => Assert.Contains("History", page.Markup, StringComparison.Ordinal));
        return page;
    }

    private static string?[] Links(IRenderedComponent<IComponent> page) => [.. page.FindAll("a").Select(a => a.GetAttribute("href"))];

    private static ClaimDetails Reviewed(ClaimStatus status, long? approved) => WaitingDetails with
    {
        Claim = Waiting with { Status = status, ApprovedAmount = approved, PaymentId = approved is null ? null : 71 },
    };
}
