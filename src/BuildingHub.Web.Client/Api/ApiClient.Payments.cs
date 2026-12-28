using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;

namespace BuildingHub.Web.Client.Api;

/// <summary>What the list of claims is filtered by; null means everything.</summary>
public sealed record ClaimQuery(ClaimStatus? Status = null, long? ApartmentId = null, long? TenureId = null, bool OldestFirst = false);

/// <summary>What the list of payments is filtered by; null means everything.</summary>
public sealed record PaymentQuery(DateOnly? From = null, DateOnly? To = null, long? ApartmentId = null, long? TenureId = null, MoneyAccountKind? ReceivedIn = null);

/// <summary>Claims, payments, debts and credit of the building entered, as the manager works with them and the auditor and the
/// administrator read them, and as owners and residents see their own (R-0010, R-0011).</summary>
public sealed partial class ApiClient
{
    public Task<ApiResult<ClaimList>> ListPaymentClaimsAsync(ClaimQuery filter, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return GetAsync<ClaimList>(
            InBuilding("payments/claims") + Query(
                ("status", filter.Status?.ToString()), ("apartmentId", filter.ApartmentId), ("tenureId", filter.TenureId),
                ("sort", "changedAt"), ("dir", filter.OldestFirst ? "asc" : "desc"), ("page", page), ("pageSize", pageSize)),
            cancellationToken);
    }

    public Task<ApiResult<ClaimDetails>> GetPaymentClaimAsync(long id, CancellationToken cancellationToken = default) =>
        GetAsync<ClaimDetails>(InBuilding($"payments/claims/{id}"), cancellationToken);

    public Task<ApiResult<ClaimDetails>> RecordPaymentClaimAsync(SendClaimRequest request, Guid key) =>
        PostOnceAsync<ClaimDetails>(InBuilding("payments/claims"), request, key);

    public Task<ApiResult<ClaimDetails>> ApprovePaymentClaimAsync(long id, ApproveClaimRequest request, Guid key) =>
        PostOnceAsync<ClaimDetails>(InBuilding($"payments/claims/{id}/approve"), request, key);

    public Task<ApiResult<ClaimDetails>> RejectPaymentClaimAsync(long id, RejectClaimRequest request, Guid key) =>
        PostOnceAsync<ClaimDetails>(InBuilding($"payments/claims/{id}/reject"), request, key);

    public Task<ApiResult<ClaimDetails>> WithdrawPaymentClaimAsync(long id, Guid key) =>
        PostOnceAsync<ClaimDetails>(InBuilding($"payments/claims/{id}/withdraw"), new { }, key);

    /// <summary>Payments, the latest recorded first.</summary>
    public Task<ApiResult<PaymentList>> ListPaymentsAsync(PaymentQuery filter, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return GetAsync<PaymentList>(
            InBuilding("payments") + Query(
                ("from", filter.From), ("to", filter.To), ("apartmentId", filter.ApartmentId), ("tenureId", filter.TenureId),
                ("receivedIn", filter.ReceivedIn?.ToString()), ("page", page), ("pageSize", pageSize)),
            cancellationToken);
    }

    public Task<ApiResult<PaymentDetails>> GetPaymentAsync(long id, CancellationToken cancellationToken = default) =>
        GetAsync<PaymentDetails>(InBuilding($"payments/{id}"), cancellationToken);

    public Task<ApiResult<PaymentDetails>> RecordPaymentAsync(RecordPaymentRequest request, Guid key) =>
        PostOnceAsync<PaymentDetails>(InBuilding("payments"), request, key);

    public Task<ApiResult<PaymentDetails>> ReversePaymentAsync(long id, ReverseRecordRequest request, Guid key) =>
        PostOnceAsync<PaymentDetails>(InBuilding($"payments/{id}/reverse"), request, key);

    /// <summary>Who owes something or has credit, by apartment.</summary>
    public Task<ApiResult<PayerBalanceList>> ListPayerBalancesAsync(
        PayersShown show, long? blockId, string? search, int page, int pageSize, CancellationToken cancellationToken = default) =>
        GetAsync<PayerBalanceList>(
            InBuilding("payments/debts") + Query(
                ("show", show.ToString()), ("blockId", blockId), ("search", string.IsNullOrWhiteSpace(search) ? null : search.Trim()), ("page", page), ("pageSize", pageSize)),
            cancellationToken);

    public Task<ApiResult<PayerAccount>> GetPayerAccountAsync(long tenureId, CancellationToken cancellationToken = default) =>
        GetAsync<PayerAccount>(InBuilding($"payments/debts/{tenureId}"), cancellationToken);

