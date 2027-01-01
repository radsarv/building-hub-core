using BuildingHub.Api.Access;
using BuildingHub.Application.BankImport;
using BuildingHub.Application.Payments;
using BuildingHub.Contracts.BankImport;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;
using Microsoft.AspNetCore.Mvc;
using static BuildingHub.Api.Endpoints.LedgerEndpoints;

namespace BuildingHub.Api.Endpoints;

/// <summary>Payments of owners and residents and what they owe (R-0011, R-0010 FR-4 and FR-8), under
/// <c>/buildings/{route}/payments</c>. The active manager records and reverses payments with an <c>Idempotency-Key</c> header
/// (ADR 0010); the auditor and the administrator read. What is done with credit is under <c>credit</c>, debts the reserve bears
/// are under <c>write-offs</c>, and debts moved to the owner or the new resident under <c>moves</c>. Claims (R-0010) are under
/// <c>claims</c> for the same people, and what owners and residents see and send themselves is under <c>own</c>.</summary>
internal static class PaymentEndpoints
{
    public static RouteGroupBuilder MapPaymentEndpoints(this RouteGroupBuilder building)
    {
        var payments = building.MapGroup("/payments").WithTags("Payments");
        payments.MapGet("/", async (
                DateOnly? from,
                DateOnly? to,
                long? apartmentId,
                long? tenureId,
                MoneyAccountKind? receivedIn,
                string? sort,
                string? dir,
                int? page,
                int? pageSize,
                TenurePayments service,
                CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(new PaymentFilter(from, to, apartmentId, tenureId, receivedIn), sort, dir, page, pageSize, cancellationToken)))
            .RequirePolicy(Policies.ManagementRead)
            .WithName("ListPayments")
            .Produces<PaymentList>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        payments.MapGet("/{id:long}", async (long id, TenurePayments service, CancellationToken cancellationToken) =>
                Problems.From(await service.GetAsync(id, cancellationToken)))
            .Reads<PaymentDetails>("GetPayment");

        payments.MapPost("/", (
                RecordPaymentRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, TenurePayments service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.RecordAsync(request, key, cancellationToken)))
            .Posts<PaymentDetails>("RecordPayment");
        payments.MapPost("/{id:long}/reverse", (
                long id, ReverseRecordRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, TenurePayments service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.ReverseAsync(id, request, key, cancellationToken)))
            .Posts<PaymentDetails>("ReversePayment");

        payments.MapGet("/debts", async (
                PayersShown? show,
                long? blockId,
                string? search,
                string? sort,
                string? dir,
                int? page,
                int? pageSize,
                TenureDebts service,
                CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(show ?? PayersShown.All, blockId, search, sort, dir, page, pageSize, cancellationToken)))
            .RequirePolicy(Policies.ManagementRead)
            .WithName("ListPayerBalances")
            .Produces<PayerBalanceList>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        payments.MapGet("/debts/{tenureId:long}", async (long tenureId, TenureDebts service, CancellationToken cancellationToken) =>
                Problems.From(await service.GetAsync(tenureId, cancellationToken)))
            .Reads<PayerAccount>("GetPayerAccount");
        payments.MapGet("/debts/{tenureId:long}/credit", async (long tenureId, TenureCredits service, CancellationToken cancellationToken) =>
                Problems.From(await service.HistoryAsync(tenureId, cancellationToken)))
            .Reads<CreditHistory>("GetCreditHistory");
        payments.MapGet("/debts/{tenureId:long}/transfer-targets", async (long tenureId, TenureCredits service, CancellationToken cancellationToken) =>
                Problems.From(await service.TransferTargetsAsync(tenureId, cancellationToken)))
            .Reads<IReadOnlyList<PayerBalance>>("ListCreditTransferTargets");
        payments.MapPost("/debts/{tenureId:long}/deactivate", (
                long tenureId, ChangeDebtStatusRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, DebtStatuses service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.DeactivateAsync(tenureId, request, key, cancellationToken)))
            .Posts<PayerAccount>("DeactivateDebt");
        payments.MapPost("/debts/{tenureId:long}/reactivate", (
                long tenureId, ChangeDebtStatusRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, DebtStatuses service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.ReactivateAsync(tenureId, request, key, cancellationToken)))
            .Posts<PayerAccount>("ReactivateDebt");
        payments.MapGet("/debts/{tenureId:long}/move-targets", async (long tenureId, DebtMoves service, CancellationToken cancellationToken) =>
                Problems.From(await service.TargetsAsync(tenureId, cancellationToken)))
            .Reads<MoveTargets>("GetDebtMoveTargets");
        MapWriteOffs(payments.MapGroup("/write-offs"));
        MapMoves(payments.MapGroup("/moves"));
        MapCredit(payments.MapGroup("/credit"));
        MapClaims(payments.MapGroup("/claims"));
        MapOwn(payments.MapGroup("/own"));
        return building;
    }

