using System.Data.Common;
using System.Net;
using BuildingHub.Application.Ledger;
using BuildingHub.Application.Tenancy;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Rules;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Payments;

/// <summary>Balances left behind: tenures to settle, debts written off and debts deactivated (R-0002 FR-7, R-0011 FR-7, FR-10).
/// Runs on both engines. Synthetic data only.</summary>
public sealed class WriteOffTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly ReverseRecordRequest Wrong = new(Today, "Wrong");

    // Aban 1405, and the day a resident leaves after it.
    private static readonly DateOnly FirstOfAban = new(2026, 10, 23);
    private static readonly DateOnly LastOfAban = new(2026, 11, 21);
    private static readonly DateOnly LastDay = new(2026, 11, 30);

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
    [Trait("AC", "R-0002.AC-3")]
    public async Task A_debt_stays_with_who_left_and_the_reserve_can_bear_it()
    {
        var home = await HomeAsync(_manager, "1");
        var charge = await AbanAsync(2_000, buffer: 10);
        await AssertRefusedAsync(await WriteOffAsync(home.Resident, 1), HttpStatusCode.Conflict, "payments.tenure_not_ended");
        await EndAsync(_manager, home.Resident, LastDay);
        var next = await TenureAsync(_manager, Residency(home.Id, LastDay.AddDays(1)));

        Assert.Equal(0, (await AccountOfAsync(_manager, next)).Balance.Owed);
        Assert.Equal([(home.Resident, 2_200)], (await ShownAsync(PayersShown.Former)).Items.Select(i => (i.Payer.TenureId, i.Owed)));

        // The reserve pays, so it cannot bear more than it has.
        await FillReserveAsync(_manager, 1_500);
        var operating = await MoneyOfAsync(FundCode.ResidentOperating);
        await AssertFieldsAsync(await WriteOffAsync(home.Resident, 2_201), "amount: payments.more_than_open");
        await AssertFieldsAsync(await WriteOffAsync(home.Resident, 2_200), "amount: treasury.balance_too_low");
        await AssertFieldsAsync(
            await PostAsync(WriteOffs, new WriteOffRequest(0, Today.AddDays(1), 0, " ")),
            "date: validation.out_of_range", "amount: validation.must_be_positive", "reason: validation.required", "tenureId: validation.unknown_reference");
        await AssertFieldsAsync(
            await PostAsync(WriteOffs, new WriteOffRequest(home.Resident, Today, 1, "Left", [new(charge), new(charge), new(0)])),
            "for[1]: validation.duplicate", "for[2]: validation.unknown_reference");
        await AssertRefusedAsync(
            await _manager.PostAsync(WriteOffs, new WriteOffRequest(home.Resident, Today, 1, "Left")), HttpStatusCode.BadRequest, "idempotency.key_required");

        var key = Guid.NewGuid();
        var request = new WriteOffRequest(home.Resident, Today, 1_500, "Left the country", [new(charge)]);
        var part = await _manager.PostOkAsync<WriteOffDetails>(WriteOffs, request, key);

        Assert.Equal((1_500, "Left the country", null), (part.Amount, part.Reason, part.Reversal));
        Assert.False(string.IsNullOrEmpty(part.RecordedBy));
        Assert.Equal([(charge, DebtKind.Charge, 1_500)], part.Lines.Select(l => (l.Debt.ChargeId!.Value, l.Kind, l.Amount)));
        Assert.Equal(
            [
                ("1100", FundCode.ResidentOperating, 1_500, 0), ("1100", FundCode.ShortfallCoverage, 0, 1_500),
                ("1200", FundCode.ResidentOperating, 0, 1_500), ("6900", FundCode.ShortfallCoverage, 1_500, 0),
            ],
            (await LinesAsync(_manager, part.JournalEntryId)).Order());
        Assert.Equal((operating + 1_500, 0), (await MoneyOfAsync(FundCode.ResidentOperating), await MoneyOfAsync(FundCode.ShortfallCoverage)));
        Assert.Equal(part.Id, (await _manager.PostOkAsync<WriteOffDetails>(WriteOffs, request, key)).Id);
        var debt = Assert.Single((await AccountOfAsync(_manager, home.Resident)).Debts);
        Assert.Equal((2_200, 0, 1_500, true), (debt.Amount, debt.Paid, debt.WrittenOff, debt.IsOverdue));
        Assert.True(await AuditedAsync(_host, "payments.debt_written_off"));
        Assert.Equal(0, await FindingsAsync(_host));

        // What the reserve is owed itself needs no money.
        await FillReserveAsync(_manager, 500);
        var rest = await WriteOffOkAsync(home.Resident, 700);
        Assert.Equal([(DebtKind.Charge, 500), (DebtKind.Buffer, 200)], rest.Lines.Select(l => (l.Kind, l.Amount)));
        Assert.Empty((await ShownAsync(PayersShown.Former)).Items);
        Assert.Equal(0, await FindingsAsync(_host));

        // The charge is reversed only after its write-offs.
        using (var refused = await PostAsync($"{Batches}/{charge}/reverse", Wrong))
        {
            var problem = await ApiClient.AssertProblemAsync(refused, HttpStatusCode.Conflict, "charges.batch_has_write_offs");
            Assert.Equal("1", problem.GetProperty("apartments")[0].GetString());
        }

        var list = await _manager.GetOkAsync<PagedList<WriteOffDetails>>($"{WriteOffs}?tenureId={home.Resident}");
        Assert.Equal([rest.Id, part.Id], list.Items.Select(w => w.Id));
        Assert.Equal(0, (await _manager.GetOkAsync<PagedList<WriteOffDetails>>($"{WriteOffs}?tenureId={next}")).Total);
        foreach (var writeOff in list.Items)
        {
            var back = await _manager.PostOkAsync<WriteOffDetails>($"{WriteOffs}/{writeOff.Id}/reverse", Wrong, Guid.NewGuid());
            Assert.Equal(("Wrong", false), (back.Reversal!.Reason, string.IsNullOrEmpty(back.ReversedBy)));
        }

        await AssertRefusedAsync(await PostAsync($"{WriteOffs}/{part.Id}/reverse", Wrong), HttpStatusCode.Conflict, "ledger.already_reversed");
        Assert.True(await AuditedAsync(_host, "payments.write_off_reversed"));
        Assert.Equal((2_200, 2_000), ((await AccountOfAsync(_manager, home.Resident)).Balance.Owed, await MoneyOfAsync(FundCode.ShortfallCoverage)));
        Assert.Equal(0, await FindingsAsync(_host));
        await _manager.PostOkAsync<ChargeDetails>($"{Batches}/{charge}/reverse", Wrong, Guid.NewGuid());
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task What_was_written_off_was_not_collected_for_the_block()
    {
        var homes = new[] { await HomeAsync(_manager, "1"), await HomeAsync(_manager, "2") };
        var blocks = await _manager.PostOkAsync<IReadOnlyList<BlockItem>>(BuildingRoot + "/blocks/divide", new DivideBuildingRequest("A", "B", [homes[1].Id]));
        await AbanAsync(1_000, buffer: 10, block: blocks[0].Id);
        await PayAsync(_manager, homes[0].Resident, 300);
        await EndAsync(_manager, homes[0].Resident, LastDay);
        await FillReserveAsync(_manager, 700);

        var writeOff = await WriteOffOkAsync(homes[0].Resident, 800);

        // Charged, collected and spent; only the reserve shows the loss.
        Assert.Equal((1_000, 300, 0), await BlockAsync(FundCode.ResidentOperating));
        Assert.Equal((100, 0, 800), await BlockAsync(FundCode.ShortfallCoverage));
        await _manager.PostOkAsync<WriteOffDetails>($"{WriteOffs}/{writeOff.Id}/reverse", Wrong, Guid.NewGuid());
        Assert.Equal((1_000, 300, 0), await BlockAsync(FundCode.ResidentOperating));
        Assert.Equal((100, 0, 0), await BlockAsync(FundCode.ShortfallCoverage));

        async Task<(long Charged, long Collected, long Spent)> BlockAsync(FundCode fund)
        {
            var money = (await MoneyAsync(_manager)).Blocks.Single(b => b.Block.Id == blocks[0].Id && b.Fund == fund);
            return (money.Charged, money.Collected, money.Spent);
        }
    }

    [Fact]
    public async Task A_waiting_claim_that_could_pay_the_debt_stops_it()
    {
        var home = await HomeAsync(_manager, "1");
        var old = (await ChargeAsync(_manager, "Khordad", new(2024, 5, 21), new(2024, 6, 20), await WaterAsync(400))).Charge.Id;
        var recent = await AbanAsync(1_000);
        await EndAsync(_manager, home.Resident, LastDay);
        await FillReserveAsync(_manager, 5_000);

        var open = await ClaimAsync(Paid(home.Resident, 50));
        await AssertRefusedAsync(await WriteOffAsync(home.Resident, 100), HttpStatusCode.Conflict, "payments.claim_pending");
        await AssertRefusedAsync(await ChangeAsync(home.Resident, "deactivate", old), HttpStatusCode.Conflict, "payments.claim_pending");
        await _manager.PostOkAsync<ClaimDetails>($"{Claims}/{open}/withdraw", null, Guid.NewGuid());

        // One for another debt does not.
        await ClaimAsync(Paid(home.Resident, 50, new Contracts.Payments.ClaimedDebt(recent)));
        await AssertRefusedAsync(await WriteOffAsync(home.Resident, 401), HttpStatusCode.Conflict, "payments.claim_pending");
        await WriteOffOkAsync(home.Resident, 100);
        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{home.Resident}/deactivate", new ChangeDebtStatusRequest("Old", old), Guid.NewGuid());
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task A_payment_and_a_write_off_at_once_do_not_settle_the_same_rial()
    {
        var home = await HomeAsync(_manager, "1");
        await AbanAsync(1_000);
        await EndAsync(_manager, home.Resident, LastDay);
        await FillReserveAsync(_manager, 1_000);

        var both = await Task.WhenAll(WriteOffAsync(home.Resident, 700), PostAsync(PaymentsPath, Transfer(home.Resident, 700)));

        Assert.Equal(HttpStatusCode.OK, both[1].StatusCode);
        var writtenOff = both[0].StatusCode == HttpStatusCode.OK;
        var balance = (await AccountOfAsync(_manager, home.Resident)).Balance;
        Assert.Equal(writtenOff ? (0, 400) : (300, 0), (balance.Owed, balance.Credit));
        Array.ForEach(both, r => r.Dispose());
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    [Trait("AC", "R-0011.AC-7")]
    [Trait("AC", "R-0011.AC-8")]
    public async Task An_old_debt_is_deactivated_and_made_effective_again()
    {
        var person = await PersonAsync(_manager, "Sample Resident", "09120000801");
        var tenure = await TenureAsync(_manager, Residency(await ApartmentAsync(_host, "1"), First1403, null, person));
        using var payer = await PayerAsync(_host, person, "09120000801");
        var old = (await ChargeAsync(_manager, "Khordad", new(2024, 5, 21), new(2024, 6, 20), await WaterAsync(400, buffer: 10))).Charge.Id;
        var recent = await AbanAsync(1_000);
        var before = await TrialBalanceAsync();

        await AssertRefusedAsync(await ChangeAsync(tenure, "deactivate", recent), HttpStatusCode.Conflict, "payments.debt_too_recent");
        await AssertRefusedAsync(await ChangeAsync(tenure, "reactivate", old), HttpStatusCode.Conflict, "payments.debt_not_deactivated");
        await AssertRefusedAsync(await ChangeAsync(0, "deactivate", old), HttpStatusCode.NotFound, "http.not_found");
        await AssertFieldsAsync(await PostAsync($"{Debts}/{tenure}/deactivate", new ChangeDebtStatusRequest(" ", 0)), "reason: validation.required", "chargeId: validation.unknown_reference");
        var account = await _manager.PostOkAsync<PayerAccount>($"{Debts}/{tenure}/deactivate", new ChangeDebtStatusRequest("Lost cause", old), Guid.NewGuid());

        Assert.Equal((1_000, 440), (account.Balance.Owed, account.Balance.Deactivated));
        var debt = account.Debts[0];
        Assert.Equal((440, false, "Lost cause", false), (debt.Amount, debt.IsOverdue, debt.Deactivation!.Reason, string.IsNullOrEmpty(debt.Deactivation.By)));
        Assert.Null(account.Debts[1].Deactivation);
        Assert.Equal(before, await TrialBalanceAsync());
        Assert.Equal([(tenure, 440)], (await ShownAsync(PayersShown.Deactivated)).Items.Select(i => (i.Payer.TenureId, i.Deactivated)));
        await AssertRefusedAsync(await ChangeAsync(tenure, "deactivate", old), HttpStatusCode.Conflict, "payments.debt_deactivated");
        Assert.True(await AuditedAsync(_host, "payments.debt_deactivated"));

        // The debtor does not see it, and it takes neither payment, claim nor credit.
        var own = Assert.Single(await payer.GetOkAsync<IReadOnlyList<PayerAccount>>(Own));
        Assert.Equal((1_000, 0, recent), (own.Balance.Owed, own.Balance.Deactivated, Assert.Single(own.Debts).Debt.ChargeId));
        await AssertFieldsAsync(await PostAsync(PaymentsPath, Transfer(tenure, 10, new PaymentSplit(10, old))), "split[0].amount: payments.more_than_open");
        await AssertFieldsAsync(await PostAsync(Claims, Paid(tenure, 10, new Contracts.Payments.ClaimedDebt(old))), "for[0]: validation.unknown_reference");
        var paid = await PayAsync(_manager, tenure, 1_100);
        Assert.Equal((100, recent), (paid.Payment.Credit, Assert.Single(paid.Payment.For).ChargeId));
        await AssertRefusedAsync(await PostAsync(Credit + "/apply", new ApplyCreditRequest(tenure)), HttpStatusCode.Conflict, "payments.no_usable_credit");
        Assert.Equal(0, await FindingsAsync(_host));

        // One that left with nothing but a deactivated debt is settled.
        await _manager.PostOkAsync<CreditUse>(Credit + "/refund", new RefundCreditRequest(tenure, Today, 100, MoneyAccountKind.Bank), Guid.NewGuid());
        await EndAsync(_manager, tenure, LastDay);
        Assert.Empty((await ShownAsync(PayersShown.Former)).Items);
        Assert.Empty((await ShownAsync(PayersShown.All)).Items);

        account = await _manager.PostOkAsync<PayerAccount>($"{Debts}/{tenure}/reactivate", new ChangeDebtStatusRequest("Found again", old), Guid.NewGuid());
        Assert.Equal((440, 440, 0), (account.Balance.Owed, account.Balance.Overdue, account.Balance.Deactivated));
        Assert.Null(account.Debts[0].Deactivation);
        Assert.Single((await ShownAsync(PayersShown.Former)).Items);
        Assert.True(await AuditedAsync(_host, "payments.debt_reactivated"));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task What_was_written_off_never_changes_and_what_differs_is_found()
    {
        var home = await HomeAsync(_manager, "1");
        var old = (await ChargeAsync(_manager, "Khordad", new(2024, 5, 21), new(2024, 6, 20), await WaterAsync(400))).Charge.Id;
        await EndAsync(_manager, home.Resident, LastDay);
        await FillReserveAsync(_manager, 1_000);
        await WriteOffOkAsync(home.Resident, 300);
        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{home.Resident}/deactivate", new ChangeDebtStatusRequest("Old", old), Guid.NewGuid());

        foreach (var table in new[] { "WriteOffPart", "DebtStatusChange" })
        {
            await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync($"""UPDATE "Payments"."{table}" SET "TenantId" = "TenantId" """));
            await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync($"""DELETE FROM "Payments"."{table}" WHERE "Id" > 0"""));
        }

        Assert.Equal(0, await FindingsAsync(_host));
        await ExecuteAsync("""UPDATE "Charges"."Obligation" SET "WrittenOffAmount" = 299""");
        Assert.Equal(["debts_differ", "written_off_differs"], await RulesAsync());
        await ExecuteAsync("""UPDATE "Charges"."Obligation" SET "WrittenOffAmount" = 300""");

        Task<int> ExecuteAsync(string sql) => _host.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(sql, _token));

        async Task<IEnumerable<string>> RulesAsync()
        {
            await using var scope = _host.Factory.Services.CreateAsyncScope();
            var building = await _host.WithDbAsync(db => db.Tenants.Select(t => t.Id).SingleAsync(_token));
            using (scope.ServiceProvider.GetRequiredService<TenantScope>().Visit(building))
            {
                return (await scope.ServiceProvider.GetRequiredService<LedgerConsistency>().CheckAsync(_token)).Select(f => f.Rule).Order();
            }
        }
    }

    private async Task<long> AbanAsync(long rials, decimal buffer = 0, long? block = null) =>
        (await ChargeAsync(_manager, "Aban", FirstOfAban, LastOfAban, await WaterAsync(rials, buffer) with { BlockId = block })).Charge.Id;

    private async Task<SaveChargeLine> WaterAsync(long rials, decimal buffer = 0) =>
        new(await CategoryAsync(_manager, "Water"), rials, Settings: Split(SplitMethod.Equal, buffer: buffer));

    private async Task<long> MoneyOfAsync(FundCode fund) => (await MoneyAsync(_manager)).Funds.SingleOrDefault(f => f.Fund == fund)?.Bank ?? 0;

    private async Task<IReadOnlyList<(string, FundCode, long, long)>> TrialBalanceAsync() =>
        [.. (await _manager.GetOkAsync<TrialBalanceResponse>($"{LedgerReports}/trial-balance?from={First1403:yyyy-MM-dd}&to={Today:yyyy-MM-dd}")).Items.Select(i => (i.AccountCode, i.Fund, i.Debit, i.Credit))];

    private Task<PayerBalanceList> ShownAsync(PayersShown show) => _manager.GetOkAsync<PayerBalanceList>($"{Debts}?show={show}");

    private Task<HttpResponseMessage> PostAsync(string path, object? body) => _manager.PostAsync(path, body, idempotencyKey: Guid.NewGuid());

    private Task<HttpResponseMessage> WriteOffAsync(long tenure, long rials) => PostAsync(WriteOffs, new WriteOffRequest(tenure, Today, rials, "Left"));

    private Task<WriteOffDetails> WriteOffOkAsync(long tenure, long rials) =>
        _manager.PostOkAsync<WriteOffDetails>(WriteOffs, new WriteOffRequest(tenure, Today, rials, "Left"), Guid.NewGuid());

    private Task<HttpResponseMessage> ChangeAsync(long tenure, string action, long charge) =>
        PostAsync($"{Debts}/{tenure}/{action}", new ChangeDebtStatusRequest("Old", charge));

    private async Task<long> ClaimAsync(SendClaimRequest claim) => (await _manager.PostOkAsync<ClaimDetails>(Claims, claim, Guid.NewGuid())).Claim.Id;
}
