using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Treasury;
using static BuildingHub.Web.Client.Tests.TreasurySamples;

namespace BuildingHub.Web.Client.Tests;

/// <summary>Synthetic claims, payments, debts and credit of the sample building.</summary>
internal static class PaymentSamples
{
    public const string PaymentsPath = $"{InBuilding}payments";
    public const string Claims = $"{PaymentsPath}/claims";
    public const string Debts = $"{PaymentsPath}/debts";
    public const string Moves = $"{PaymentsPath}/moves";
    public const string WriteOffs = $"{PaymentsPath}/write-offs";
    public const string CreditPath = $"{PaymentsPath}/credit";

    public const string OwnPath = $"{PaymentsPath}/own";

    /// <summary>The resident of apartment 1, who owes two charges.</summary>
    public static readonly PayerReference Sara = new(11, 1, "1", TenureKind.Residency, ["Sara Sample"], new(2026, 3, 21), null);

    /// <summary>The resident who left apartment 4.</summary>
    public static readonly PayerReference Nima = new(41, 4, "4", TenureKind.Residency, ["Nima Sample"], new(2023, 4, 21), new(2026, 12, 1));
    public static readonly PayerReference Zahra = new(42, 4, "4", TenureKind.Residency, ["Zahra Sample"], new(2026, 12, 2), null);
    public static readonly PayerReference Leila = new(43, 4, "4", TenureKind.Ownership, ["Leila Sample"], new(2020, 1, 1), null);

    public static readonly DebtReference Azar = new(201, null, "Costs of Azar");
    public static readonly DebtReference Dey = new(202, null, "Costs of Dey");
    public static readonly DebtReference OldDebt = new(null, 7, null);

    public static readonly CostCategoryReference WaterCategory = new(1, "آب", "Water");

    public static readonly DebtItem AzarDebt = Debt(Azar, 5_000_000, new(2026, 12, 22)) with { IsOverdue = true };
    public static readonly DebtItem DeyDebt = Debt(Dey, 3_500_000, new(2030, 1, 1));

    public static readonly PayerAccount SaraAccount = new(new(Sara, 8_500_000, 5_000_000, 0, 0), [], [AzarDebt, DeyDebt]);

    /// <summary>An opening debt more than two years old, and one of Azar.</summary>
    public static readonly PayerAccount NimaAccount = new(
        new(Nima, 3_500_000, 3_500_000, 0, 0), [], [Debt(OldDebt, 1_500_000, new(2024, 8, 22)) with { IsOverdue = true }, Debt(Azar, 2_000_000, new(2026, 12, 22)) with { IsOverdue = true }]);

    public static readonly ClaimItem Waiting = new(
        61, Sara, ClaimStatus.Submitted, 5_000_000, null, Day, PaymentMethod.BankTransfer, Moment, true, false, false, null, false);

    public static readonly ClaimDetails WaitingDetails = new(
        Waiting, "778102", TreasurySamples.File, null, [], [], false, [new(ClaimEventKind.Sent, Moment, ClaimActor.Payer, "Sara Sample", 5_000_000, null)]);

    public static readonly PaymentItem Paid = new(
        71, Sara, Day, PaymentMethod.BankTransfer, MoneyAccountKind.Bank, 6_000_000, 1_000_000, [Azar], 91, false);

    public static readonly PaymentDetails PaidDetails = new(
        Paid, Day, "778102", "By phone", null, [new(Azar, DebtKind.Charge, WaterCategory, FundCode.ResidentOperating, null, 5_000_000)], FundCode.ResidentOperating, "Sample User", null, null, 61);

    public static readonly CreditUse Used = new(
        CreditUseKind.Application, 81, Sara, Day, 500_000, [new(FundCode.ResidentOperating, 500_000)], [new(Azar, DebtKind.Charge, WaterCategory, FundCode.ResidentOperating, null, 500_000)],
        null, null, null, null, string.Empty, 92, "Sample User", null, null);

    public static readonly WriteOffDetails WrittenOff = new(
        31, Nima, Day, 2_000_000, [new(Azar, DebtKind.Charge, WaterCategory, FundCode.ResidentOperating, null, 2_000_000)], "Left the country", 93, "Sample User", null, null);

    public static readonly DebtMoveDetails Offered = new(
        51, Nima, Zahra, null, DebtMoveStatus.Offered, 3_500_000, [new(Azar, DebtKind.Charge, WaterCategory, FundCode.ResidentOperating, null, 3_500_000)], "Left without paying", Moment, "Sample User", null, null, null, null, null);

    public static readonly DebtMoveDetails MovedToOwner = Offered with { Asked = null, To = Leila, Status = DebtMoveStatus.ToOwner, MovedOn = Day, JournalEntryId = 94 };

    public static readonly RecordReversal Reversal = new(95, Day, "Wrong building");

    public static readonly OwnClaim OwnWaiting = new(
        61, 11, ClaimStatus.Submitted, 5_000_000, Day, PaymentMethod.BankTransfer, "778102", null, null, [], null, true, [new(ClaimEventKind.Sent, Moment, ClaimActor.You, null, 5_000_000, null)]);

    public static readonly OwnClaim OwnRejected = OwnWaiting with
    {
        Status = ClaimStatus.Rejected,
        CanWithdraw = false,
        History = [.. OwnWaiting.History, new(ClaimEventKind.Rejected, Moment, ClaimActor.Manager, null, null, "Not in the bank")],
    };

    public static readonly OwnPayment OwnPaid = new(71, 11, null, Day, PaymentMethod.Cash, null, 6_000_000, 1_000_000, [new(Azar, 5_000_000)], null, null);