    private static void MapWriteOffs(RouteGroupBuilder writeOffs)
    {
        writeOffs.MapGet("/", async (long? tenureId, int? page, int? pageSize, DebtWriteOffs service, CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(tenureId, page, pageSize, cancellationToken)))
            .RequirePolicy(Policies.ManagementRead)
            .WithName("ListWriteOffs")
            .Produces<PagedList<WriteOffDetails>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        writeOffs.MapGet("/{id:long}", async (long id, DebtWriteOffs service, CancellationToken cancellationToken) =>
                Problems.From(await service.GetAsync(id, cancellationToken)))
            .Reads<WriteOffDetails>("GetWriteOff");
        writeOffs.MapPost("/", (
                WriteOffRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, DebtWriteOffs service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.WriteOffAsync(request, key, cancellationToken)))
            .Posts<WriteOffDetails>("WriteOffDebt");
        writeOffs.MapPost("/{id:long}/reverse", (
                long id, ReverseRecordRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, DebtWriteOffs service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.ReverseAsync(id, request, key, cancellationToken)))
            .Posts<WriteOffDetails>("ReverseWriteOff");
    }

    private static void MapMoves(RouteGroupBuilder moves)
    {
        moves.MapGet("/", async (long? tenureId, int? page, int? pageSize, DebtMoves service, CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(tenureId, page, pageSize, cancellationToken)))
            .RequirePolicy(Policies.ManagementRead)
            .WithName("ListDebtMoves")
            .Produces<PagedList<DebtMoveDetails>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        moves.MapGet("/{id:long}", async (long id, DebtMoves service, CancellationToken cancellationToken) =>
                Problems.From(await service.GetAsync(id, cancellationToken)))
            .Reads<DebtMoveDetails>("GetDebtMove");
        moves.MapPost("/", (
                MoveDebtsRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, DebtMoves service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.MoveAsync(request, key, cancellationToken)))
            .Posts<DebtMoveDetails>("MoveDebts");
        moves.MapPost("/{id:long}/answer", (
                long id, RecordMoveAnswerRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, DebtMoves service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.RecordAnswerAsync(id, request, key, cancellationToken)))
            .Posts<DebtMoveDetails>("RecordDebtOfferAnswer");
        moves.MapPost("/{id:long}/withdraw", (
                long id, WithdrawMoveRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, DebtMoves service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.WithdrawAsync(id, request, key, cancellationToken)))
            .Posts<DebtMoveDetails>("WithdrawDebtOffer");
        moves.MapPost("/{id:long}/reverse", (
                long id, ReverseRecordRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, DebtMoves service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.ReverseAsync(id, request, key, cancellationToken)))
            .Posts<DebtMoveDetails>("ReverseDebtMove");
    }

