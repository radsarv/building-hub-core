using System.Data.Common;
using System.Net;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Rules;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Integration.Tests.Infrastructure;
using BuildingHub.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Payments;

/// <summary>Claims, from what a payer sends to the payment it becomes (R-0010). Runs on both engines. Synthetic data
/// only.</summary>
public sealed class ClaimTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly DateOnly LastOfFarvardin = new(2026, 4, 20);
    private static readonly DateOnly LastOfOrdibehesht = new(2026, 5, 21);

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private ApiClient _payer = null!;
    private Home _home = null!;

    /// <summary>The contact of a residency in apartment 1.</summary>
    private long _tenure;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync(database);
        _manager = await ManagerAsync(_host);
        _home = await HomeAsync(_manager, "1", lived: false);
        var person = await PersonAsync(_manager, "Sample Resident", "09120000601");
        _tenure = await TenureAsync(_manager, Residency(_home.Id, First1403, null, person));
        await _manager.PostOkAsync<HeadcountItem>(PeopleRoot + "/headcounts", new CreateHeadcountRequest(_home.Id, First1403, null, 1));
        _payer = await PayerAsync(_host, person, "09120000601");
    }

    public async ValueTask DisposeAsync()
    {
        _payer.Dispose();
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("AC", "R-0010.AC-1")]
    [Trait("AC", "R-0010.AC-2")]
    public async Task A_claim_is_approved_with_another_amount_and_both_amounts_stay()
    {
        await TwoMonthsAsync(3_000_000);
        var receipt = await _payer.UploadOkAsync(SampleImages.Pdf(), "receipt.pdf");
        var sent = await SendAsync(Paid(_tenure, 5_000_000) with { Reference = " ۷۷۸ ", ReceiptText = "Transfer 5,000,000", ReceiptFileId = receipt.Id });
        Assert.Equal((ClaimStatus.Submitted, 5_000_000, "778", "Transfer 5,000,000", "receipt.pdf", true), (sent.Status, sent.Amount, sent.Reference, sent.ReceiptText, sent.Receipt?.Name, sent.CanWithdraw));
        Assert.Equal((ClaimEventKind.Sent, ClaimActor.You, null, 5_000_000), Event(Assert.Single(sent.History)));
        Assert.Equal(6_000_000, (await OwnAccountAsync()).Balance.Owed);

        await AssertFieldsAsync(await PostAsync($"{Claims}/{sent.Id}/approve", new ApproveClaimRequest(4_800_000)), "reason: validation.required");
        await AssertFieldsAsync(await PostAsync($"{Claims}/{sent.Id}/approve", new ApproveClaimRequest(Reason: "x")), "reason: validation.not_applicable");
        var approved = await ApproveAsync(sent.Id, new ApproveClaimRequest(4_800_000, "bank shows 4.8M"));

        Assert.Equal((ClaimStatus.Approved, 5_000_000, 4_800_000, true, false), (approved.Claim.Status, approved.Claim.Amount, approved.Claim.ApprovedAmount, approved.Claim.HasReceipt, approved.CanWithdraw));
        Assert.Equal([(ClaimEventKind.Sent, 5_000_000L, null), (ClaimEventKind.Approved, 4_800_000L, "bank shows 4.8M")], approved.History.Select(h => (h.Kind, h.Amount!.Value, h.Reason)));
        Assert.All(approved.History, h => Assert.False(string.IsNullOrEmpty(h.Name)));
        var payment = await _manager.GetOkAsync<PaymentDetails>($"{PaymentsPath}/{approved.Claim.PaymentId}");
        Assert.Equal((4_800_000, sent.Id, "778", "receipt.pdf", MoneyAccountKind.Bank), (payment.Payment.Amount, payment.ClaimId, payment.Reference, payment.Receipt?.Name, payment.Payment.ReceivedIn));
        Assert.Equal([("Farvardin", 3_000_000), ("Ordibehesht", 1_800_000)], payment.Paid.Select(p => (p.Debt.Name, p.Amount)));
        Assert.Equal([("1100", FundCode.ResidentOperating, 4_800_000, 0), ("1200", FundCode.ResidentOperating, 0, 4_800_000)], await LinesAsync(_manager, payment.Payment.JournalEntryId));

        var own = await _payer.GetOkAsync<OwnClaim>($"{Own}/claims/{sent.Id}");
        Assert.Equal((ClaimStatus.Approved, 5_000_000, 4_800_000, false), (own.Status, own.Amount, own.Payment?.Amount, own.CanWithdraw));
        Assert.Equal([("Farvardin", 3_000_000), ("Ordibehesht", 1_800_000)], own.Payment!.Paid.Select(p => (p.Debt.Name, p.Amount)));
        Assert.Equal((ClaimEventKind.Approved, ClaimActor.Manager, null, 4_800_000), Event(own.History[1]));
        Assert.Equal("bank shows 4.8M", own.History[1].Reason);
        Assert.Equal(1_200_000, (await OwnAccountAsync()).Balance.Owed);
        Assert.True(await AuditedAsync(_host, "payments.claim_sent", "Resident"));
        Assert.True(await AuditedAsync(_host, "payments.claim_approved"));
        Assert.True(await AuditedAsync(_host, "payments.payment_recorded"));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    [Trait("AC", "R-0010.AC-3")]
    public async Task A_claim_pays_the_debts_it_is_meant_for_first_unless_the_manager_splits_it()
    {
        var (first, second) = await TwoMonthsAsync(1_000);
        await AssertFieldsAsync(
            await _payer.PostAsync(Own + "/claims", Paid(_tenure, 5, new(second), new(second), new(), new(0), new(second, 1)), idempotencyKey: Guid.NewGuid()),
            "for[1]: validation.duplicate", "for[2]: validation.unknown_reference", "for[3]: validation.unknown_reference", "for[4]: validation.unknown_reference");

        var meant = await SendAsync(Paid(_tenure, 1_200, new ClaimedDebt(second)));
        Assert.Equal([new DebtReference(second, null, "Ordibehesht")], meant.For);
        await ApproveAsync(meant.Id);
        Assert.Equal([200, 1_000], (await OwnAccountAsync()).Debts.Select(d => d.Paid));

        // What is not named in a split becomes credit, and so does what is left at the end.
        var split = await ApproveAsync((await SendAsync(Paid(_tenure, 500))).Id, new ApproveClaimRequest(ReceivedIn: MoneyAccountKind.CashBox, Split: [new(300, first)], Note: "In cash"));
        var payment = await _manager.GetOkAsync<PaymentDetails>($"{PaymentsPath}/{split.Claim.PaymentId}");
        Assert.Equal((200, MoneyAccountKind.CashBox, "In cash"), (payment.Payment.Credit, payment.Payment.ReceivedIn, payment.Note));
        await ApproveAsync((await SendAsync(Paid(_tenure, 1_000))).Id);

        var account = await OwnAccountAsync();
        Assert.Equal((0, 700), (account.Balance.Owed, account.Balance.Credit));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    [Trait("AC", "R-0010.AC-4")]
    public async Task Two_reviews_at_once_end_a_claim_once()
    {
        await TwoMonthsAsync(1_000);
        var claim = (await SendAsync(Paid(_tenure, 500))).Id;

        await OneOfAsync(PostAsync($"{Claims}/{claim}/approve", new ApproveClaimRequest()), PostAsync($"{Claims}/{claim}/approve", new ApproveClaimRequest()));

        Assert.Equal(1, (await _manager.GetOkAsync<PaymentList>(PaymentsPath)).Total);
        Assert.Equal(1_500, (await OwnAccountAsync()).Balance.Owed);

        // The payer withdraws while the manager approves.
        var other = (await SendAsync(Paid(_tenure, 100))).Id;
        await OneOfAsync(PostAsync($"{Claims}/{other}/approve", new ApproveClaimRequest()), _payer.PostAsync($"{Own}/claims/{other}/withdraw", null, idempotencyKey: Guid.NewGuid()));
        var ended = await _manager.GetOkAsync<ClaimDetails>($"{Claims}/{other}");
        Assert.Equal(2, ended.History.Count);
        Assert.Equal(ended.Claim.Status == ClaimStatus.Approved, ended.Claim.PaymentId is not null);
        Assert.Equal(0, await FindingsAsync(_host));

        static async Task OneOfAsync(params Task<HttpResponseMessage>[] requests)
        {
            var answers = await Task.WhenAll(requests);
            Assert.Single(answers, r => r.StatusCode == HttpStatusCode.OK);
            await ApiClient.AssertProblemAsync(answers.Single(r => r.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, "payments.claim_already_reviewed");
            Array.ForEach(answers, r => r.Dispose());
        }
    }

    [Fact]
    [Trait("AC", "R-0010.AC-5")]
    public async Task A_request_sent_again_with_its_key_answers_the_same_and_does_nothing_more()
    {
        await TwoMonthsAsync(1_000);
        var (send, approve) = (Guid.NewGuid(), Guid.NewGuid());
        var claim = await _payer.PostOkAsync<OwnClaim>(Own + "/claims", Paid(_tenure, 500), send);
        Assert.Equal(claim.Id, (await _payer.PostOkAsync<OwnClaim>(Own + "/claims", Paid(_tenure, 500), send)).Id);
        var path = $"{Claims}/{claim.Id}/approve";

        var first = await _manager.PostOkAsync<ClaimDetails>(path, new ApproveClaimRequest(), approve);
        var again = await _manager.PostOkAsync<ClaimDetails>(path, new ApproveClaimRequest(), approve);

        Assert.Equal(first.Claim.PaymentId, again.Claim.PaymentId);
        Assert.Equal((1, 500), (await PaymentsAsync(), (await _manager.GetOkAsync<ClaimList>(Claims)).TotalAmount));
        await AssertRefusedAsync(await _manager.PostAsync(path, new ApproveClaimRequest(400, "Less"), idempotencyKey: approve), HttpStatusCode.UnprocessableEntity, "idempotency.key_reused");
        await AssertRefusedAsync(await _manager.PostAsync(path, new ApproveClaimRequest()), HttpStatusCode.BadRequest, "idempotency.key_required");

        async Task<int> PaymentsAsync() => (await _manager.GetOkAsync<PaymentList>(PaymentsPath)).Total;
    }

    [Fact]
    public async Task A_rejected_claim_changes_no_debt_and_tells_why()
    {
        await TwoMonthsAsync(1_000);
        var claim = (await SendAsync(Paid(_tenure, 500))).Id;

        await AssertFieldsAsync(await PostAsync($"{Claims}/{claim}/reject", new RejectClaimRequest(" ")), "reason: validation.required");
        var rejected = await _manager.PostOkAsync<ClaimDetails>($"{Claims}/{claim}/reject", new RejectClaimRequest("Not in the bank"), Guid.NewGuid());

        Assert.Equal((ClaimStatus.Rejected, null, null), (rejected.Claim.Status, rejected.Claim.ApprovedAmount, rejected.Claim.PaymentId));
        var own = await _payer.GetOkAsync<OwnClaim>($"{Own}/claims/{claim}");
        Assert.Equal((ClaimEventKind.Rejected, ClaimActor.Manager, "Not in the bank"), (own.History[1].Kind, own.History[1].By, own.History[1].Reason));
        Assert.Null(own.Payment);
        Assert.Equal(2_000, (await OwnAccountAsync()).Balance.Owed);
        await AssertRefusedAsync(await PostAsync($"{Claims}/{claim}/approve", new ApproveClaimRequest()), HttpStatusCode.Conflict, "payments.claim_already_reviewed");
        await AssertRefusedAsync(await PostAsync($"{Claims}/0/approve", new ApproveClaimRequest()), HttpStatusCode.NotFound, "http.not_found");
        Assert.True(await AuditedAsync(_host, "payments.claim_rejected"));
    }

    [Fact]
    public async Task Only_the_sender_withdraws_a_claim_and_only_while_it_waits()
    {
        var sent = (await SendAsync(Paid(_tenure, 500))).Id;
        await AssertRefusedAsync(await PostAsync($"{Claims}/{sent}/withdraw", null), HttpStatusCode.Forbidden, "payments.claim_not_sender");

        var withdrawn = await _payer.PostOkAsync<OwnClaim>($"{Own}/claims/{sent}/withdraw", null, Guid.NewGuid());

        Assert.Equal((ClaimStatus.Withdrawn, false), (withdrawn.Status, withdrawn.CanWithdraw));
        Assert.Equal((ClaimEventKind.Withdrawn, ClaimActor.You, null, null), Event(withdrawn.History[1]));
        await AssertRefusedAsync(await _payer.PostAsync($"{Own}/claims/{sent}/withdraw", null, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Conflict, "payments.claim_already_reviewed");
        await AssertRefusedAsync(await PostAsync($"{Claims}/{sent}/reject", new RejectClaimRequest("Late")), HttpStatusCode.Conflict, "payments.claim_already_reviewed");
        Assert.True(await AuditedAsync(_host, "payments.claim_withdrawn", "Resident"));

        // One the manager keeps for checking is the manager's to withdraw, and the payer sees it (FR-2).
        var kept = await _manager.PostOkAsync<ClaimDetails>(Claims, Paid(_tenure, 700) with { Method = PaymentMethod.Cash }, Guid.NewGuid());
        Assert.Equal((true, false, true), (kept.Claim.IsRecordedByManager, kept.Claim.HasReceipt, kept.CanWithdraw));
        var seen = await _payer.GetOkAsync<OwnClaim>($"{Own}/claims/{kept.Claim.Id}");
        Assert.Equal((false, ClaimActor.Manager), (seen.CanWithdraw, seen.History[0].By));
        await AssertRefusedAsync(await _payer.PostAsync($"{Own}/claims/{kept.Claim.Id}/withdraw", null, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Forbidden, "payments.claim_not_sender");
        Assert.Equal(ClaimStatus.Withdrawn, (await _manager.PostOkAsync<ClaimDetails>($"{Claims}/{kept.Claim.Id}/withdraw", null, Guid.NewGuid())).Claim.Status);
    }

    [Fact]
    public async Task A_reversed_payment_shows_on_its_claim_and_opens_the_debts()
    {
        await TwoMonthsAsync(1_000);
        var claim = await ApproveAsync((await SendAsync(Paid(_tenure, 1_500))).Id);

        await _manager.PostOkAsync<PaymentDetails>($"{PaymentsPath}/{claim.Claim.PaymentId}/reverse", new ReverseRecordRequest(Today, "The bank returned it"), Guid.NewGuid());

        var own = await _payer.GetOkAsync<OwnClaim>($"{Own}/claims/{claim.Claim.Id}");
        Assert.Equal((Today, "The bank returned it"), (own.Payment?.ReversedOn, own.Payment?.ReversalReason));
        Assert.Equal([ClaimEventKind.Sent, ClaimEventKind.Approved, ClaimEventKind.Reversed], own.History.Select(h => h.Kind));
        Assert.Equal((ClaimActor.Manager, "The bank returned it"), (own.History[2].By, own.History[2].Reason));
        Assert.True((await _manager.GetOkAsync<ClaimDetails>($"{Claims}/{claim.Claim.Id}")).Claim.IsReversed);
        Assert.Equal(2_000, (await OwnAccountAsync()).Balance.Owed);
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task What_may_be_the_same_money_is_told_to_the_manager()
    {
        var one = (await SendAsync(Paid(_tenure, 500) with { Reference = "11" })).Id;
        var sameReference = (await SendAsync(Paid(_tenure, 900) with { Reference = "11", PaidOn = Today.AddDays(-1) })).Id;
        var sameDay = (await SendAsync(Paid(_tenure, 500))).Id;
        var recorded = (await PayAsync(_manager, _tenure, 500)).Payment.Id;
        await SendAsync(Paid(_tenure, 501));
        await PayAsync(_manager, _home.Owner, 500);

        Assert.Equal([(sameReference, null), (sameDay, null), (null, recorded)], await SimilarAsync());

        // One that did not count is no longer the same money.
        await _payer.PostOkAsync<OwnClaim>($"{Own}/claims/{sameReference}/withdraw", null, Guid.NewGuid());
        var approved = await ApproveAsync(sameDay);
        Assert.Equal([(sameDay, null), (null, recorded)], await SimilarAsync());
        await _manager.PostOkAsync<PaymentDetails>($"{PaymentsPath}/{approved.Claim.PaymentId}/reverse", new ReverseRecordRequest(Today, "Twice"), Guid.NewGuid());
        Assert.Equal([(null, recorded)], await SimilarAsync());

        async Task<IEnumerable<(long?, long?)>> SimilarAsync() => (await _manager.GetOkAsync<ClaimDetails>($"{Claims}/{one}")).Similar.Select(s => (s.ClaimId, s.PaymentId));
    }

    [Fact]
    public async Task A_claim_of_a_closed_year_is_entered_on_a_later_day()
    {
        var claim = (await SendAsync(Paid(_tenure, 1_000) with { PaidOn = Last1403 })).Id;
        await CloseAsync(_host, _manager, await YearIdAsync(_manager, "1403"));

        await AssertRefusedAsync(await PostAsync($"{Claims}/{claim}/approve", new ApproveClaimRequest()), HttpStatusCode.Conflict, "ledger.period_closed");
        Assert.Equal(ClaimStatus.Submitted, (await _manager.GetOkAsync<ClaimDetails>($"{Claims}/{claim}")).Claim.Status);
        var approved = await ApproveAsync(claim, new ApproveClaimRequest(EntryDate: Today));

        var payment = await _manager.GetOkAsync<PaymentDetails>($"{PaymentsPath}/{approved.Claim.PaymentId}");
        Assert.Equal((Last1403, Today), (payment.Payment.PaidOn, payment.EntryDate));
    }

    [Fact]
    public async Task Wrong_input_is_told_by_field()
    {
        await AssertFieldsAsync(
            await _payer.PostAsync(
                Own + "/claims",
                new SendClaimRequest(0, Today.AddDays(1), 0, PaymentMethod.Cash, Reference: new string('1', 101), ReceiptText: new string('t', 2_001)),
                idempotencyKey: Guid.NewGuid()),
            "paidOn: validation.out_of_range", "amount: validation.must_be_positive", "reference: validation.too_long", "receiptText: validation.too_long", "tenureId: validation.unknown_reference");
        await AssertFieldsAsync(await _payer.PostAsync(Own + "/claims", Paid(_tenure, 1) with { ReceiptFileId = 0 }, idempotencyKey: Guid.NewGuid()), "receiptFileId: validation.unknown_reference");
        using (var early = await _payer.PostAsync(Own + "/claims", Paid(_tenure, 1) with { PaidOn = First1403.AddDays(-1) }, idempotencyKey: Guid.NewGuid()))
        {
            await ApiClient.AssertProblemAsync(early, HttpStatusCode.BadRequest, "ledger.no_fiscal_year");
        }

        Assert.Equal(0, (await _manager.GetOkAsync<ClaimList>(Claims)).Total);
    }

    [Fact]
    public async Task Claims_are_listed_and_filtered()
    {
        var other = await HomeAsync(_manager, "2");
        var first = (await SendAsync(Paid(_tenure, 300))).Id;
        var second = (await SendAsync(Paid(_tenure, 100) with { PaidOn = Today.AddDays(-2) })).Id;
        var third = (await _manager.PostOkAsync<ClaimDetails>(Claims, Paid(other.Resident, 200), Guid.NewGuid())).Claim.Id;
        await ApproveAsync(first);

        Assert.Equal([third, second, first], await IdsAsync(""));
        Assert.Equal([second, third], await IdsAsync("?status=Submitted&sort=changedAt&dir=asc"));
        Assert.Equal([second, third, first], await IdsAsync("?sort=amount"));
        Assert.Equal([second, first, third], await IdsAsync("?sort=date"));
        Assert.Equal([third], await IdsAsync($"?apartmentId={other.Id}"));
        Assert.Equal([second, first], await IdsAsync($"?tenureId={_tenure}"));
        var waiting = await _manager.GetOkAsync<ClaimList>(Claims + "?status=Submitted&pageSize=1");
        Assert.Equal((1, 2, 300), (waiting.Items.Count, waiting.Total, waiting.TotalAmount));

        async Task<IEnumerable<long>> IdsAsync(string query) => (await _manager.GetOkAsync<ClaimList>(Claims + query)).Items.Select(c => c.Id);
    }

    [Fact]
    public async Task Reviews_never_change_and_an_approval_without_its_payment_is_found()
    {
        await ApproveAsync((await SendAsync(Paid(_tenure, 500))).Id);
        var waiting = (await SendAsync(Paid(_tenure, 600))).Id;

        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync("""UPDATE "Payments"."ClaimReview" SET "ApprovedAmount" = 1"""));
        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync("""DELETE FROM "Payments"."ClaimReview" WHERE "ApprovedAmount" > 0"""));
        Assert.Equal(0, await FindingsAsync(_host));

        await ExecuteAsync($"""UPDATE "Payments"."PaymentClaim" SET "Status" = 'Approved' WHERE "Id" = {waiting}""");
        Assert.Equal(1, await FindingsAsync(_host));
        await ExecuteAsync($"""UPDATE "Payments"."PaymentClaim" SET "Status" = 'Submitted' WHERE "Id" = {waiting}""");
        Assert.Equal(0, await FindingsAsync(_host));

        Task<int> ExecuteAsync(string sql) => _host.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(sql, _token));
    }

    /// <summary>Charges for Farvardin and Ordibehesht 1405, both overdue, which apartment 1 pays alone.</summary>
    private async Task<(long First, long Second)> TwoMonthsAsync(long rials)
    {
        var line = new SaveChargeLine(await CategoryAsync(_manager, "Water"), rials, Settings: Split(SplitMethod.Equal));
        var second = await ChargeAsync(_manager, "Ordibehesht", LastOfFarvardin.AddDays(1), LastOfOrdibehesht, line);
        var first = await ChargeAsync(_manager, "Farvardin", First1405, LastOfFarvardin, line);
        return (first.Charge.Id, second.Charge.Id);
    }

    private static (ClaimEventKind, ClaimActor, string?, long?) Event(ClaimEvent item) => (item.Kind, item.By, item.Name, item.Amount);

    private Task<OwnClaim> SendAsync(SendClaimRequest claim) => _payer.PostOkAsync<OwnClaim>(Own + "/claims", claim, Guid.NewGuid());

    private Task<ClaimDetails> ApproveAsync(long claim, ApproveClaimRequest? review = null) =>
        _manager.PostOkAsync<ClaimDetails>($"{Claims}/{claim}/approve", review ?? new ApproveClaimRequest(), Guid.NewGuid());

    private async Task<PayerAccount> OwnAccountAsync() => Assert.Single(await _payer.GetOkAsync<IReadOnlyList<PayerAccount>>(Own));

    private Task<HttpResponseMessage> PostAsync(string path, object? body) => _manager.PostAsync(path, body, idempotencyKey: Guid.NewGuid());
}
