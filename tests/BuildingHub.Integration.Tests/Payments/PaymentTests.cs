using System.Data.Common;
using System.Net;
using BuildingHub.Contracts.Building;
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
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Payments;

/// <summary>Payments the manager records, from the debts they pay to their reversal (R-0011 FR-1, FR-2 and FR-11, R-0010 FR-4,
/// FR-5 and FR-8). Runs on both engines. Synthetic data only.</summary>
public sealed class PaymentTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly DateOnly LastOfFarvardin = new(2026, 4, 20);
    private static readonly DateOnly LastOfOrdibehesht = new(2026, 5, 21);
    private static readonly ReverseRecordRequest Wrong = new(Today, "Wrong payer");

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
    [Trait("AC", "R-0010.AC-2")]
    [Trait("AC", "R-0010.AC-5")]
    public async Task A_payment_without_a_split_settles_the_oldest_debt_first()
    {
        var home = await HomeAsync(_manager, "1");
        var (first, second) = await TwoMonthsAsync(3_000_000);
        var request = Transfer(home.Resident, 4_000_000) with { Reference = " ۱۲۳ ", Note = "Paid at the bank" };
        var key = Guid.NewGuid();

        var payment = await _manager.PostOkAsync<PaymentDetails>(PaymentsPath, request, key);

        var account = await AccountOfAsync(_manager, home.Resident);
        Assert.Equal([("Farvardin", 3_000_000, 3_000_000, false), ("Ordibehesht", 3_000_000, 1_000_000, true)], account.Debts.Select(d => (d.Debt.Name, d.Amount, d.Paid, d.IsOverdue)));
        Assert.Equal((2_000_000, 2_000_000, 0), (account.Balance.Owed, account.Balance.Overdue, account.Balance.Credit));
        Assert.Equal([(first, 3_000_000), (second, 1_000_000)], payment.Paid.Select(p => (p.Debt.ChargeId!.Value, p.Amount)));
        Assert.Equal(["Farvardin", "Ordibehesht"], payment.Payment.For.Select(d => d.Name));
        Assert.Equal(("1", TenureKind.Residency, MoneyAccountKind.Bank, false), (payment.Payment.Payer.Apartment, payment.Payment.Payer.TenureKind, payment.Payment.ReceivedIn, payment.Payment.IsReversed));
        Assert.Equal((Today, "123", "Paid at the bank", null, null), (payment.EntryDate, payment.Reference, payment.Note, payment.CreditFund, payment.Reversal));
        Assert.False(string.IsNullOrEmpty(payment.RecordedBy));
        Assert.Equal(
            [("1100", FundCode.ResidentOperating, 4_000_000, 0), ("1200", FundCode.ResidentOperating, 0, 4_000_000)], await LinesAsync(_manager, payment.Payment.JournalEntryId));

        // The same request again answers with the same payment and records nothing.
        Assert.Equal(payment.Payment.Id, (await _manager.PostOkAsync<PaymentDetails>(PaymentsPath, request, key)).Payment.Id);
        Assert.Equal((1, 4_000_000), Totals(await ListAsync("")));
        Assert.True(await AuditedAsync(_host, "payments.payment_recorded"));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    [Trait("AC", "R-0010.AC-3")]
    public async Task What_is_left_after_the_debts_is_the_payers_credit()
    {
        var home = await HomeAsync(_manager, "1");
        await TwoMonthsAsync(1_500_000);

        var resident = await PayAsync(_manager, home.Resident, 3_500_000);
        var owner = await PayAsync(_manager, Transfer(home.Owner, 700) with { Method = PaymentMethod.Cash });

        Assert.Equal((500_000, FundCode.ResidentOperating), (resident.Payment.Credit, resident.CreditFund));
        Assert.Equal((700, FundCode.Owner, MoneyAccountKind.CashBox), (owner.Payment.Credit, owner.CreditFund, owner.Payment.ReceivedIn));
        Assert.Empty(owner.Payment.For);
        Assert.Equal([("1110", FundCode.Owner, 700, 0), ("2110", FundCode.Owner, 0, 700)], await LinesAsync(_manager, owner.Payment.JournalEntryId));
        Assert.Contains(("2100", FundCode.ResidentOperating, 0, 500_000), await LinesAsync(_manager, resident.Payment.JournalEntryId));
        var account = await AccountOfAsync(_manager, home.Resident);
        Assert.Equal((0, 500_000), (account.Balance.Owed, account.Balance.Credit));
        Assert.Equal([new FundAmount(FundCode.ResidentOperating, 500_000)], account.CreditByFund);
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task A_payment_is_split_by_hand_over_charges_and_what_is_not_named_becomes_credit()
    {
        var home = await HomeAsync(_manager, "1");
        var (first, second) = await TwoMonthsAsync(1_000);
        var pay = Transfer(home.Resident, 1_500);

        await AssertFieldsAsync(await PostAsync(pay with { Split = [new(1_001, second)] }), "split[0].amount: payments.more_than_open");
        await AssertFieldsAsync(await PostAsync(pay with { Split = [new(1_000, first), new(501, second)] }), "split: payments.split_exceeds_amount");
        await AssertFieldsAsync(await PostAsync(pay with { Split = [new(1, first), new(1, first), new(1), new(1, 0)] }),
            "split[1]: validation.duplicate", "split[2]: validation.unknown_reference", "split[3]: validation.unknown_reference");
        Assert.Equal(0, (await ListAsync("")).Total);

        var split = await PayAsync(_manager, pay with { Split = [new(900, second)] });
        var credit = await PayAsync(_manager, pay with { Amount = 50, Split = [] });

        Assert.Equal((600, 50), (split.Payment.Credit, credit.Payment.Credit));
        var account = await AccountOfAsync(_manager, home.Resident);
        Assert.Equal([0, 900], account.Debts.Select(d => d.Paid));
        Assert.Equal((1_100, 650), (account.Balance.Owed, account.Balance.Credit));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task The_entry_carries_the_funds_and_the_block_and_the_block_shows_what_was_collected()
    {
        var homes = new[] { await HomeAsync(_manager, "1"), await HomeAsync(_manager, "2") };
        var blocks = await _manager.PostOkAsync<IReadOnlyList<BlockItem>>(BuildingRoot + "/blocks/divide", new DivideBuildingRequest("A", "B", [homes[1].Id]));
        var charge = await IssueAsync(
            _manager,
            new SaveChargeLine(await CategoryAsync(_manager, "Water"), 1_000, Settings: Split(SplitMethod.Equal, buffer: 10), BlockId: blocks[0].Id),
            new SaveChargeLine(await CategoryAsync(_manager, "Gas"), 2_000, Settings: Split(SplitMethod.Equal)));

        // 1,000 of water, 1,000 of gas and then half of the buffer of 100.
        var payment = await PayAsync(_manager, homes[0].Resident, 2_050);

        Assert.Equal(
            [(DebtKind.Charge, "Water", "A", 1_000), (DebtKind.Charge, "Gas", null, 1_000), (DebtKind.Buffer, "Water", "A", 50)],
            payment.Paid.Select(p => (p.Kind, p.Category!.NameEn, p.Block?.Name, p.Amount)));
        var entry = await _manager.GetOkAsync<JournalEntryDetails>($"{Root}/entries/{payment.Payment.JournalEntryId}");
        Assert.Equal(
            new (string, FundCode, string?, long, long)[]
            {
                ("1100", FundCode.ResidentOperating, null, 1_000, 0), ("1100", FundCode.ResidentOperating, "A", 1_000, 0), ("1100", FundCode.ShortfallCoverage, "A", 50, 0),
                ("1200", FundCode.ResidentOperating, null, 0, 1_000), ("1200", FundCode.ResidentOperating, "A", 0, 1_000), ("1200", FundCode.ShortfallCoverage, "A", 0, 50),
            },
            entry.Lines.Select(l => (l.AccountCode, l.Fund, l.Block?.Name, l.Debit, l.Credit)).Order());
        Assert.Equal((JournalEntryKind.Payment, ""), (entry.Kind, entry.Description));
        var money = (await MoneyAsync(_manager)).Blocks.Where(b => b.Block.Id == blocks[0].Id).ToDictionary(b => b.Fund);
        Assert.Equal((1_000, 1_000), (money[FundCode.ResidentOperating].Charged, money[FundCode.ResidentOperating].Collected));
        Assert.Equal((100, 50), (money[FundCode.ShortfallCoverage].Charged, money[FundCode.ShortfallCoverage].Collected));
        var debt = Assert.Single((await AccountOfAsync(_manager, homes[0].Resident)).Debts);
        Assert.Equal((charge.Charge.Id, 2_100, 2_050, 3), (debt.Debt.ChargeId!.Value, debt.Amount, debt.Paid, debt.Lines.Count));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task Two_payments_of_one_debt_at_once_do_not_pay_it_twice()
    {
        var home = await HomeAsync(_manager, "1");
        var (first, second) = await TwoMonthsAsync(3_000);

        var named = Transfer(home.Resident, 2_000, new PaymentSplit(2_000, second));
        var refused = await Task.WhenAll(PostAsync(named), PostAsync(named));
        Assert.Single(refused, r => r.StatusCode == HttpStatusCode.OK);
        await AssertFieldsAsync(refused.Single(r => r.StatusCode != HttpStatusCode.OK), "split[0].amount: payments.more_than_open");
        Array.ForEach(refused, r => r.Dispose());

        // 4,000 are still open, and 5,000 come in.
        await Task.WhenAll(PayAsync(_manager, home.Resident, 2_500), PayAsync(_manager, home.Resident, 2_500));

        var account = await AccountOfAsync(_manager, home.Resident);
        Assert.Equal([(first, 3_000), (second, 3_000)], account.Debts.Select(d => (d.Debt.ChargeId!.Value, d.Paid)));
        Assert.Equal((0, 1_000), (account.Balance.Owed, account.Balance.Credit));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task A_reversed_payment_opens_its_debts_and_takes_its_credit_back()
    {
        var home = await HomeAsync(_manager, "1");
        await TwoMonthsAsync(1_000);
        await PayAsync(_manager, home.Resident, 300);
        var payment = await PayAsync(_manager, home.Resident, 2_000);
        Assert.Equal((0, 300), Balance(await AccountOfAsync(_manager, home.Resident)));
        var path = $"{PaymentsPath}/{payment.Payment.Id}/reverse";

        await AssertFieldsAsync(await _manager.PostAsync(path, Wrong with { Reason = " " }, idempotencyKey: Guid.NewGuid()), "reason: validation.required");
        var answers = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => _manager.PostAsync(path, Wrong, idempotencyKey: Guid.NewGuid())));
        Assert.Single(answers, r => r.StatusCode == HttpStatusCode.OK);
        await ApiClient.AssertProblemAsync(answers.Single(r => r.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, "ledger.already_reversed");
        Array.ForEach(answers, r => r.Dispose());

        var reversed = await _manager.GetOkAsync<PaymentDetails>($"{PaymentsPath}/{payment.Payment.Id}");
        Assert.Equal((true, "Wrong payer", 2_000), (reversed.Payment.IsReversed, reversed.Reversal?.Reason, reversed.Payment.Amount));
        Assert.False(string.IsNullOrEmpty(reversed.ReversedBy));
        Assert.Equal([700, 1_000], reversed.Paid.Select(p => p.Amount));
        Assert.Equal((1_700, 0), Balance(await AccountOfAsync(_manager, home.Resident)));
        Assert.Equal((2, 300), Totals(await ListAsync("")));
        await AssertRefusedAsync(
            await _manager.PostAsync($"{Root}/entries/{payment.Payment.JournalEntryId}/reverse", new ReverseEntryRequest(Today, "Wrong"), idempotencyKey: Guid.NewGuid()),
            HttpStatusCode.Conflict,
            "ledger.entry_not_reversible");
        Assert.True(await AuditedAsync(_host, "payments.payment_reversed"));
        Assert.Equal(0, await FindingsAsync(_host));

        // The debts are paid again, by the right payment.
        Assert.Equal((0, 0), Balance(await PaidAsync(1_700)));

        async Task<PayerAccount> PaidAsync(long rials)
        {
            await PayAsync(_manager, home.Resident, rials);
            return await AccountOfAsync(_manager, home.Resident);
        }
    }

    [Fact]
    public async Task A_payment_of_a_closed_year_is_entered_on_a_day_the_manager_chooses()
    {
        var home = await HomeAsync(_manager, "1");
        var pay = Transfer(home.Resident, 1_000) with { PaidOn = Last1403 };
        await AssertFieldsAsync(await PostAsync(pay with { EntryDate = First1404 }), "entryDate: validation.not_applicable");
        await CloseAsync(_host, _manager, await YearIdAsync(_manager, "1403"));

        await AssertRefusedAsync(await PostAsync(pay), HttpStatusCode.Conflict, "ledger.period_closed");
        await AssertFieldsAsync(await PostAsync(pay with { EntryDate = Today.AddDays(1) }), "entryDate: validation.out_of_range");
        var late = await PayAsync(_manager, pay with { EntryDate = Today });

        Assert.Equal((Last1403, Today), (late.Payment.PaidOn, late.EntryDate));
        Assert.Equal(Last1403, Assert.Single((await ListAsync($"?to={Last1403:yyyy-MM-dd}")).Items).PaidOn);
    }

    [Fact]
    public async Task Wrong_input_is_told_by_field()
    {
        var home = await HomeAsync(_manager, "1");
        var pay = Transfer(home.Resident, 1_000);

        await AssertFieldsAsync(
            await PostAsync(new RecordPaymentRequest(0, Today.AddDays(1), 0, PaymentMethod.Cash, Reference: new string('1', 101), Note: new string('n', 2_000))),
            "paidOn: validation.out_of_range", "amount: validation.must_be_positive", "reference: validation.too_long", "tenureId: validation.unknown_reference", "note: validation.too_long");
        await AssertFieldsAsync(await PostAsync(pay with { ReceiptFileId = 0 }), "receiptFileId: validation.unknown_reference");
        using (var early = await PostAsync(pay with { PaidOn = First1403.AddDays(-1), EntryDate = Today }))
        {
            await ApiClient.AssertProblemAsync(early, HttpStatusCode.BadRequest, "ledger.no_fiscal_year");
        }

        await AssertRefusedAsync(await _manager.PostAsync(PaymentsPath, pay), HttpStatusCode.BadRequest, "idempotency.key_required");
        await AssertRefusedAsync(await _manager.GetAsync(PaymentsPath + "/0"), HttpStatusCode.NotFound, "http.not_found");
        await AssertRefusedAsync(await _manager.GetAsync(Debts + "/0"), HttpStatusCode.NotFound, "http.not_found");
    }

    [Fact]
    public async Task Payments_are_listed_and_filtered_and_keep_their_receipt()
    {
        var (one, two) = (await HomeAsync(_manager, "1"), await HomeAsync(_manager, "2"));
        var receipt = await _manager.UploadOkAsync(SampleImages.Pdf(), "receipt.pdf");
        var first = await PayAsync(_manager, Transfer(one.Resident, 300) with { ReceiptFileId = receipt.Id });
        await PayAsync(_manager, Transfer(one.Owner, 200) with { Method = PaymentMethod.Cash });
        await PayAsync(_manager, Transfer(two.Resident, 100) with { PaidOn = Today.AddDays(-5) });

        Assert.Equal("receipt.pdf", first.Receipt?.Name);
        await AssertFieldsAsync(await PostAsync(Transfer(two.Resident, 1) with { ReceiptFileId = receipt.Id }), "receiptFileId: validation.unknown_reference");
        using (var file = await _manager.GetAsync($"{BuildingRoot}/files/{receipt.Id}"))
        {
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        }

        Assert.Equal([100, 200, 300], (await ListAsync("")).Items.Select(p => p.Amount));
        Assert.Equal([300, 200, 100], (await ListAsync("?sort=amount&dir=desc")).Items.Select(p => p.Amount));
        Assert.Equal((2, 500), Totals(await ListAsync($"?apartmentId={one.Id}")));
        Assert.Equal((1, 300), Totals(await ListAsync($"?tenureId={one.Resident}")));
        Assert.Equal((1, 200), Totals(await ListAsync("?receivedIn=CashBox")));
        Assert.Equal((1, 100), Totals(await ListAsync($"?to={Today.AddDays(-1):yyyy-MM-dd}")));
    }

    [Fact]
    public async Task Everyone_who_owes_or_has_credit_is_listed_by_apartment()
    {
        var homes = new List<Home>();
        foreach (var number in new[] { "10", "2", "3", "4" })
        {
            homes.Add(await HomeAsync(_manager, number));
        }

        var (ten, two, three) = (homes[0], homes[1], homes[2]);
        await ChargeAsync(_manager, "Farvardin", First1405, LastOfFarvardin, new SaveChargeLine(await CategoryAsync(_manager, "Water"), 4_000, Settings: Split(SplitMethod.Equal)));
        await IssueAsync(_manager, new SaveChargeLine(await CategoryAsync(_manager, "Water"), 400, Settings: Split(SplitMethod.Equal)));
        await PayAsync(_manager, two.Resident, 1_050);
        await PayAsync(_manager, three.Owner, 70);
        await PayAsync(_manager, homes[3].Resident, 1_100);
        await _manager.PostOkAsync<TenureSummary>($"{PeopleRoot}/tenures/{ten.Resident}/end", new EndTenureRequest(Today.AddDays(-1)));

        var all = await BalancesAsync("");
        Assert.Equal(
            [("2", TenureKind.Residency, 50, 0, 0), ("3", TenureKind.Residency, 1_100, 1_000, 0), ("3", TenureKind.Ownership, 0, 0, 70), ("10", TenureKind.Residency, 1_100, 1_000, 0)],
            all.Items.Select(b => (b.Payer.Apartment, b.Payer.TenureKind, b.Owed, b.Overdue, b.Credit)));
        Assert.Equal((4, 2_250, 2_000, 70), (all.Total, all.TotalOwed, all.TotalOverdue, all.TotalCredit));
        Assert.Equal(["Owner 3"], all.Items[2].Payer.Payers);

        Assert.Equal([three.Resident, ten.Resident], await TenuresAsync("?show=Overdue"));
        Assert.Equal([three.Owner], await TenuresAsync("?show=WithCredit"));
        Assert.Equal([ten.Resident], await TenuresAsync("?show=Former"));
        Assert.Equal([three.Owner], await TenuresAsync("?search=owner 3"));
        Assert.Equal([three.Resident, ten.Resident, two.Resident, three.Owner], await TenuresAsync("?sort=owed&dir=desc"));
        Assert.Equal([three.Resident], await TenuresAsync("?page=2&pageSize=1"));

        // A former resident still pays what they owe.
        await PayAsync(_manager, ten.Resident, 1_100);
        Assert.Empty(await TenuresAsync("?show=Former"));

        Task<PayerBalanceList> BalancesAsync(string query) => _manager.GetOkAsync<PayerBalanceList>(Debts + query);
        async Task<IEnumerable<long>> TenuresAsync(string query) => (await BalancesAsync(query)).Items.Select(b => b.Payer.TenureId);
    }

    [Fact]
    public async Task Allocations_never_change_and_what_differs_from_the_payments_is_found()
    {
        var home = await HomeAsync(_manager, "1");
        await TwoMonthsAsync(1_000);
        await PayAsync(_manager, home.Resident, 2_500);

        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync("""UPDATE "Payments"."PaymentAllocation" SET "Amount" = 1"""));
        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync("""DELETE FROM "Payments"."PaymentAllocation" WHERE "Amount" > 0"""));
        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync("""UPDATE "Payments"."Payment" SET "CreditFund" = NULL"""));
        Assert.Equal(0, await FindingsAsync(_host));

        // Both sides of the ledger's sum stay equal, so only the comparison with the payments shows it.
        await ExecuteAsync("""UPDATE "Charges"."Obligation" SET "Amount" = "Amount" - 1, "PaidAmount" = "PaidAmount" - 1""");
        Assert.Equal(1, await FindingsAsync(_host));
        await ExecuteAsync("""UPDATE "Charges"."Obligation" SET "Amount" = "Amount" + 1, "PaidAmount" = "PaidAmount" + 1""");
        Assert.Equal(0, await FindingsAsync(_host));
        await ExecuteAsync("""UPDATE "Payments"."Payment" SET "CreditFund" = 'Owner'""");
        Assert.Equal(1, await FindingsAsync(_host));
        await ExecuteAsync("""UPDATE "Payments"."Payment" SET "CreditFund" = 'ResidentOperating'""");

        Task<int> ExecuteAsync(string sql) => _host.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(sql, _token));
    }

    /// <summary>Charges for Farvardin and Ordibehesht 1405, both overdue, of the same amount for the whole building.</summary>
    private async Task<(long First, long Second)> TwoMonthsAsync(long rials)
    {
        var line = new SaveChargeLine(await CategoryAsync(_manager, "Water"), rials, Settings: Split(SplitMethod.Equal));

        // The later month is issued first, so the order is that of the due dates.
        var second = await ChargeAsync(_manager, "Ordibehesht", LastOfFarvardin.AddDays(1), LastOfOrdibehesht, line);
        var first = await ChargeAsync(_manager, "Farvardin", First1405, LastOfFarvardin, line);
        return (first.Charge.Id, second.Charge.Id);
    }

    private static (long Owed, long Credit) Balance(PayerAccount account) => (account.Balance.Owed, account.Balance.Credit);

    private static (int, long) Totals(PaymentList list) => (list.Total, list.TotalAmount);

    private Task<PaymentList> ListAsync(string query) => _manager.GetOkAsync<PaymentList>(PaymentsPath + query);

    private Task<HttpResponseMessage> PostAsync(RecordPaymentRequest payment) => _manager.PostAsync(PaymentsPath, payment, idempotencyKey: Guid.NewGuid());
}
