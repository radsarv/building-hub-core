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

/// <summary>What is done with credit: used for debts, paid back, transferred, and each taken back (R-0011 FR-3 to FR-5). Runs on
/// both engines. Synthetic data only.</summary>
public sealed class CreditTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly ReverseRecordRequest Wrong = new(Today, "Wrong");

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private AppHost _host = null!;
    private ApiClient _manager = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync(database);
        _manager = await ManagerAsync(_host);
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("AC", "R-0011.AC-1")]
    public async Task Credit_pays_an_open_debt_and_is_taken_back()
    {
        var home = await HomeAsync(_manager, "1");
        await PayAsync(_manager, home.Resident, 500_000);
        var charge = await WaterAsync(800_000);

        var usable = Assert.Single(await UsableAsync($"?tenureId={home.Resident}"));
        Assert.Equal((500_000, 500_000, 300_000), (usable.Credit, usable.Amount, usable.StillOwed));
        Assert.Equal([new PaidDebt(new DebtReference(charge, null, "Azar"), 500_000)], usable.For);
        Assert.Equal((800_000, 500_000), await BalanceAsync(home.Resident));

        var key = Guid.NewGuid();
        var use = await _manager.PostOkAsync<CreditUse>(Credit + "/apply", new ApplyCreditRequest(home.Resident), key);

        Assert.Equal((300_000, 0), await BalanceAsync(home.Resident));
        Assert.Equal((CreditUseKind.Application, 500_000, Today, "", null), (use.Kind, use.Amount, use.Date, use.Note, use.Reversal));
        Assert.Equal([new FundAmount(FundCode.ResidentOperating, 500_000)], use.From);
        Assert.Equal([(charge, "Water", 500_000)], use.Paid.Select(p => (p.Debt.ChargeId!.Value, p.Category!.NameEn, p.Amount)));
        Assert.False(string.IsNullOrEmpty(use.RecordedBy));
        Assert.Equal(
            [("1200", FundCode.ResidentOperating, 0, 500_000), ("2100", FundCode.ResidentOperating, 500_000, 0)], (await LinesAsync(_manager, use.JournalEntryId)).Order());
        Assert.Equal(use.Id, (await _manager.PostOkAsync<CreditUse>(Credit + "/apply", new ApplyCreditRequest(home.Resident), key)).Id);
        Assert.True(await AuditedAsync(_host, "payments.credit_applied"));
        Assert.Equal(0, await FindingsAsync(_host));

        // The charge has something paid, so it is not reversed before the credit is taken back.
        await AssertRefusedAsync(await PostAsync($"{Batches}/{charge}/reverse", Wrong), HttpStatusCode.Conflict, "charges.batch_has_payments");
        var back = await TakeBackAsync(use);
        Assert.Equal(("Wrong", false), (back.Reversal!.Reason, string.IsNullOrEmpty(back.ReversedBy)));
        Assert.Equal((800_000, 500_000), await BalanceAsync(home.Resident));
        await AssertRefusedAsync(await PostAsync(PathOf(use) + "/reverse", Wrong), HttpStatusCode.Conflict, "ledger.already_reversed");
        Assert.True(await AuditedAsync(_host, "payments.credit_application_reversed"));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task Credit_pays_a_debt_of_another_fund_as_far_as_the_money_can_go_along()
    {
        var home = await HomeAsync(_manager, "1");
        await PayAsync(_manager, home.Resident, 2_000);
        await IssueAsync(_manager, new SaveChargeLine(await CategoryAsync(_manager, "Water"), 1_000, Settings: Split(SplitMethod.Equal, buffer: 10)));

        // The fund spends nearly all of the money behind the credit.
        await RecordAsync(_manager, await NewExpenseAsync(_manager, 1_970));
        Assert.Equal(1_030, Assert.Single(await UsableAsync("")).Amount);
        await AssertFieldsAsync(await ApplyAsync(home.Resident, 1_031), "amount: treasury.balance_too_low");
        await AssertFieldsAsync(await ApplyAsync(home.Resident, 1_101), "amount: payments.more_than_open");
        await AssertFieldsAsync(await ApplyAsync(home.Resident, 2_001), "amount: payments.more_than_credit");
        await AssertFieldsAsync(await ApplyAsync(home.Resident, 0), "amount: validation.must_be_positive");

        var use = await _manager.PostOkAsync<CreditUse>(Credit + "/apply", new ApplyCreditRequest(home.Resident), Guid.NewGuid());

        Assert.Equal([(DebtKind.Charge, 1_000), (DebtKind.Buffer, 30)], use.Paid.Select(p => (p.Kind, p.Amount)));
        Assert.Equal(
            new[]
            {
                ("1100", FundCode.ResidentOperating, 0L, 30L), ("1100", FundCode.ShortfallCoverage, 30, 0), ("1200", FundCode.ResidentOperating, 0, 1_000),
                ("1200", FundCode.ShortfallCoverage, 0, 30), ("2100", FundCode.ResidentOperating, 1_030, 0),
            },
            (await LinesAsync(_manager, use.JournalEntryId)).Order());
        Assert.Equal((70, 970), await BalanceAsync(home.Resident));
        await AssertRefusedAsync(await ApplyAsync(home.Resident), HttpStatusCode.Conflict, "payments.no_usable_credit");
        Assert.Empty(await UsableAsync(""));
        await TakeBackAsync(use);
        Assert.Equal((1_100, 2_000), await BalanceAsync(home.Resident));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task The_credit_of_everyone_is_used_at_once_with_an_entry_for_each()
    {
        var (one, two, three) = (await HomeAsync(_manager, "1"), await HomeAsync(_manager, "2"), await HomeAsync(_manager, "3"));
        await PayAsync(_manager, two.Resident, 1_500);
        await PayAsync(_manager, one.Resident, 400);
        await PayAsync(_manager, three.Owner, 70);
        await WaterAsync(3_000);

        var usable = await UsableAsync("");
        Assert.Equal([("1", 400, 600), ("2", 1_000, 0)], usable.Select(u => (u.Payer.Apartment, u.Amount, u.StillOwed)));
        await AssertFieldsAsync(await _manager.GetAsync(Credit + "/usable?amount=5"), "tenureId: validation.required");
        Assert.Equal(400, Assert.Single(await UsableAsync($"?tenureId={two.Resident}&amount=400")).Amount);

        var key = Guid.NewGuid();
        var uses = await _manager.PostOkAsync<IReadOnlyList<CreditUse>>(Credit + "/apply-all", null, key);

        Assert.Equal([("1", 400), ("2", 1_000)], uses.Select(u => (u.Payer.Apartment, u.Amount)));
        Assert.Equal(2, uses.Select(u => u.JournalEntryId).Distinct().Count());
        Assert.Equal((600, 0), await BalanceAsync(one.Resident));
        Assert.Equal((0, 500), await BalanceAsync(two.Resident));
        Assert.Equal((0, 70), await BalanceAsync(three.Owner));
        Assert.Equal(uses.Select(u => u.Id), (await _manager.PostOkAsync<IReadOnlyList<CreditUse>>(Credit + "/apply-all", null, key)).Select(u => u.Id));
        Assert.Empty(await _manager.PostOkAsync<IReadOnlyList<CreditUse>>(Credit + "/apply-all", null, Guid.NewGuid()));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    [Trait("AC", "R-0011.AC-2")]
    public async Task Credit_is_paid_back_up_to_what_there_is()
    {
        var home = await HomeAsync(_manager, "1");
        await PayAsync(_manager, home.Resident, 500_000);
        var receipt = await _manager.UploadOkAsync(SampleImages.Pdf(), "transfer.pdf");
        var refund = new RefundCreditRequest(home.Resident, Today, 500_000, MoneyAccountKind.Bank, Note: "Moved out", FileId: receipt.Id);

        await AssertFieldsAsync(await PostAsync(Credit + "/refund", refund with { Amount = 600_000 }), "amount: payments.refund_exceeds_credit");
        await AssertFieldsAsync(await PostAsync(Credit + "/refund", refund with { Date = Today.AddDays(1), Amount = 0 }), "date: validation.out_of_range", "amount: validation.must_be_positive");
        await AssertFieldsAsync(await PostAsync(Credit + "/refund", refund with { TenureId = 0 }), "tenureId: validation.unknown_reference");
        await AssertFieldsAsync(await PostAsync(Credit + "/refund", refund with { Fund = FundCode.Owner }), "amount: payments.refund_exceeds_credit");

        // The money is in the bank, not in the cash box.
        await AssertFieldsAsync(await PostAsync(Credit + "/refund", refund with { PaidFrom = MoneyAccountKind.CashBox }), "amount: treasury.balance_too_low");

        var paid = await _manager.PostOkAsync<CreditUse>(Credit + "/refund", refund, Guid.NewGuid());

        Assert.Equal((CreditUseKind.Refund, 500_000, MoneyAccountKind.Bank, "transfer.pdf", "Moved out"), (paid.Kind, paid.Amount, paid.PaidFrom, paid.File?.Name, paid.Note));
        Assert.Equal([("1100", FundCode.ResidentOperating, 0, 500_000), ("2100", FundCode.ResidentOperating, 500_000, 0)], (await LinesAsync(_manager, paid.JournalEntryId)).Order());
        Assert.Equal((0, 0), await BalanceAsync(home.Resident));
        Assert.True(await AuditedAsync(_host, "payments.credit_refunded"));
        Assert.Equal(0, await FindingsAsync(_host));
        await TakeBackAsync(paid);
        Assert.Equal((0, 500_000), await BalanceAsync(home.Resident));
        Assert.True(await AuditedAsync(_host, "payments.credit_refund_reversed"));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task Credit_moves_between_tenures_of_the_same_people_with_a_reason()
    {
        var (one, two, other) = (await ApartmentAsync(_host, "1"), await ApartmentAsync(_host, "2"), await HomeAsync(_manager, "3"));
        var (mina, amir) = (await PersonAsync(_manager, "Mina Sample"), await PersonAsync(_manager, "Amir Sample"));
        var owned = await TenureAsync(_manager, Ownership(one, First1403, new CoOwnerShare(mina, 100)));
        var lived = await TenureAsync(_manager, Residency(two, First1403, null, mina));
        var shared = await TenureAsync(_manager, Ownership(two, First1403, new CoOwnerShare(mina, 50), new CoOwnerShare(amir, 50)));
        await PayAsync(_manager, owned, 1_200);
        var transfer = new TransferCreditRequest(owned, lived, 1_200, "Asked by Mina");

        Assert.Equal([lived], (await TargetsAsync(owned)).Select(t => t.Payer.TenureId));
        Assert.Empty(await TargetsAsync(other.Resident));
        await AssertFieldsAsync(await PostAsync(Credit + "/transfer", transfer with { ToTenureId = shared, Reason = " " }), "reason: validation.required", "toTenureId: payments.other_people");
        await AssertFieldsAsync(await PostAsync(Credit + "/transfer", transfer with { ToTenureId = owned }), "toTenureId: validation.duplicate");
        await AssertFieldsAsync(await PostAsync(Credit + "/transfer", transfer with { ToTenureId = 0, Amount = 1_201 }), "amount: payments.more_than_credit", "toTenureId: validation.unknown_reference");

        var moved = await _manager.PostOkAsync<CreditUse>(Credit + "/transfer", transfer, Guid.NewGuid());

        Assert.Equal((CreditUseKind.Transfer, lived, FundCode.ResidentOperating, "Asked by Mina"), (moved.Kind, moved.To!.TenureId, moved.ToFund, moved.Note));
        Assert.Equal(
            [("1100", FundCode.Owner, 0, 1_200), ("1100", FundCode.ResidentOperating, 1_200, 0), ("2100", FundCode.ResidentOperating, 0, 1_200), ("2110", FundCode.Owner, 1_200, 0)],
            (await LinesAsync(_manager, moved.JournalEntryId)).Order());
        Assert.Equal((0, 0), await BalanceAsync(owned));
        Assert.Equal((0, 1_200), await BalanceAsync(lived));
        Assert.Equal(0, await FindingsAsync(_host));

        // What was used where it went is taken back first.
        var refund = await _manager.PostOkAsync<CreditUse>(Credit + "/refund", new RefundCreditRequest(lived, Today, 1, MoneyAccountKind.Bank), Guid.NewGuid());
        await AssertRefusedAsync(await PostAsync(PathOf(moved) + "/reverse", Wrong), HttpStatusCode.Conflict, "payments.credit_used");
        Assert.Equal((0, 1_199), await BalanceAsync(lived));
        await TakeBackAsync(refund);
        await TakeBackAsync(moved);
        Assert.Equal((0, 1_200), await BalanceAsync(owned));
        Assert.True(await AuditedAsync(_host, "payments.credit_transferred"));
        Assert.True(await AuditedAsync(_host, "payments.credit_transfer_reversed"));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task A_payment_is_reversed_only_after_the_uses_of_its_credit()
    {
        var home = await HomeAsync(_manager, "1");
        var payment = await PayAsync(_manager, home.Resident, 1_000);
        await WaterAsync(600);
        var use = await _manager.PostOkAsync<CreditUse>(Credit + "/apply", new ApplyCreditRequest(home.Resident), Guid.NewGuid());
        var path = $"{PaymentsPath}/{payment.Payment.Id}/reverse";

        await AssertRefusedAsync(await PostAsync(path, Wrong), HttpStatusCode.Conflict, "payments.credit_used");
        Assert.Equal((0, 400), await BalanceAsync(home.Resident));

        // Credit is one sum: with enough from another payment, this one can go.
        var other = await PayAsync(_manager, home.Resident, 600);
        await PaymentData.TakeBackAsync(_manager, payment);
        Assert.Equal((0, 0), await BalanceAsync(home.Resident));
        await AssertRefusedAsync(await PostAsync($"{PaymentsPath}/{other.Payment.Id}/reverse", Wrong), HttpStatusCode.Conflict, "payments.credit_used");
        await TakeBackAsync(use);
        await PaymentData.TakeBackAsync(_manager, other);
        Assert.Equal((600, 0), await BalanceAsync(home.Resident));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task Two_uses_at_once_do_not_spend_credit_twice()
    {
        var home = await HomeAsync(_manager, "1");
        var payment = await PayAsync(_manager, home.Resident, 1_000);
        var refund = new RefundCreditRequest(home.Resident, Today, 700, MoneyAccountKind.Bank);

        var refunds = await Task.WhenAll(PostAsync(Credit + "/refund", refund), PostAsync(Credit + "/refund", refund));
        Assert.Single(refunds, r => r.StatusCode == HttpStatusCode.OK);
        await AssertFieldsAsync(refunds.Single(r => r.StatusCode != HttpStatusCode.OK), "amount: payments.refund_exceeds_credit");

        // A use and the reversal of the payment behind it: whoever is second is refused.
        await PayAsync(_manager, home.Resident, 700);
        await WaterAsync(2_000);
        var both = await Task.WhenAll(ApplyAsync(home.Resident, 1_000), PostAsync($"{PaymentsPath}/{payment.Payment.Id}/reverse", Wrong));
        Assert.Single(both, r => r.StatusCode == HttpStatusCode.OK);
        var applied = both[0].StatusCode == HttpStatusCode.OK;
        Assert.Equal(applied ? HttpStatusCode.Conflict : HttpStatusCode.BadRequest, both[applied ? 1 : 0].StatusCode);
        Assert.Equal(applied ? (1_000, 0) : (2_000, 0), await BalanceAsync(home.Resident));
        Array.ForEach([.. refunds, .. both], r => r.Dispose());
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task The_history_shows_every_change_of_the_credit()
    {
        var home = await HomeAsync(_manager, "1");
        await PayAsync(_manager, home.Resident, 1_000);
        var charge = await WaterAsync(600);
        await PayAsync(_manager, Transfer(home.Resident, 50, []) with { Split = [] });
        var use = await _manager.PostOkAsync<CreditUse>(Credit + "/apply", new ApplyCreditRequest(home.Resident, 500), Guid.NewGuid());
        var refund = await _manager.PostOkAsync<CreditUse>(Credit + "/refund", new RefundCreditRequest(home.Resident, Today, 50, MoneyAccountKind.Bank), Guid.NewGuid());
        await TakeBackAsync(refund);

        var history = await _manager.GetOkAsync<CreditHistory>($"{Debts}/{home.Resident}/credit");

        Assert.Equal((home.Resident, 550), (history.Payer.TenureId, history.Credit));
        Assert.Equal(
            [
                (CreditChangeKind.Refund, refund.Id, -50, 550, true), (CreditChangeKind.Application, use.Id, -500, 550, false),
                (CreditChangeKind.Payment, history.Changes[2].RecordId, 50, 1_050, false), (CreditChangeKind.Payment, history.Changes[3].RecordId, 1_000, 1_000, false),
            ],
            history.Changes.Select(c => (c.Kind, c.RecordId, c.Amount, c.Balance, c.IsReversed)));
        Assert.Equal([charge], history.Changes[1].For.Select(d => d.ChargeId!.Value));
        Assert.Equal((MoneyAccountKind.Bank, 1_000L), (history.Changes[0].PaidFrom, history.Changes[3].PaymentAmount));
        await AssertRefusedAsync(await _manager.GetAsync(Debts + "/0/credit"), HttpStatusCode.NotFound, "http.not_found");
        await AssertRefusedAsync(await _manager.GetAsync(Debts + "/0/transfer-targets"), HttpStatusCode.NotFound, "http.not_found");
        await AssertRefusedAsync(await _manager.GetAsync(Credit + "/refunds/0"), HttpStatusCode.NotFound, "http.not_found");
        await AssertRefusedAsync(await _manager.PostAsync(Credit + "/apply", new ApplyCreditRequest(home.Resident)), HttpStatusCode.BadRequest, "idempotency.key_required");
    }

    [Fact]
    public async Task What_credit_paid_never_changes_and_what_differs_is_found()
    {
        var home = await HomeAsync(_manager, "1");
        await PayAsync(_manager, home.Resident, 1_000);
        await WaterAsync(600);
        await _manager.PostOkAsync<CreditUse>(Credit + "/apply", new ApplyCreditRequest(home.Resident), Guid.NewGuid());
        await _manager.PostOkAsync<CreditUse>(Credit + "/refund", new RefundCreditRequest(home.Resident, Today, 100, MoneyAccountKind.Bank), Guid.NewGuid());

        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync("""UPDATE "Payments"."CreditApplicationPart" SET "Amount" = 1"""));
        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync("""DELETE FROM "Payments"."CreditApplicationPart" WHERE "Amount" > 0"""));
        Assert.Equal(0, await FindingsAsync(_host));
        await ExecuteAsync("""UPDATE "Payments"."Refund" SET "Amount" = 99""");
        Assert.Equal(1, await FindingsAsync(_host));
        await ExecuteAsync("""UPDATE "Payments"."Refund" SET "Amount" = 100""");

        Task<int> ExecuteAsync(string sql) => _host.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(sql, _token));
    }

    private async Task<long> WaterAsync(long rials) =>
        (await IssueAsync(_manager, new SaveChargeLine(await CategoryAsync(_manager, "Water"), rials, Settings: Split(SplitMethod.Equal)))).Charge.Id;

    private async Task<(long Owed, long Credit)> BalanceAsync(long tenure)
    {
        var balance = (await AccountOfAsync(_manager, tenure)).Balance;
        return (balance.Owed, balance.Credit);
    }

    private Task<IReadOnlyList<UsableCredit>> UsableAsync(string query) => _manager.GetOkAsync<IReadOnlyList<UsableCredit>>(Credit + "/usable" + query);

    private Task<IReadOnlyList<PayerBalance>> TargetsAsync(long tenure) => _manager.GetOkAsync<IReadOnlyList<PayerBalance>>($"{Debts}/{tenure}/transfer-targets");

    private Task<HttpResponseMessage> PostAsync(string path, object body) => _manager.PostAsync(path, body, idempotencyKey: Guid.NewGuid());

    private Task<HttpResponseMessage> ApplyAsync(long tenure, long? amount = null) => PostAsync(Credit + "/apply", new ApplyCreditRequest(tenure, amount));

    private Task<CreditUse> TakeBackAsync(CreditUse use) => _manager.PostOkAsync<CreditUse>(PathOf(use) + "/reverse", Wrong, Guid.NewGuid());

    private static string PathOf(CreditUse use) => use.Kind switch
    {
        CreditUseKind.Application => $"{Credit}/applications/{use.Id}",
        CreditUseKind.Refund => $"{Credit}/refunds/{use.Id}",
        _ => $"{Credit}/transfers/{use.Id}",
    };
}
