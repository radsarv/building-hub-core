using System.Net;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Domain.Access;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using BuildingHub.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;
using static BuildingHub.Integration.Tests.Treasury.TreasuryData;

namespace BuildingHub.Integration.Tests.Payments;

/// <summary>Who sees and sends which claims (R-0004 FR-3 and FR-5, R-0010, R-0017 AC-3, R-0029 FR-20).</summary>
public sealed class ClaimAccessTests(DatabaseFixture database)
{
    [Fact]
    [Trait("AC", "R-0017.AC-3")]
    public async Task Payers_see_their_own_tenures_only_co_owners_and_former_residents_included()
    {
        await using var host = await StartAsync(database);
        using var manager = await ManagerAsync(host);
        var people = new List<long>();
        foreach (var i in Enumerable.Range(1, 4))
        {
            people.Add(await PersonAsync(manager, $"Sample Payer{i}", $"0912000070{i}"));
        }

        // The first two own apartment 8 together; the third left it and the fourth lives in it now.
        var eight = await ApartmentAsync(host, "8");
        var ownership = await TenureAsync(manager, Ownership(eight, First1403, new CoOwnerShare(people[0], 50), new CoOwnerShare(people[1], 50)));
        var former = await TenureAsync(manager, Residency(eight, First1403, First1405.AddDays(-1), people[2]));
        var residency = await TenureAsync(manager, Residency(eight, First1405, null, people[3]));
        var clients = new List<ApiClient>();
        foreach (var i in Enumerable.Range(1, 4))
        {
            clients.Add(await PayerAsync(host, people[i - 1], $"0912000070{i}"));
        }

        var (owner, coOwner, left, resident) = (clients[0], clients[1], clients[2], clients[3]);
        var receipt = await owner.UploadOkAsync(SampleImages.Pdf(), "receipt.pdf");
        var claim = await SendAsync(owner, Paid(ownership, 100) with { ReceiptFileId = receipt.Id, ReceiptText = "Bank message" });
        var late = await SendAsync(left, Paid(former, 70));
        var receiptOfManager = await manager.UploadOkAsync(SampleImages.Pdf(), "statement.pdf");
        await PayAsync(manager, Transfer(former, 30) with { Note = "Private note", ReceiptFileId = receiptOfManager.Id });

        // Both owners see it with its receipt; only the one who sent it withdraws it.
        var seen = await coOwner.GetOkAsync<OwnClaim>($"{Own}/claims/{claim.Id}");
        Assert.Equal((false, ClaimActor.Payer, null, "Bank message"), (seen.CanWithdraw, seen.History[0].By, seen.History[0].Name, seen.ReceiptText));
        await AssertRefusedAsync(await WithdrawAsync(coOwner, claim.Id), HttpStatusCode.Forbidden, "payments.claim_not_sender");
        await AssertFileAsync(HttpStatusCode.OK, receipt.Id, owner, coOwner, manager);
        await AssertFileAsync(HttpStatusCode.NotFound, receipt.Id, left, resident);
        await AssertFileAsync(HttpStatusCode.NotFound, receiptOfManager.Id, left);

        // Residents before and after see and send nothing of each other or of the owners.
        foreach (var (client, tenure, claims) in new[] { (owner, ownership, 1), (coOwner, ownership, 1), (left, former, 1), (resident, residency, 0) })
        {
            Assert.Equal([tenure], (await client.GetOkAsync<IReadOnlyList<PayerAccount>>(Own)).Select(a => a.Balance.Payer.TenureId));
            Assert.Equal(claims, (await client.GetOkAsync<PagedList<OwnClaim>>(Own + "/claims")).Total);
        }

        await AssertRefusedAsync(await resident.GetAsync($"{Own}/claims/{claim.Id}"), HttpStatusCode.NotFound, "http.not_found");
        await AssertRefusedAsync(await WithdrawAsync(resident, late.Id), HttpStatusCode.NotFound, "http.not_found");
        Assert.Equal(0, (await resident.GetOkAsync<PagedList<OwnClaim>>($"{Own}/claims?tenureId={former}")).Total);
        Assert.Equal(0, (await resident.GetOkAsync<PagedList<OwnPayment>>($"{Own}/payments?tenureId={former}")).Total);
        foreach (var tenure in new[] { ownership, former })
        {
            await AssertFieldsAsync(await resident.PostAsync(Own + "/claims", Paid(tenure, 1), idempotencyKey: Guid.NewGuid()), "tenureId: validation.unknown_reference");
        }

        var payment = Assert.Single((await left.GetOkAsync<PagedList<OwnPayment>>(Own + "/payments")).Items);
        Assert.Equal((former, 30, 30, null, null), (payment.TenureId, payment.Amount, payment.Credit, payment.ClaimId, payment.ReversedOn));

        // The manager's side is not theirs.
        foreach (var path in new[] { Claims, $"{Claims}/{claim.Id}", PaymentsPath, Debts })
        {
            await AssertRefusedAsync(await owner.GetAsync(path), HttpStatusCode.Forbidden, "access.forbidden_role");
        }

        foreach (var (path, body) in new (string, object?)[]
        {
            (Claims, Paid(ownership, 1)), ($"{Claims}/{claim.Id}/approve", new ApproveClaimRequest()), ($"{Claims}/{claim.Id}/reject", new RejectClaimRequest("No")), ($"{Claims}/{claim.Id}/withdraw", null),
        })
        {
            await AssertRefusedAsync(await owner.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Forbidden, "access.forbidden_role");
        }

        clients.ForEach(c => c.Dispose());

        static async Task AssertFileAsync(HttpStatusCode status, long file, params ApiClient[] readers)
        {
            foreach (var reader in readers)
            {
                using var response = await reader.GetAsync($"{BuildingRoot}/files/{file}");
                Assert.Equal(status, response.StatusCode);
            }
        }
    }