    /// <summary>A claim approved with less than was sent.</summary>
    public static readonly OwnClaim OwnCorrected = OwnWaiting with
    {
        Status = ClaimStatus.Approved,
        CanWithdraw = false,
        Payment = OwnPaid with { ClaimId = 61, Amount = 4_800_000, Credit = 0, Paid = [new(Azar, 4_800_000)] },
        History = [.. OwnWaiting.History, new(ClaimEventKind.Approved, Moment, ClaimActor.Manager, null, 4_800_000, "The bank shows 4.8")],
    };

    public static readonly OwnDebtOffer Offer = new(
        51, 42, Day, new(2026, 12, 1), 2_000_000,
        [new("Costs of Azar", new(2026, 11, 22), new(2026, 12, 1), new(2026, 12, 22), true, 2_000_000, [new(DebtKind.Charge, WaterCategory, FundCode.ResidentOperating, null, 2_000_000)])]);

    public static DebtItem Debt(DebtReference debt, long amount, DateOnly due) => new(
        debt, null, null, due, amount, 0, 0, 0, false, null, null,
        [new(debt.OpeningDebtId is null ? DebtKind.Charge : DebtKind.Opening, debt.OpeningDebtId is null ? WaterCategory : null, FundCode.ResidentOperating, null, amount, 0, 0, 0)]);

    public static ClaimList ClaimsOf(params ClaimItem[] claims) => new(claims, 1, 50, claims.Length, claims.Sum(c => c.Amount));

    public static PayerBalanceList BalancesOf(params PayerBalance[] items) => new(
        items, 1, 50, items.Length, items.Sum(b => b.Owed), items.Sum(b => b.Overdue), items.Sum(b => b.Credit), items.Sum(b => b.Deactivated));

    /// <summary>Everything the pages of claims, payments and debts read.</summary>
    public static FakeApi WithPayments(this FakeApi api) => api.WithTreasury()
        .Json($"GET {InBuilding}apartments", new PagedList<ApartmentSummary>([.. Flats], 1, 200, 2))
        .Json($"GET {InBuilding}people/tenures", new PagedList<TenureSummary>(
            [
                new(42, 4, "4", TenureKind.Residency, Zahra.From, null, 9, "Zahra Sample", []),
                new(41, 4, "4", TenureKind.Residency, Nima.From, Nima.To, 8, "Nima Sample", []),
                new(12, 1, "1", TenureKind.Residency, new(2020, 1, 1), new(2021, 1, 1), 7, "Earlier Sample", []),
                new(11, 1, "1", TenureKind.Residency, Sara.From, null, 6, "Sara Sample", []),
            ], 1, 200, 4))
        .Json($"GET {Claims}", ClaimsOf(Waiting))
        .Json($"GET {Claims}/61", WaitingDetails)
        .Json($"GET {PaymentsPath}", new PaymentList([Paid], 1, 50, 1, 6_000_000))
        .Json($"GET {PaymentsPath}/71", PaidDetails)
        .Json($"GET {Debts}", BalancesOf(SaraAccount.Balance, NimaAccount.Balance))
        .Json($"GET {Moves}", new PagedList<DebtMoveDetails>([], 1, 100, 0))
        .Json($"GET {WriteOffs}", new PagedList<WriteOffDetails>([], 1, 100, 0))
        .Json($"GET {CreditPath}/usable", Array.Empty<UsableCredit>())
        .WithPayer(SaraAccount)
        .WithPayer(NimaAccount)
        .Json($"GET {Debts}/41/move-targets", new MoveTargets(3_500_000, Leila, Zahra));

    /// <summary>What the pages of owners and residents read, of their own tenures.</summary>
    public static FakeApi WithOwn(this FakeApi api, params PayerAccount[] accounts) => api
        .Json($"GET {InBuilding}people/parties", new PagedList<PartySummary>(
            [new(6, PartyKind.Real, "Sara", "Sample", null, "Sara Sample", "+989120000106", null, null, true, true)], 1, 50, 1))
        .Json($"GET {InBuilding}people/tenures", new PagedList<TenureSummary>([], 1, 200, 0))
        .Json($"GET {InBuilding}people/headcounts", Array.Empty<HeadcountItem>())
        .Json($"GET {InBuilding}ledger/opening-balances/own", new OwnOpeningBalances(new(2026, 3, 21), []))
        .Json($"GET {OwnPath}", accounts)
        .WithOwnClaims()
        .Json($"GET {OwnPath}/payments", new PagedList<OwnPayment>([], 1, 200, 0))
        .Json($"GET {OwnPath}/offers", Array.Empty<OwnDebtOffer>())
        .Json($"GET {OwnPath}/other-side", Array.Empty<OtherSide>())
        .Json($"GET {OwnPath}/claim-form", new ClaimForm(null, false));

    public static FakeApi WithOwnClaims(this FakeApi api, params OwnClaim[] claims)
    {
        foreach (var claim in claims)
        {
            api.Json($"GET {OwnPath}/claims/{claim.Id}", claim);
        }

        return api.Json($"GET {OwnPath}/claims", new PagedList<OwnClaim>(claims, 1, 200, claims.Length));
    }

    public static FakeApi WithPayer(this FakeApi api, PayerAccount account, params CreditChange[] changes) => api
        .Json($"GET {Debts}/{account.Balance.Payer.TenureId}", account)
        .Json($"GET {Debts}/{account.Balance.Payer.TenureId}/credit", new CreditHistory(account.Balance.Payer, account.Balance.Credit, changes));
}