    private static void MapCredit(RouteGroupBuilder credit)
    {
        credit.MapGet("/usable", async (long? tenureId, long? amount, TenureCredits service, CancellationToken cancellationToken) =>
                Problems.From(await service.UsableAsync(tenureId, amount, cancellationToken)))
            .RequirePolicy(Policies.ManagementRead)
            .WithName("ListUsableCredit")
            .Produces<IReadOnlyList<UsableCredit>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        credit.MapPost("/apply", (
                ApplyCreditRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, TenureCredits service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.ApplyAsync(request, key, cancellationToken)))
            .Posts<CreditUse>("ApplyCredit");
        credit.MapPost("/apply-all", (
                [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, TenureCredits service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.ApplyAllAsync(key, cancellationToken)))
            .Posts<IReadOnlyList<CreditUse>>("ApplyAllCredit");
        credit.MapPost("/refund", (
                RefundCreditRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, TenureCredits service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.RefundAsync(request, key, cancellationToken)))
            .Posts<CreditUse>("RefundCredit");
        credit.MapPost("/transfer", (
                TransferCreditRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, TenureCredits service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.TransferAsync(request, key, cancellationToken)))
            .Posts<CreditUse>("TransferCredit");
        foreach (var (path, kind) in new[] { ("applications", CreditUseKind.Application), ("refunds", CreditUseKind.Refund), ("transfers", CreditUseKind.Transfer) })
        {
            credit.MapGet($"/{path}/{{id:long}}", async (long id, TenureCredits service, CancellationToken cancellationToken) =>
                    Problems.From(await service.GetAsync(kind, id, cancellationToken)))
                .Reads<CreditUse>($"GetCredit{kind}");
            credit.MapPost($"/{path}/{{id:long}}/reverse", (
                    long id, ReverseRecordRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, TenureCredits service, CancellationToken cancellationToken) =>
                    WithKeyAsync(idempotencyKey, key => service.ReverseAsync(kind, id, request, key, cancellationToken)))
                .Posts<CreditUse>($"ReverseCredit{kind}");
        }
    }

    private static void MapClaims(RouteGroupBuilder claims)
    {
        claims.MapGet("/", async (
                ClaimStatus? status,
                long? apartmentId,
                long? tenureId,
                string? sort,
                string? dir,
                int? page,
                int? pageSize,
                PaymentClaims service,
                CancellationToken cancellationToken) =>
                Problems.From(await service.ListAsync(new ClaimFilter(status, apartmentId, tenureId), sort, dir, page, pageSize, cancellationToken)))
            .RequirePolicy(Policies.ManagementRead)
            .WithName("ListPaymentClaims")
            .Produces<ClaimList>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        claims.MapGet("/{id:long}", async (long id, PaymentClaims service, CancellationToken cancellationToken) =>
                Problems.From(await service.GetAsync(id, cancellationToken)))
            .Reads<ClaimDetails>("GetPaymentClaim");
        claims.MapPost("/", (
                SendClaimRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, PaymentClaims service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.RecordAsync(request, key, cancellationToken)))
            .Posts<ClaimDetails>("RecordPaymentClaim");
        claims.MapPost("/read-receipt", (ReadReceiptRequest request, BankMessages service) => Problems.From(service.ReadReceipt(request)))
            .RequirePolicy(Policies.Management)
            .WithName("ReadClaimReceipt")
            .Produces<ReadReceiptResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        claims.MapPost("/{id:long}/approve", (
                long id, ApproveClaimRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, PaymentClaims service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.ApproveAsync(id, request, key, cancellationToken)))
            .Posts<ClaimDetails>("ApprovePaymentClaim");
        claims.MapPost("/{id:long}/reject", (
                long id, RejectClaimRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, PaymentClaims service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.RejectAsync(id, request, key, cancellationToken)))
            .Posts<ClaimDetails>("RejectPaymentClaim");
        claims.MapPost("/{id:long}/withdraw", (
                long id, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, PaymentClaims service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.WithdrawAsync(id, key, cancellationToken)))
            .Posts<ClaimDetails>("WithdrawPaymentClaim");
    }

    /// <summary>Every answer is about the user's own tenures only (R-0004 FR-5).</summary>
    private static void MapOwn(RouteGroupBuilder own)
    {
        own.MapGet("/", async (OwnPayments service, CancellationToken cancellationToken) => TypedResults.Ok(await service.AccountsAsync(cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("GetOwnAccounts")
            .ProducesProblem(StatusCodes.Status403Forbidden);
        own.MapGet("/payments", async (long? tenureId, int? page, int? pageSize, OwnPayments service, CancellationToken cancellationToken) =>
                Problems.From(await service.ListPaymentsAsync(tenureId, page, pageSize, cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("ListOwnPayments")
            .Produces<PagedList<OwnPayment>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        own.MapGet("/claims", async (long? tenureId, int? page, int? pageSize, OwnPayments service, CancellationToken cancellationToken) =>
                Problems.From(await service.ListClaimsAsync(tenureId, page, pageSize, cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("ListOwnClaims")
            .Produces<PagedList<OwnClaim>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        own.MapGet("/claims/{id:long}", async (long id, OwnPayments service, CancellationToken cancellationToken) =>
                Problems.From(await service.GetClaimAsync(id, cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("GetOwnClaim")
            .Produces<OwnClaim>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        own.MapGet("/claim-form", async (OwnPayments service, CancellationToken cancellationToken) => TypedResults.Ok(await service.FormAsync(cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("GetClaimForm")
            .ProducesProblem(StatusCodes.Status403Forbidden);
        own.MapGet("/offers", async (OwnPayments service, CancellationToken cancellationToken) => TypedResults.Ok(await service.OffersAsync(cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("ListOwnDebtOffers")
            .ProducesProblem(StatusCodes.Status403Forbidden);
        own.MapGet("/other-side", async (OwnPayments service, CancellationToken cancellationToken) => TypedResults.Ok(await service.OtherSidesAsync(cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("GetOtherSideDebts")
            .ProducesProblem(StatusCodes.Status403Forbidden);
        own.MapPost("/offers/{id:long}/answer", (
                long id, AnswerDebtOfferRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, OwnPayments service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.AnswerOfferAsync(id, request, key, cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("AnswerDebtOffer")
            .Produces<OwnDebtOfferAnswer>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        own.MapPost("/claims", (
                SendClaimRequest request, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, OwnPayments service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.SendAsync(request, key, cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("SendClaim")
            .Produces<OwnClaim>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        own.MapPost("/claims/read-receipt", (ReadReceiptRequest request, BankMessages service) => Problems.From(service.ReadReceipt(request)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("ReadOwnReceipt")
            .Produces<ReadReceiptResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        own.MapPost("/claims/{id:long}/withdraw", (
                long id, [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey, OwnPayments service, CancellationToken cancellationToken) =>
                WithKeyAsync(idempotencyKey, key => service.WithdrawAsync(id, key, cancellationToken)))
            .RequirePolicy(Policies.OwnTenures)
            .WithName("WithdrawClaim")
            .Produces<OwnClaim>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}