    [Fact]
    public async Task The_manager_reviews_the_auditor_and_the_administrator_read_and_others_see_nothing()
    {
        await using var host = await StartAsync(database);
        using var manager = await ManagerAsync(host);
        var home = await HomeAsync(manager, "1");
        var receipt = await manager.UploadOkAsync(SampleImages.Pdf(), "receipt.pdf");
        var send = Paid(home.Resident, 100) with { ReceiptFileId = receipt.Id };
        var claim = (await manager.PostOkAsync<ClaimDetails>(Claims, send, Guid.NewGuid())).Claim.Id;
        await StaffAccounts.CreateAsync(host, "auditor", Role.Auditor);
        await StaffAccounts.CreateAsync(host, "plainuser", null);
        using var auditor = await StaffAccounts.SignInAsync(host, "auditor", StaffAccounts.Password);
        using var admin = await StaffAccounts.SignInAsync(host, "admin", SetupData.AdminPassword);
        using var plain = await StaffAccounts.SignInAsync(host, "plainuser", StaffAccounts.Password);
        using var anonymous = host.CreateClient();

        foreach (var path in new[] { Claims, $"{Claims}/{claim}", $"{BuildingRoot}/files/{receipt.Id}" })
        {
            foreach (var (client, status) in new[]
            {
                (manager, HttpStatusCode.OK), (auditor, HttpStatusCode.OK), (admin, HttpStatusCode.OK), (plain, HttpStatusCode.NotFound), (anonymous, HttpStatusCode.Unauthorized),
            })
            {
                using var response = await client.GetAsync(path);
                Assert.True(status == response.StatusCode, $"{path}: {(int)response.StatusCode}");
            }
        }

        foreach (var (path, body) in new (string, object?)[]
        {
            (Claims, send), ($"{Claims}/{claim}/approve", new ApproveClaimRequest()), ($"{Claims}/{claim}/reject", new RejectClaimRequest("No")), ($"{Claims}/{claim}/withdraw", null),
        })
        {
            await AssertRefusedAsync(await auditor.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Forbidden, "access.forbidden_role");
            await AssertRefusedAsync(await admin.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Forbidden, "tenancy.building_read_only");
            await AssertRefusedAsync(await plain.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.NotFound, "tenancy.building_not_found");
        }

        // Without a tenure of their own nobody has an "own" side, whatever they manage or audit.
        foreach (var client in new[] { manager, auditor, admin })
        {
            foreach (var path in new[] { Own, Own + "/claims", $"{Own}/claims/{claim}", Own + "/payments", Own + "/claim-form" })
            {
                await AssertRefusedAsync(await client.GetAsync(path), HttpStatusCode.Forbidden, "access.forbidden_role");
            }
        }
    }

