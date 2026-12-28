using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.System;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using static BuildingHub.Integration.Tests.Charges.ChargeData;
using static BuildingHub.Integration.Tests.Ledger.LedgerData;

namespace BuildingHub.Integration.Tests.Payments;

/// <summary>Short forms the payment tests share. Synthetic data only.</summary>
internal static class PaymentData
{
    public const string PaymentsPath = BuildingRoot + "/payments";
    public const string Debts = PaymentsPath + "/debts";
    public const string Claims = PaymentsPath + "/claims";
    public const string Credit = PaymentsPath + "/credit";
    public const string Own = PaymentsPath + "/own";
    public const string WriteOffs = PaymentsPath + "/write-offs";
    public const string Moves = PaymentsPath + "/moves";

    public static RecordPaymentRequest Transfer(long tenure, long amount, params PaymentSplit[]? split) =>
        new(tenure, Today, amount, PaymentMethod.BankTransfer, Split: split is { Length: 0 } ? null : split);

    public static Task<PaymentDetails> PayAsync(ApiClient manager, RecordPaymentRequest payment) => manager.PostOkAsync<PaymentDetails>(PaymentsPath, payment, Guid.NewGuid());

    public static Task<PaymentDetails> PayAsync(ApiClient manager, long tenure, long amount) => PayAsync(manager, Transfer(tenure, amount));

    public static Task<PaymentDetails> TakeBackAsync(ApiClient manager, PaymentDetails payment) => manager.PostOkAsync<PaymentDetails>(
        $"{PaymentsPath}/{payment.Payment.Id}/reverse", new Contracts.Treasury.ReverseRecordRequest(Today, "Wrong"), Guid.NewGuid());

    public static Task<PayerAccount> AccountOfAsync(ApiClient client, long tenure) => client.GetOkAsync<PayerAccount>($"{Debts}/{tenure}");

    /// <summary>Issues a charge of one month of 1405 with its own due date.</summary>
    public static async Task<ChargeDetails> ChargeAsync(ApiClient manager, string name, DateOnly from, DateOnly to, params SaveChargeLine[] lines)
    {
        var draft = (await manager.PostOkAsync<ChargeDetails>(Batches, new SaveChargeRequest(name, from, to, lines))).Charge.Id;
        var preview = await PreviewAsync(manager, draft);
        Assert.Empty(preview.Problems);
        return await manager.PostOkAsync<ChargeDetails>($"{Batches}/{draft}/issue", new IssueChargeRequest(preview.Fingerprint, to, to.AddDays(10)), Guid.NewGuid());
    }

    /// <summary>Gives the shortfall coverage reserve money in the bank.</summary>
    public static Task FillReserveAsync(ApiClient manager, long rials) => PostAsync(manager, new PostAdjustingEntryRequest(
        Today, "Gift", [new AdjustingLine("1100", FundCode.ShortfallCoverage, rials, 0), new AdjustingLine("4600", FundCode.ShortfallCoverage, 0, rials)]));

    /// <summary>A claim of a bank transfer made today.</summary>
    public static SendClaimRequest Paid(long tenure, long amount, params ClaimedDebt[] meantFor) =>
        new(tenure, Today, amount, PaymentMethod.BankTransfer, For: meantFor.Length == 0 ? null : meantFor);

    /// <summary>Gives the record of a person an account and signs it in.</summary>
    public static async Task<ApiClient> PayerAsync(AppHost host, long party, string phone)
    {
        await People.PeopleData.AccountForAsync(host, party, phone, StaffAccounts.Password);
        var client = host.CreateClient();
        Assert.Equal(Contracts.Access.LoginOutcome.SignedIn, await client.LoginAsync(phone, StaffAccounts.Password));
        return client;
    }

    /// <summary>The buildings the nightly job finds something wrong with.</summary>
    public static async Task<int> FindingsAsync(AppHost host)
    {
        using var admin = await StaffAccounts.SignInAsync(host, "admin", SetupData.AdminPassword);
        return (await admin.PostOkAsync<JobRunItem>("system/jobs/LedgerConsistency/run", null)).Failed;
    }
}
