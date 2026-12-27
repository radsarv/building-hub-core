using System.Net;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Access;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using BuildingHub.Tests.Shared;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;
using static BuildingHub.Integration.Tests.Payments.PaymentData;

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
}