    public Task<ApiResult<PayerAccount>> DeactivateDebtAsync(long tenureId, ChangeDebtStatusRequest request, Guid key) =>
        PostOnceAsync<PayerAccount>(InBuilding($"payments/debts/{tenureId}/deactivate"), request, key);

    public Task<ApiResult<PayerAccount>> ReactivateDebtAsync(long tenureId, ChangeDebtStatusRequest request, Guid key) =>
        PostOnceAsync<PayerAccount>(InBuilding($"payments/debts/{tenureId}/reactivate"), request, key);

    public Task<ApiResult<CreditHistory>> GetCreditHistoryAsync(long tenureId, CancellationToken cancellationToken = default) =>
        GetAsync<CreditHistory>(InBuilding($"payments/debts/{tenureId}/credit"), cancellationToken);

    /// <summary>What using credit would pay now: of everybody, or of one tenure, then also only <paramref name="amount"/> of it.</summary>
    public Task<ApiResult<IReadOnlyList<UsableCredit>>> ListUsableCreditAsync(long? tenureId = null, long? amount = null, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<UsableCredit>>(InBuilding("payments/credit/usable") + Query(("tenureId", tenureId), ("amount", amount)), cancellationToken);

    public Task<ApiResult<CreditUse>> ApplyCreditAsync(ApplyCreditRequest request, Guid key) =>
        PostOnceAsync<CreditUse>(InBuilding("payments/credit/apply"), request, key);

    public Task<ApiResult<IReadOnlyList<CreditUse>>> ApplyAllCreditAsync(Guid key) =>
        PostOnceAsync<IReadOnlyList<CreditUse>>(InBuilding("payments/credit/apply-all"), new { }, key);

    public Task<ApiResult<CreditUse>> RefundCreditAsync(RefundCreditRequest request, Guid key) =>
        PostOnceAsync<CreditUse>(InBuilding("payments/credit/refund"), request, key);

    /// <summary>The other tenures of exactly the same people, whom credit can go to.</summary>
    public Task<ApiResult<IReadOnlyList<PayerBalance>>> ListCreditTransferTargetsAsync(long tenureId, CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<PayerBalance>>(InBuilding($"payments/debts/{tenureId}/transfer-targets"), cancellationToken);

    public Task<ApiResult<CreditUse>> TransferCreditAsync(TransferCreditRequest request, Guid key) =>
        PostOnceAsync<CreditUse>(InBuilding("payments/credit/transfer"), request, key);

    public Task<ApiResult<CreditUse>> GetCreditUseAsync(CreditUseKind kind, long id, CancellationToken cancellationToken = default) =>
        GetAsync<CreditUse>(InBuilding($"payments/credit/{PathOf(kind)}/{id}"), cancellationToken);

    public Task<ApiResult<CreditUse>> ReverseCreditUseAsync(CreditUseKind kind, long id, ReverseRecordRequest request, Guid key) =>
        PostOnceAsync<CreditUse>(InBuilding($"payments/credit/{PathOf(kind)}/{id}/reverse"), request, key);

    public Task<ApiResult<PagedList<WriteOffDetails>>> ListWriteOffsAsync(long tenureId, int page, int pageSize, CancellationToken cancellationToken = default) =>
        GetAsync<PagedList<WriteOffDetails>>(InBuilding("payments/write-offs") + Query(("tenureId", tenureId), ("page", page), ("pageSize", pageSize)), cancellationToken);

    public Task<ApiResult<WriteOffDetails>> GetWriteOffAsync(long id, CancellationToken cancellationToken = default) =>
        GetAsync<WriteOffDetails>(InBuilding($"payments/write-offs/{id}"), cancellationToken);

    public Task<ApiResult<WriteOffDetails>> WriteOffDebtAsync(WriteOffRequest request, Guid key) =>
        PostOnceAsync<WriteOffDetails>(InBuilding("payments/write-offs"), request, key);

    public Task<ApiResult<WriteOffDetails>> ReverseWriteOffAsync(long id, ReverseRecordRequest request, Guid key) =>
        PostOnceAsync<WriteOffDetails>(InBuilding($"payments/write-offs/{id}/reverse"), request, key);

    public Task<ApiResult<MoveTargets>> GetMoveTargetsAsync(long tenureId, CancellationToken cancellationToken = default) =>
        GetAsync<MoveTargets>(InBuilding($"payments/debts/{tenureId}/move-targets"), cancellationToken);

    /// <summary>Moves and offers of the building, or the ones a tenure left, was asked about or received, the latest first.</summary>
    public Task<ApiResult<PagedList<DebtMoveDetails>>> ListDebtMovesAsync(long? tenureId, int page, int pageSize, CancellationToken cancellationToken = default) =>
        GetAsync<PagedList<DebtMoveDetails>>(InBuilding("payments/moves") + Query(("tenureId", tenureId), ("page", page), ("pageSize", pageSize)), cancellationToken);

    public Task<ApiResult<DebtMoveDetails>> GetDebtMoveAsync(long id, CancellationToken cancellationToken = default) =>
        GetAsync<DebtMoveDetails>(InBuilding($"payments/moves/{id}"), cancellationToken);

    public Task<ApiResult<DebtMoveDetails>> MoveDebtsAsync(MoveDebtsRequest request, Guid key) =>
        PostOnceAsync<DebtMoveDetails>(InBuilding("payments/moves"), request, key);

    public Task<ApiResult<DebtMoveDetails>> RecordMoveAnswerAsync(long id, RecordMoveAnswerRequest request, Guid key) =>
        PostOnceAsync<DebtMoveDetails>(InBuilding($"payments/moves/{id}/answer"), request, key);

    public Task<ApiResult<DebtMoveDetails>> WithdrawMoveAsync(long id, WithdrawMoveRequest request, Guid key) =>
        PostOnceAsync<DebtMoveDetails>(InBuilding($"payments/moves/{id}/withdraw"), request, key);

    public Task<ApiResult<DebtMoveDetails>> ReverseMoveAsync(long id, ReverseRecordRequest request, Guid key) =>
        PostOnceAsync<DebtMoveDetails>(InBuilding($"payments/moves/{id}/reverse"), request, key);

    /// <summary>The debts and credit of each of the user's own tenures, ended ones included.</summary>
    public Task<ApiResult<IReadOnlyList<PayerAccount>>> GetOwnAccountsAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<PayerAccount>>(InBuilding("payments/own"), cancellationToken);

    public Task<ApiResult<PagedList<OwnPayment>>> ListOwnPaymentsAsync(int page, int pageSize, CancellationToken cancellationToken = default) =>
        GetAsync<PagedList<OwnPayment>>(InBuilding("payments/own/payments") + Query(("page", page), ("pageSize", pageSize)), cancellationToken);

    public Task<ApiResult<PagedList<OwnClaim>>> ListOwnClaimsAsync(int page, int pageSize, CancellationToken cancellationToken = default) =>
        GetAsync<PagedList<OwnClaim>>(InBuilding("payments/own/claims") + Query(("page", page), ("pageSize", pageSize)), cancellationToken);

    public Task<ApiResult<OwnClaim>> GetOwnClaimAsync(long id, CancellationToken cancellationToken = default) =>
        GetAsync<OwnClaim>(InBuilding($"payments/own/claims/{id}"), cancellationToken);

    /// <summary>The account to pay into, and whether a missing receipt gives a warning.</summary>
    public Task<ApiResult<ClaimForm>> GetClaimFormAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ClaimForm>(InBuilding("payments/own/claim-form"), cancellationToken);

    public Task<ApiResult<OwnClaim>> SendOwnClaimAsync(SendClaimRequest request, Guid key) =>
        PostOnceAsync<OwnClaim>(InBuilding("payments/own/claims"), request, key);

    public Task<ApiResult<OwnClaim>> WithdrawOwnClaimAsync(long id, Guid key) =>
        PostOnceAsync<OwnClaim>(InBuilding($"payments/own/claims/{id}/withdraw"), new { }, key);

    /// <summary>Debts of a former resident that the user is asked to take over.</summary>
    public Task<ApiResult<IReadOnlyList<OwnDebtOffer>>> ListOwnDebtOffersAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<OwnDebtOffer>>(InBuilding("payments/own/offers"), cancellationToken);

    public Task<ApiResult<OwnDebtOfferAnswer>> AnswerDebtOfferAsync(long id, AnswerDebtOfferRequest request, Guid key) =>
        PostOnceAsync<OwnDebtOfferAnswer>(InBuilding($"payments/own/offers/{id}/answer"), request, key);

    /// <summary>What the other side of each running tenure of the user owes.</summary>
    public Task<ApiResult<IReadOnlyList<OtherSide>>> GetOtherSidesAsync(CancellationToken cancellationToken = default) =>
        GetAsync<IReadOnlyList<OtherSide>>(InBuilding("payments/own/other-side"), cancellationToken);

    private static string PathOf(CreditUseKind kind) => kind switch
    {
        CreditUseKind.Application => "applications",
        CreditUseKind.Refund => "refunds",
        _ => "transfers",
    };
}
