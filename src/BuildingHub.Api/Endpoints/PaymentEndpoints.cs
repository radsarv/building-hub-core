using BuildingHub.Api.Access;
using BuildingHub.Application.Payments;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;
using Microsoft.AspNetCore.Mvc;
using static BuildingHub.Api.Endpoints.LedgerEndpoints;

namespace BuildingHub.Api.Endpoints;

/// <summary>Payments of owners and residents and what they owe (R-0011, R-0010 FR-4 and FR-8), under
/// <c>/buildings/{route}/payments</c>. The active manager records and reverses payments with an <c>Idempotency-Key</c> header
/// (ADR 0010); the auditor and the administrator read.</summary>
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
        return building;
    }
}