    [Fact]
    public async Task A_claim_of_the_managers_own_apartment_is_marked()
    {
        await using var host = await StartAsync(database);
        using var first = await ManagerAsync(host);
        var home = await HomeAsync(first, "1", lived: false);
        var party = await PersonAsync(first, "Sample Manager");
        var tenure = await TenureAsync(first, Residency(home.Id, First1403, null, party));
        await LinkAsync(host, party, await host.WithDbAsync(db => db.ManagementTerms.Where(t => t.EndedAt == null).Select(t => t.UserId).SingleAsync(TestContext.Current.CancellationToken)));
        using var manager = await ManagerAsync(host);

        var own = await SendAsync(manager, Paid(tenure, 100));
        var other = (await manager.PostOkAsync<ClaimDetails>(Claims, Paid(home.Owner, 100), Guid.NewGuid())).Claim;
        var waiting = (await manager.GetOkAsync<ClaimList>(Claims)).Items.ToDictionary(c => c.Id, c => (c.IsOwn, c.IsRecordedByManager));
        Assert.Equal(((true, false), (false, true)), (waiting[own.Id], waiting[other.Id]));

        Assert.True((await manager.PostOkAsync<ClaimDetails>($"{Claims}/{own.Id}/approve", new ApproveClaimRequest(), Guid.NewGuid())).Claim.IsOwn);
        Assert.False((await manager.PostOkAsync<ClaimDetails>($"{Claims}/{other.Id}/approve", new ApproveClaimRequest(), Guid.NewGuid())).Claim.IsOwn);
    }

    [Fact]
    public async Task The_form_shows_the_account_to_pay_into_with_the_numbers_that_are_recorded()
    {
        await using var host = await StartAsync(database, bankAccount: false);
        using var manager = await ManagerAsync(host);
        var home = await HomeAsync(manager, "1", lived: false);
        var person = await PersonAsync(manager, "Sample Resident", "09120000801");
        await TenureAsync(manager, Residency(home.Id, First1403, null, person));
        using var payer = await PayerAsync(host, person, "09120000801");
        Assert.Equal(new ClaimForm(null, true), await payer.GetOkAsync<ClaimForm>(Own + "/claim-form"));

        await AddAccountAsync(host, manager);

        var form = await payer.GetOkAsync<ClaimForm>(Own + "/claim-form");
        Assert.Equal(("1002003001", IbanA, null), (form.Account?.AccountNumber, form.Account?.Iban, form.Account?.CardNumber));
        Assert.Equal(["Sample Holder"], form.Account!.HolderNames);
        Assert.False(string.IsNullOrEmpty(form.Account.BankNameFa));
        await AssertRefusedAsync(await payer.GetAsync(Accounts), HttpStatusCode.Forbidden, "access.forbidden_role");
    }

    [Fact]
    public async Task Nothing_is_claimed_before_the_books_start()
    {
        await using var host = await NotStartedAsync(database);
        using var manager = await ManagerAsync(host);
        var home = await HomeAsync(manager, "1");

        await AssertRefusedAsync(await manager.PostAsync(Claims, Paid(home.Resident, 1), idempotencyKey: Guid.NewGuid()), HttpStatusCode.Conflict, "ledger.books_not_started");
    }

    private static Task<OwnClaim> SendAsync(ApiClient payer, SendClaimRequest claim) => payer.PostOkAsync<OwnClaim>(Own + "/claims", claim, Guid.NewGuid());

    private static Task<HttpResponseMessage> WithdrawAsync(ApiClient payer, long claim) => payer.PostAsync($"{Own}/claims/{claim}/withdraw", null, idempotencyKey: Guid.NewGuid());
}
