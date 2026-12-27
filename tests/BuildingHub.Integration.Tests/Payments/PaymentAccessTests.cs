using System.Net;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Access;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using BuildingHub.Tests.Shared;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;
using static BuildingHub.Integration.Tests.People.PeopleData;

namespace BuildingHub.Integration.Tests.Payments;

/// <summary>Who reads and records payments, per role (R-0004 FR-3, R-0011).</summary>
public sealed class PaymentAccessTests(DatabaseFixture database)
{
    [Fact]
    public async Task The_manager_records_the_auditor_and_the_administrator_read_and_others_see_nothing()
    {
        await using var host = await StartAsync(database);
        using var manager = await ManagerAsync(host);
        var home = await HomeAsync(manager, "1");
        var receipt = await manager.UploadOkAsync(SampleImages.Pdf(), "receipt.pdf");
        var pay = Transfer(home.Resident, 100) with { ReceiptFileId = receipt.Id };
        var payment = (await PayAsync(manager, pay)).Payment.Id;
        await StaffAccounts.CreateAsync(host, "auditor", Role.Auditor);
        await StaffAccounts.CreateAsync(host, "plainuser", null);
        using var auditor = await StaffAccounts.SignInAsync(host, "auditor", StaffAccounts.Password);
        using var admin = await StaffAccounts.SignInAsync(host, "admin", SetupData.AdminPassword);
        using var plain = await StaffAccounts.SignInAsync(host, "plainuser", StaffAccounts.Password);
        using var anonymous = host.CreateClient();

        foreach (var path in new[] { PaymentsPath, $"{PaymentsPath}/{payment}", Debts, $"{Debts}/{home.Resident}" })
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

        using (var file = await auditor.GetAsync($"{BuildingRoot}/files/{receipt.Id}"))
        {
            Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        }

        foreach (var (path, body) in new (string, object)[] { (PaymentsPath, pay), ($"{PaymentsPath}/{payment}/reverse", new ReverseRecordRequest(Today, "Wrong")) })
        {
            await AssertRefusedAsync(await auditor.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Forbidden, "access.forbidden_role");
            await AssertRefusedAsync(await admin.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Forbidden, "tenancy.building_read_only");
            await AssertRefusedAsync(await plain.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.NotFound, "tenancy.building_not_found");
        }
    }

    [Fact]
    public async Task Only_the_manager_uses_credit_and_the_file_of_a_refund_is_for_the_readers()
    {
        await using var host = await StartAsync(database);
        using var manager = await ManagerAsync(host);
        var person = await PersonAsync(manager, "Sample Resident", "09120000801");
        var tenure = await TenureAsync(manager, Residency(await ApartmentAsync(host, "1"), First1403, null, person));
        await PayAsync(manager, tenure, 100);
        var file = await manager.UploadOkAsync(SampleImages.Pdf(), "transfer.pdf");
        var refund = new RefundCreditRequest(tenure, Today, 40, MoneyAccountKind.Bank, FileId: file.Id);
        var made = await manager.PostOkAsync<CreditUse>(Credit + "/refund", refund, Guid.NewGuid());
        await StaffAccounts.CreateAsync(host, "auditor", Role.Auditor);
        using var auditor = await StaffAccounts.SignInAsync(host, "auditor", StaffAccounts.Password);
        using var admin = await StaffAccounts.SignInAsync(host, "admin", SetupData.AdminPassword);
        using var payer = await PayerAsync(host, person, "09120000801");
        using var anonymous = host.CreateClient();

        foreach (var (path, own) in new[]
        {
            (Credit + "/usable", HttpStatusCode.Forbidden), ($"{Credit}/refunds/{made.Id}", HttpStatusCode.Forbidden), ($"{Debts}/{tenure}/credit", HttpStatusCode.Forbidden),
            ($"{Debts}/{tenure}/transfer-targets", HttpStatusCode.Forbidden), ($"{BuildingRoot}/files/{file.Id}", HttpStatusCode.NotFound),
        })
        {
            foreach (var (client, status) in new[]
            {
                (manager, HttpStatusCode.OK), (auditor, HttpStatusCode.OK), (admin, HttpStatusCode.OK), (payer, own), (anonymous, HttpStatusCode.Unauthorized),
            })
            {
                using var response = await client.GetAsync(path);
                Assert.True(status == response.StatusCode, $"{path}: {(int)response.StatusCode}");
            }
        }

        var reverse = new ReverseRecordRequest(Today, "Wrong");
        foreach (var (path, body) in new (string, object?)[]
        {
            (Credit + "/apply", new ApplyCreditRequest(tenure)), (Credit + "/apply-all", null), (Credit + "/refund", refund),
            (Credit + "/transfer", new TransferCreditRequest(tenure, tenure, 1, "Wrong")), ($"{Credit}/applications/1/reverse", reverse),
            ($"{Credit}/refunds/{made.Id}/reverse", reverse), ($"{Credit}/transfers/1/reverse", reverse),
        })
        {
            await AssertRefusedAsync(await auditor.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Forbidden, "access.forbidden_role");
            await AssertRefusedAsync(await admin.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Forbidden, "tenancy.building_read_only");
            await AssertRefusedAsync(await payer.PostAsync(path, body, idempotencyKey: Guid.NewGuid()), HttpStatusCode.Forbidden, "access.forbidden_role");
        }
    }
}
