using System.Data.Common;
using System.Net;
using BuildingHub.Application.Ledger;
using BuildingHub.Application.Tenancy;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Reports;
using BuildingHub.Contracts.Rules;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Integration.Tests.Infrastructure;
using BuildingHub.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Payments;

/// <summary>A former resident's debts moved to the owner or offered to the new resident (R-0011 FR-8, FR-9), and the debt status
/// between owner and resident (R-0004 FR-10). Runs on both engines. Synthetic data only.</summary>
public sealed class DebtMoveTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string OwnerPhone = "09120000801";
    private const string NextPhone = "09120000802";

    private static readonly ReverseRecordRequest Wrong = new(Today, "Wrong");

    // Aban 1405, and the day the resident left within it.
    private static readonly DateOnly FirstOfAban = new(2026, 10, 23);
    private static readonly DateOnly LastOfAban = new(2026, 11, 21);
    private static readonly DateOnly LastDay = new(2026, 11, 11);

    private readonly CancellationToken _token = TestContext.Current.CancellationToken;
    private AppHost _host = null!;
    private ApiClient _manager = null!;
    private long _apartment;
    private long _owner;
    private long _left;
    private long _ownerPerson;

    public async ValueTask InitializeAsync()
    {
        _host = await StartAsync(database);
        _manager = await ManagerAsync(_host);
        _apartment = await ApartmentAsync(_host, "1");
        _ownerPerson = await PersonAsync(_manager, "Sample Owner", OwnerPhone);
        _owner = await TenureAsync(_manager, Ownership(_apartment, First1403, new CoOwnerShare(_ownerPerson, 100)));
        _left = await TenureAsync(_manager, Residency(_apartment, First1403, null, await PersonAsync(_manager, "Former Resident")));
    }

    public async ValueTask DisposeAsync()
    {
        _manager.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    [Trait("AC", "R-0011.AC-4")]
    [Trait("AC", "R-0011.AC-5")]
    [Trait("AC", "R-0004.AC-5")]
    public async Task What_a_resident_left_unpaid_moves_to_the_owner()
    {
        // One charge has a line of the resident and one of the owner.
        var charge = await AbanAsync(3_000, ofOwner: 700);
        var paid = await PayAsync(_manager, _left, 1_000);
        await AssertRefusedAsync(await MoveRawAsync(MoveReceiver.Owner), HttpStatusCode.Conflict, "payments.residency_not_ended");
        await AssertFieldsAsync(await PostAsync(Moves, new MoveDebtsRequest(_owner, MoveReceiver.Owner, " ")), "reason: validation.required", "tenureId: validation.not_applicable");
        await EndAsync(_manager, _left, LastDay);
        await AssertRefusedAsync(await MoveRawAsync(MoveReceiver.Resident), HttpStatusCode.Conflict, "payments.no_receiver");
        var next = await NextAsync();
        using var owner = await PayerAsync(_host, _ownerPerson, OwnerPhone);
        using var resident = await PayerAsync(_host, next.Person, NextPhone);

        // The owner sees what each resident owes, the next resident only what the owner does.
        Assert.Equal(
            [(_owner, TenureKind.Residency, LastDay.AddDays(1), null, 0L, 0L, null), (_owner, TenureKind.Residency, First1403, LastDay, 2_000L, 2_000L, DueOfAban)],
            await OtherSideAsync(owner));
        Assert.Equal([(next.Tenure, TenureKind.Ownership, null, null, 700L, 700L, DueOfAban)], await OtherSideAsync(resident));

        var targets = await _manager.GetOkAsync<MoveTargets>($"{Debts}/{_left}/move-targets");
        Assert.Equal((2_000, _owner, next.Tenure), (targets.Amount, targets.Owner!.TenureId, targets.Resident!.TenureId));
        var receivables = await ReceivablesAsync();
        var key = Guid.NewGuid();
        var request = new MoveDebtsRequest(_left, MoveReceiver.Owner, "Left without paying");
        var move = await _manager.PostOkAsync<DebtMoveDetails>(Moves, request, key);

        Assert.Equal((DebtMoveStatus.ToOwner, 2_000, Today, "Left without paying"), (move.Status, move.Amount, move.MovedOn, move.Reason));
        Assert.Equal((_left, null, _owner), (move.From.TenureId, move.Asked?.TenureId, move.To!.TenureId));
        Assert.Equal((charge, 2_000), (Assert.Single(move.Lines).Debt.ChargeId, move.Lines[0].Amount));
        Assert.Equal(
            [("1200", FundCode.ResidentOperating, 0, 2_000), ("1210", FundCode.ResidentOperating, 2_000, 0)], (await LinesAsync(_manager, move.JournalEntryId!.Value)).Order());
        Assert.Equal(move.Id, (await _manager.PostOkAsync<DebtMoveDetails>(Moves, request, key)).Id);
        Assert.Equal(receivables, await ReceivablesAsync());
        var before = await AccountOfAsync(_manager, _left);
        Assert.Equal((0, 3_000, 1_000, 2_000), (before.Balance.Owed, before.Debts[0].Amount, before.Debts[0].Paid, before.Debts[0].Moved));
        Assert.True(await AuditedAsync(_host, "payments.debt_moved"));
        Assert.Equal(0, await FindingsAsync(_host));

        // The owner sees where it came from, apart from their own share of the same charge.
        var own = Assert.Single(await owner.GetOkAsync<IReadOnlyList<PayerAccount>>(Own));
        Assert.Equal((2_700, 2_700), (own.Balance.Owed, own.Balance.Overdue));
        Assert.Equal([(charge, null, 700L), (charge, (long?)move.Id, 2_000L)], own.Debts.Select(d => (d.Debt.ChargeId!.Value, d.Debt.MoveId, d.Amount)).OrderBy(d => d.MoveId));
        var moved = own.Debts.Single(d => d.Debt.MoveId is not null);
        Assert.Equal((new DebtOrigin(Today, FirstOfAban, LastDay, LastDay), DueOfAban, 0), (moved.Origin, moved.DueDate, moved.Paid));
        Assert.Null(own.Debts.Single(d => d.Debt.MoveId is null).Origin);
        foreach (var path in new[] { Own, Own + "/other-side", Own + "/payments" })
        {
            using var response = await owner.GetAsync(path);
            var text = await response.Content.ReadAsStringAsync(_token);
            Assert.DoesNotContain("Former Resident", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Left without paying", text, StringComparison.Ordinal);
        }

        // Each of the two is paid by its own name.
        await AssertFieldsAsync(await PostAsync(PaymentsPath, Transfer(_owner, 800, new PaymentSplit(701, charge))), "split[0].amount: payments.more_than_open");
        var part = await PayAsync(_manager, Transfer(_owner, 500, new PaymentSplit(500, charge, MoveId: move.Id)));
        Assert.Equal(move.Id, Assert.Single(part.Payment.For).MoveId);
        await AssertRefusedAsync(await PostAsync($"{Moves}/{move.Id}/reverse", Wrong), HttpStatusCode.Conflict, "payments.moved_debt_settled");
        await TakeBackAsync(_manager, part);
        var claim = await _manager.PostOkAsync<ClaimDetails>(Claims, Paid(_owner, 100, new ClaimedDebt(charge, null, move.Id)), Guid.NewGuid());
        Assert.Equal(move.Id, Assert.Single(claim.For).MoveId);
        await AssertRefusedAsync(await PostAsync($"{Moves}/{move.Id}/reverse", Wrong), HttpStatusCode.Conflict, "payments.claim_pending");
        await _manager.PostOkAsync<ClaimDetails>($"{Claims}/{claim.Claim.Id}/withdraw", null, Guid.NewGuid());

        // The charge stands while a debt of it is moved.
        await TakeBackAsync(_manager, paid);
        using (var refused = await PostAsync($"{Batches}/{charge}/reverse", Wrong))
        {
            var problem = await ApiClient.AssertProblemAsync(refused, HttpStatusCode.Conflict, "charges.batch_has_moved_debts");
            Assert.Equal("1", problem.GetProperty("apartments")[0].GetString());
        }

        var back = await _manager.PostOkAsync<DebtMoveDetails>($"{Moves}/{move.Id}/reverse", Wrong, Guid.NewGuid());
        Assert.Equal(("Wrong", 2_000, false), (back.Reversal!.Reason, back.Amount, string.IsNullOrEmpty(back.ReversedBy)));
        Assert.Equal((3_000, 700), (await OwedAsync(_left), await OwedAsync(_owner)));
        await AssertRefusedAsync(await PostAsync($"{Moves}/{move.Id}/reverse", Wrong), HttpStatusCode.Conflict, "ledger.already_reversed");
        Assert.True(await AuditedAsync(_host, "payments.debt_move_reversed"));
        Assert.Equal(0, await FindingsAsync(_host));

        // What was taken back can move again, and the charge is reversed once nothing is moved.
        var again = await MoveAsync(MoveReceiver.Owner);
        Assert.Equal((3_000, 0), (again.Amount, await OwedAsync(_left)));
        await _manager.PostOkAsync<DebtMoveDetails>($"{Moves}/{again.Id}/reverse", Wrong, Guid.NewGuid());
        await _manager.PostOkAsync<ChargeDetails>($"{Batches}/{charge}/reverse", Wrong, Guid.NewGuid());
        Assert.Equal([again.Id, move.Id], (await _manager.GetOkAsync<PagedList<DebtMoveDetails>>($"{Moves}?tenureId={_owner}")).Items.Select(m => m.Id));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("AC", "R-0011.AC-6")]
    public async Task The_new_resident_takes_the_debt_over_or_lets_it_go_to_the_owner(bool accept)
    {
        await AbanAsync(2_000);
        await EndAsync(_manager, _left, LastDay);
        var next = await NextAsync();
        using var resident = await PayerAsync(_host, next.Person, NextPhone);
        using var owner = await PayerAsync(_host, _ownerPerson, OwnerPhone);
        Assert.Empty(await OffersAsync(resident));

        var offer = await MoveAsync(MoveReceiver.Resident);

        Assert.Equal((DebtMoveStatus.Offered, 2_000, next.Tenure, null, null), (offer.Status, offer.Amount, offer.Asked!.TenureId, offer.To, offer.JournalEntryId));
        Assert.Equal((2_000, 0, 0), (await OwedAsync(_left), await OwedAsync(next.Tenure), await OwedAsync(_owner)));
        await AssertRefusedAsync(await MoveRawAsync(MoveReceiver.Owner), HttpStatusCode.Conflict, "payments.move_waiting");
        await AssertRefusedAsync(await PostAsync($"{Moves}/{offer.Id}/reverse", Wrong), HttpStatusCode.Conflict, "payments.move_not_made");

        // Some of it is paid meanwhile, so less is asked for.
        await PayAsync(_manager, _left, 500);
        var seen = Assert.Single(await OffersAsync(resident));
        Assert.Equal((offer.Id, next.Tenure, Today, LastDay, 1_500), (seen.Id, seen.TenureId, seen.AskedOn, seen.LeftOn, seen.Amount));
        var debt = Assert.Single(seen.Debts);
        Assert.Equal(("Aban", FirstOfAban, LastDay, DueOfAban, true, 1_500), (debt.Name, debt.From, debt.To, debt.DueDate, debt.IsOverdue, debt.Amount));
        Assert.Equal((DebtKind.Charge, "Water", 1_500), (Assert.Single(debt.Lines).Kind, debt.Lines[0].Category!.NameEn, debt.Lines[0].Amount));
        using (var response = await resident.GetAsync(Own + "/offers"))
        {
            var text = await response.Content.ReadAsStringAsync(_token);
            Assert.DoesNotContain("Former Resident", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Left", text, StringComparison.Ordinal);
        }

        // Only who was asked answers, with a plain yes or no.
        var path = $"{Own}/offers/{offer.Id}/answer";
        Assert.Empty(await OffersAsync(owner));
        await AssertRefusedAsync(await owner.PostAsync(path, new AnswerDebtOfferRequest(accept), idempotencyKey: Guid.NewGuid()), HttpStatusCode.NotFound, "http.not_found");
        await AssertFieldsAsync(await resident.PostAsync(path, new AnswerDebtOfferRequest(null), idempotencyKey: Guid.NewGuid()), "accept: validation.required");
        var claim = (await _manager.PostOkAsync<ClaimDetails>(Claims, Paid(_left, 50), Guid.NewGuid())).Claim.Id;
        await AssertRefusedAsync(await resident.PostAsync(path, new AnswerDebtOfferRequest(accept), idempotencyKey: Guid.NewGuid()), HttpStatusCode.Conflict, "payments.claim_pending");
        await _manager.PostOkAsync<ClaimDetails>($"{Claims}/{claim}/withdraw", null, Guid.NewGuid());
        var key = Guid.NewGuid();
        var answer = await resident.PostOkAsync<OwnDebtOfferAnswer>(path, new AnswerDebtOfferRequest(accept), key);

        Assert.Equal(new OwnDebtOfferAnswer(offer.Id, accept, accept ? 1_500 : 0), answer);
        Assert.Equal(answer, await resident.PostOkAsync<OwnDebtOfferAnswer>(path, new AnswerDebtOfferRequest(accept), key));
        Assert.Equal((0, accept ? 1_500 : 0, accept ? 0 : 1_500), (await OwedAsync(_left), await OwedAsync(next.Tenure), await OwedAsync(_owner)));
        await AssertRefusedAsync(await resident.PostAsync(path, new AnswerDebtOfferRequest(!accept), idempotencyKey: Guid.NewGuid()), HttpStatusCode.Conflict, "payments.move_answered");
        Assert.Empty(await OffersAsync(resident));
        var ended = await _manager.GetOkAsync<DebtMoveDetails>($"{Moves}/{offer.Id}");
        Assert.Equal((accept ? DebtMoveStatus.Accepted : DebtMoveStatus.Denied, 1_500, false), (ended.Status, ended.Amount, ended.End!.IsRecordedByManager));
        Assert.Equal(accept ? next.Tenure : _owner, ended.To!.TenureId);
        Assert.True(await AuditedAsync(_host, "payments.debt_offered"));
        Assert.True(await AuditedAsync(_host, "payments.debt_offer_answered", "Resident"));
        Assert.Equal(0, await FindingsAsync(_host));

        if (accept)
        {
            // Who took it over and leaves too: it moves on, with the days of who owed it first.
            await EndAsync(_manager, next.Tenure, Today.AddDays(-1));
            await _manager.PostOkAsync<DebtMoveDetails>(Moves, new MoveDebtsRequest(next.Tenure, MoveReceiver.Owner, "Left too"), Guid.NewGuid());
            var debts = (await AccountOfAsync(_manager, _owner)).Debts;
            Assert.Equal((1_500, new DebtOrigin(Today, FirstOfAban, LastDay, Today.AddDays(-1))), (Assert.Single(debts).Amount, debts[0].Origin));
            await AssertRefusedAsync(await PostAsync($"{Moves}/{offer.Id}/reverse", Wrong), HttpStatusCode.Conflict, "payments.moved_debt_settled");
            Assert.Equal(0, await FindingsAsync(_host));
        }
    }

    [Fact]
    public async Task The_manager_withdraws_an_offer_or_records_its_answer()
    {
        await AbanAsync(2_000);
        await EndAsync(_manager, _left, LastDay);
        var next = await TenureAsync(_manager, Residency(_apartment, LastDay.AddDays(1)));
        var waiting = (await _manager.PostOkAsync<ClaimDetails>(Claims, Paid(_left, 50), Guid.NewGuid())).Claim.Id;
        await AssertRefusedAsync(await MoveRawAsync(MoveReceiver.Resident), HttpStatusCode.Conflict, "payments.claim_pending");
        await _manager.PostOkAsync<ClaimDetails>($"{Claims}/{waiting}/withdraw", null, Guid.NewGuid());

        var first = await MoveAsync(MoveReceiver.Resident);
        await AssertFieldsAsync(await PostAsync($"{Moves}/{first.Id}/withdraw", new WithdrawMoveRequest("")), "reason: validation.required");
        var withdrawn = await _manager.PostOkAsync<DebtMoveDetails>($"{Moves}/{first.Id}/withdraw", new WithdrawMoveRequest("Agreed otherwise"), Guid.NewGuid());
        Assert.Equal((DebtMoveStatus.Withdrawn, "Agreed otherwise", 2_000), (withdrawn.Status, withdrawn.End!.Note, withdrawn.Amount));
        Assert.True(await AuditedAsync(_host, "payments.debt_offer_withdrawn"));

        var second = await MoveAsync(MoveReceiver.Resident);
        var path = $"{Moves}/{second.Id}/answer";
        await AssertFieldsAsync(await PostAsync(path, new RecordMoveAnswerRequest(null, "Yes")), "accept: validation.required");
        await AssertFieldsAsync(await PostAsync(path, new RecordMoveAnswerRequest(true)), "note: validation.required");
        await AssertRefusedAsync(await PostAsync($"{Moves}/0/answer", new RecordMoveAnswerRequest(true, "Yes")), HttpStatusCode.NotFound, "http.not_found");
        var file = await _manager.UploadOkAsync(SampleImages.Pdf(), "signed.pdf");
        var answered = await _manager.PostOkAsync<DebtMoveDetails>(path, new RecordMoveAnswerRequest(true, null, file.Id), Guid.NewGuid());

        Assert.Equal((DebtMoveStatus.Accepted, true, "signed.pdf", next), (answered.Status, answered.End!.IsRecordedByManager, answered.End.File!.Name, answered.To!.TenureId));
        Assert.Equal((0, 2_000), (await OwedAsync(_left), await OwedAsync(next)));
        await AssertRefusedAsync(await PostAsync($"{Moves}/{second.Id}/withdraw", new WithdrawMoveRequest("Late")), HttpStatusCode.Conflict, "payments.move_answered");
        await AssertRefusedAsync(await MoveRawAsync(MoveReceiver.Owner), HttpStatusCode.Conflict, "payments.debt_settled");
        Assert.Equal([second.Id, first.Id], (await _manager.GetOkAsync<PagedList<DebtMoveDetails>>(Moves)).Items.Select(m => m.Id));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task An_answer_that_can_no_longer_move_the_debt()
    {
        await AbanAsync(2_000);
        await EndAsync(_manager, _left, LastDay);
        var next = await NextAsync();
        using var resident = await PayerAsync(_host, next.Person, NextPhone);
        var offer = await MoveAsync(MoveReceiver.Resident);
        var path = $"{Own}/offers/{offer.Id}/answer";

        // Paid by who left: there is nothing to take over, until the payment turns out wrong.
        var paid = await PayAsync(_manager, _left, 2_000);
        Assert.Empty(await OffersAsync(resident));
        await AssertRefusedAsync(await resident.PostAsync(path, new AnswerDebtOfferRequest(true), idempotencyKey: Guid.NewGuid()), HttpStatusCode.Conflict, "payments.debt_settled");
        await TakeBackAsync(_manager, paid);
        Assert.Single(await OffersAsync(resident));

        // Who left too takes nothing over; a no is kept, also when the apartment has no owner.
        await EndAsync(_manager, next.Tenure, Today.AddDays(-1));
        await EndAsync(_manager, _owner, Today.AddDays(-1));
        Assert.Empty(await OffersAsync(resident));
        await AssertRefusedAsync(await resident.PostAsync(path, new AnswerDebtOfferRequest(true), idempotencyKey: Guid.NewGuid()), HttpStatusCode.Conflict, "payments.no_receiver");
        await resident.PostOkAsync<OwnDebtOfferAnswer>(path, new AnswerDebtOfferRequest(false), Guid.NewGuid());
        var denied = await _manager.GetOkAsync<DebtMoveDetails>($"{Moves}/{offer.Id}");
        Assert.Equal((DebtMoveStatus.Denied, null, null, 2_000), (denied.Status, denied.To, denied.JournalEntryId, await OwedAsync(_left)));
        Assert.Empty(await OtherSideAsync(resident));
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task Deactivated_debts_stay_and_a_moved_one_is_deactivated_by_its_own_name()
    {
        var old = (await ChargeAsync(_manager, "Khordad", new(2024, 5, 21), new(2024, 6, 20), new SaveChargeLine(
            await CategoryAsync(_manager, "Water"), 400, Settings: Split(SplitMethod.Equal)))).Charge.Id;
        await AbanAsync(1_000);
        await EndAsync(_manager, _left, LastDay);
        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{_left}/deactivate", new ChangeDebtStatusRequest("Old", old), Guid.NewGuid());
        Assert.Equal(1_000, (await MoveAsync(MoveReceiver.Owner)).Amount);

        await _manager.PostOkAsync<PayerAccount>($"{Debts}/{_left}/reactivate", new ChangeDebtStatusRequest("Found", old), Guid.NewGuid());
        var second = await MoveAsync(MoveReceiver.Owner);
        await AssertFieldsAsync(
            await PostAsync($"{Debts}/{_owner}/deactivate", new ChangeDebtStatusRequest("Old", old)), "chargeId: validation.unknown_reference");
        var account = await _manager.PostOkAsync<PayerAccount>($"{Debts}/{_owner}/deactivate", new ChangeDebtStatusRequest("Old", old, MoveId: second.Id), Guid.NewGuid());
        Assert.Equal((1_000, 400), (account.Balance.Owed, account.Balance.Deactivated));
        Assert.Equal("Old", account.Debts.Single(d => d.Debt.MoveId == second.Id).Deactivation!.Reason);
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task A_payment_and_a_move_at_once_do_not_settle_the_same_rial()
    {
        await AbanAsync(1_000);
        await EndAsync(_manager, _left, LastDay);

        var both = await Task.WhenAll(MoveRawAsync(MoveReceiver.Owner), PostAsync(PaymentsPath, Transfer(_left, 700)));

        Assert.All(both, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var left = (await AccountOfAsync(_manager, _left)).Balance;
        Assert.Equal(0, left.Owed);
        Assert.Equal(left.Credit == 0 ? 300 : 1_000, await OwedAsync(_owner));
        Array.ForEach(both, r => r.Dispose());
        Assert.Equal(0, await FindingsAsync(_host));
    }

    [Fact]
    public async Task What_was_moved_never_changes_and_what_differs_is_found()
    {
        await AbanAsync(1_000);
        await EndAsync(_manager, _left, LastDay);
        await MoveAsync(MoveReceiver.Owner);

        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync("""UPDATE "Payments"."DebtMovePart" SET "Amount" = 1"""));
        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync("""DELETE FROM "Payments"."DebtMovePart" WHERE "Id" > 0"""));
        Assert.Equal(0, await FindingsAsync(_host));
        await ExecuteAsync("""UPDATE "Charges"."Obligation" SET "MovedAmount" = 999 WHERE "MovedAmount" > 0""");
        Assert.Equal(["debts_differ", "moved_differs"], await RulesAsync());
        await ExecuteAsync("""UPDATE "Charges"."Obligation" SET "MovedAmount" = 1000 WHERE "MovedAmount" > 0""");
        await ExecuteAsync("""UPDATE "Payments"."DebtMove" SET "JournalEntryId" = 1""");
        Assert.Equal(["move_differs"], await RulesAsync());
        await ExecuteAsync("""UPDATE "Payments"."DebtMove" SET "JournalEntryId" = 2""");

        Task<int> ExecuteAsync(string sql) => _host.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(sql, _token));

        async Task<IEnumerable<string>> RulesAsync()
        {
            await using var scope = _host.Factory.Services.CreateAsyncScope();
            var building = await _host.WithDbAsync(db => db.Tenants.Select(b => b.Id).SingleAsync(_token));
            using (scope.ServiceProvider.GetRequiredService<TenantScope>().Visit(building))
            {
                return (await scope.ServiceProvider.GetRequiredService<LedgerConsistency>().CheckAsync(_token)).Select(f => f.Rule).Order();
            }
        }
    }

    private static DateOnly DueOfAban => LastOfAban.AddDays(10);

    /// <summary>Charges the apartment for Aban: water to who lived there, and a repair to the owner.</summary>
    private async Task<long> AbanAsync(long rials, long ofOwner = 0)
    {
        var lines = new List<SaveChargeLine> { new(await CategoryAsync(_manager, "Water"), rials, Settings: Split(SplitMethod.Equal)) };
        if (ofOwner > 0)
        {
            lines.Add(new SaveChargeLine(await CategoryAsync(_manager, "Major repairs"), ofOwner, Settings: Split(SplitMethod.Equal)));
        }

        return (await ChargeAsync(_manager, "Aban", FirstOfAban, LastOfAban, [.. lines])).Charge.Id;
    }

    private async Task<(long Person, long Tenure)> NextAsync()
    {
        var person = await PersonAsync(_manager, "Next Resident", NextPhone);
        return (person, await TenureAsync(_manager, Residency(_apartment, LastDay.AddDays(1), null, person)));
    }

    private Task<HttpResponseMessage> PostAsync(string path, object? body) => _manager.PostAsync(path, body, idempotencyKey: Guid.NewGuid());

    private Task<HttpResponseMessage> MoveRawAsync(MoveReceiver to) => PostAsync(Moves, new MoveDebtsRequest(_left, to, "Left"));

    private Task<DebtMoveDetails> MoveAsync(MoveReceiver to) => _manager.PostOkAsync<DebtMoveDetails>(Moves, new MoveDebtsRequest(_left, to, "Left"), Guid.NewGuid());

    private async Task<long> OwedAsync(long tenure) => (await AccountOfAsync(_manager, tenure)).Balance.Owed;

    private static Task<IReadOnlyList<OwnDebtOffer>> OffersAsync(ApiClient client) => client.GetOkAsync<IReadOnlyList<OwnDebtOffer>>(Own + "/offers");

    private static async Task<IEnumerable<(long, TenureKind, DateOnly?, DateOnly?, long, long, DateOnly?)>> OtherSideAsync(ApiClient client) =>
        (await client.GetOkAsync<IReadOnlyList<OtherSide>>(Own + "/other-side"))
            .SelectMany(s => s.Debts, (s, d) => (s.TenureId, d.Kind, d.From, d.To, d.Owed, d.Overdue, d.OldestDueDate));

    /// <summary>What owners and residents together owe each fund by the ledger.</summary>
    private async Task<IReadOnlyList<(FundCode, long)>> ReceivablesAsync() =>
        [.. (await _manager.GetOkAsync<TrialBalanceResponse>($"{LedgerReports}/trial-balance?from={First1403:yyyy-MM-dd}&to={Today:yyyy-MM-dd}")).Items
            .Where(i => i.AccountCode is "1200" or "1210").GroupBy(i => i.Fund).Select(g => (g.Key, g.Sum(i => i.Debit - i.Credit))).Order()];
}
