using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Payments;

/// <summary>Deactivates debts more than two years overdue and makes them effective again (R-0011 FR-10). Nothing is posted: a
/// deactivated debt stays in the ledger, but is not counted as owed and takes no payment, credit or write-off. It runs under
/// the building's lock, like everything that pays debts.</summary>
public sealed class DebtStatuses(
    IAppDb db, TenureDebts debts, TreasuryPosting treasury, Idempotency idempotency, AuditLog audit, IRequestContext request, TimeProvider clock)
{
    public Task<Result<PayerAccount>> DeactivateAsync(long tenureId, ChangeDebtStatusRequest input, Guid key, CancellationToken cancellationToken) =>
        ChangeAsync(DebtStatusAction.Deactivated, "payments.debt_deactivated", tenureId, input, key, cancellationToken);

    public Task<Result<PayerAccount>> ReactivateAsync(long tenureId, ChangeDebtStatusRequest input, Guid key, CancellationToken cancellationToken) =>
        ChangeAsync(DebtStatusAction.Reactivated, "payments.debt_reactivated", tenureId, input, key, cancellationToken);

    private async Task<Result<PayerAccount>> ChangeAsync(
        DebtStatusAction action, string operation, long tenureId, ChangeDebtStatusRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var changed = await idempotency.RunAsync(operation, key, new { tenureId, input }, token => ChangeAsync(action, operation, tenureId, input, token), cancellationToken);
        return changed.IsSuccess ? await debts.GetAsync(tenureId, cancellationToken) : Result.Failure<PayerAccount>(changed.Errors);
    }

    private async Task<Result<long>> ChangeAsync(DebtStatusAction action, string operation, long tenureId, ChangeDebtStatusRequest input, CancellationToken token)
    {
        await treasury.LockLimitsAsync(token);
        if (!await db.Tenures.AnyAsync(t => t.Id == tenureId, token))
        {
            return new DomainError(ErrorCodes.NotFound);
        }

        var errors = new List<DomainError>();
        var reason = TextRules.RequiredText(input.Reason, DebtStatusChange.ReasonMaxLength, "reason", errors);
        var debt = new DebtKey(input.ChargeId, input.OpeningDebtId, input.MoveId);
        var lines = (await debts.RowsAsync(db.Obligations.Where(o => o.TenureId == tenureId && !o.IsCancelled), token))
            .Select(r => r.Debt).Where(d => d.Key == debt).ToList();
        if (lines.Count == 0)
        {
            errors.Add(new DomainError(PeopleErrors.UnknownReference, input.OpeningDebtId is null ? "chargeId" : "openingDebtId"));
        }

        if (errors.Count > 0)
        {
            return Result.Failure<long>(errors);
        }

        var made = DebtStatusChange.Make(action, lines, await treasury.TodayAsync(token), reason, request.UserId!.Value, clock.GetUtcNow());
        if (!made.IsSuccess)
        {
            return Result.Failure<long>(made.Errors);
        }

        if (action == DebtStatusAction.Deactivated && await debts.CheckNoClaimAsync(tenureId, [debt], token) is { } waiting)
        {
            return waiting;
        }

        var change = made.Value;
        db.DebtStatusChanges.Add(change);
        await db.SaveAsync(token);
        audit.Record(operation, nameof(DebtStatusChange), change.Id, new
        {
            change.TenureId,
            change.ChargeId,
            change.OpeningDebtId,
            change.MoveId,
            Amount = Money.Sum(lines.Select(l => l.Debt.Unsettled)).Rials,
            Reason = reason,
        });
        await db.SaveAsync(token);
        return Result.Success(change.Id);
    }
}
