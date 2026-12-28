using BuildingHub.Application.Access;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Files;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;
using DebtMoveStatus = BuildingHub.Domain.Payments.DebtMoveStatus;

namespace BuildingHub.Application.Payments;

/// <summary>
/// The debts a resident left behind (R-0011 FR-8, FR-9): moved to the owner at once, or offered to the new resident, who takes
/// them over or lets them go to the owner. Everything runs under the building's lock, like payments, so a debt is never both paid
/// and moved.
/// </summary>
public sealed class DebtMoves(
    IAppDb db,
    TenureDebts debts,
    TreasuryPosting treasury,
    StoredFiles files,
    Idempotency idempotency,
    AuditLog audit,
    IUserAccounts users,
    IRequestContext request,
    TimeProvider clock)
{
    private const string Answered = "payments.debt_offer_answered";

    /// <summary>Moves and offers of the building, or the ones that a tenure left, was asked about or received, the latest
    /// first.</summary>
    public async Task<Result<PagedList<DebtMoveDetails>>> ListAsync(long? tenureId, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var parsed = ListQuery.Parse(null, null, page, pageSize);
        if (!parsed.IsSuccess)
        {
            return Result.Failure<PagedList<DebtMoveDetails>>(parsed.Errors);
        }

        var query = parsed.Value;
        var found = db.DebtMoves.AsNoTracking()
            .Where(m => tenureId == null || m.FromTenureId == tenureId || m.AskedTenureId == tenureId || m.ToTenureId == tenureId);
        var total = await found.CountAsync(cancellationToken);
        var rows = await found.OrderByDescending(m => m.Id).Skip(query.Skip).Take(query.PageSize).Include(m => m.Parts).ToListAsync(cancellationToken);
        return new PagedList<DebtMoveDetails>(await DescribeAsync(rows, cancellationToken), query.Page, query.PageSize, total);
    }

    public async Task<Result<DebtMoveDetails>> GetAsync(long id, CancellationToken cancellationToken) =>
        await db.DebtMoves.AsNoTracking().Include(m => m.Parts).SingleOrDefaultAsync(m => m.Id == id, cancellationToken) is { } move
            ? (await DescribeAsync([move], cancellationToken))[0]
            : new DomainError(ErrorCodes.NotFound);

    /// <summary>What would move of a tenure's debts, and who could owe them.</summary>
    public async Task<Result<MoveTargets>> TargetsAsync(long tenureId, CancellationToken cancellationToken)
    {
        if (await db.Tenures.AsNoTracking().SingleOrDefaultAsync(t => t.Id == tenureId, cancellationToken) is not { } from)
        {
            return new DomainError(ErrorCodes.NotFound);
        }

        var today = await treasury.TodayAsync(cancellationToken);
        var (owner, resident) = (await RunningAsync(from, TenureKind.Ownership, today, cancellationToken), await RunningAsync(from, TenureKind.Residency, today, cancellationToken));
        var payers = await PayersAsync([owner?.Id, resident?.Id], cancellationToken);
        var open = await db.Obligations.AsNoTracking().Where(o => o.TenureId == tenureId).Where(Obligation.HasOpen)
            .SumAsync(o => o.AmountRials - o.PaidRials - o.WrittenOffRials - o.MovedRials, cancellationToken);
        return new MoveTargets(open, payers(owner?.Id), payers(resident?.Id));
    }

    /// <summary>Moves everything the residency still owes to the owner, or asks the new resident.</summary>
    public async Task<Result<DebtMoveDetails>> MoveAsync(MoveDebtsRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AnswerAsync(await idempotency.RunAsync("payments.debt_moved", key, input, token => MoveAsync(input, token), cancellationToken), cancellationToken);
    }

    /// <summary>Records the answer of a resident without an account, or of one who gave it in person.</summary>
    public async Task<Result<DebtMoveDetails>> RecordAnswerAsync(long id, RecordMoveAnswerRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Accept is not { } accepted)
        {
            return new DomainError(PeopleErrors.Required, "accept");
        }

        return await AnswerAsync(
            await idempotency.RunAsync(
                "payments.debt_offer_answer_recorded",
                key,
                new { id, input },
                token => EndAsync(id, null, accepted, (move, now) => RecordAsync(move, now, token), token),
                cancellationToken),
            cancellationToken);

        async Task<IReadOnlyList<DomainError>> RecordAsync(DebtMove move, DateTimeOffset now, CancellationToken token)
        {
            var errors = move.RecordAnswer(accepted, input.Note, input.FileId, request.UserId!.Value, now);
            return errors.Count == 0 && input.FileId is { } file ? (await files.LinkAsync([file], "fileId", 1, imagesOnly: false, token)).Errors : errors;
        }
    }

    /// <summary>Takes an offer back before it was answered.</summary>
    public async Task<Result<DebtMoveDetails>> WithdrawAsync(long id, WithdrawMoveRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        const string Operation = "payments.debt_offer_withdrawn";
        return await AnswerAsync(await idempotency.RunAsync(Operation, key, new { id, input }, WithdrawAsync, cancellationToken), cancellationToken);

        async Task<Result<long>> WithdrawAsync(CancellationToken token)
        {
            await treasury.LockLimitsAsync(token);
            if (await db.DebtMoves.SingleOrDefaultAsync(m => m.Id == id, token) is not { } move)
            {
                return new DomainError(ErrorCodes.NotFound);
            }

            var errors = move.Withdraw(input.Reason, request.UserId!.Value, clock.GetUtcNow());
            if (errors.Count > 0)
            {
                return Result.Failure<long>(errors);
            }

            audit.Record(Operation, nameof(DebtMove), id, new { move.FromTenureId, move.AskedTenureId, Reason = move.EndNote });
            await db.SaveAsync(token);
            return Result.Success(id);
        }
    }

    /// <summary>Takes a move back, until something is paid on it (FR-8): the resident who left owes the debts again.</summary>
    public async Task<Result<DebtMoveDetails>> ReverseAsync(long id, ReverseRecordRequest input, Guid key, CancellationToken cancellationToken) => await AnswerAsync(
        await treasury.ReverseAsync(
            db.DebtMoves,
            "payments.debt_move_reversed",
            id,
            input,
            key,
            cancellationToken,
            check: move => move.JournalEntryId is null ? new DomainError(PaymentErrors.MoveNotMade) : null,
            after: TakeBackAsync),
        cancellationToken);

    /// <summary>The offers that wait for one of the user's <paramref name="own"/> tenures. One with nothing left to take over, or to a
    /// residency that ended meanwhile, is only for the manager to withdraw.</summary>
    internal async Task<IReadOnlyList<OwnDebtOffer>> OffersAsync(IReadOnlyCollection<long> own, CancellationToken cancellationToken)
    {
        var building = await db.Buildings.AsNoTracking().SingleAsync(cancellationToken);
        var today = building.DateOf(clock.GetUtcNow());
        var moves = await db.DebtMoves.AsNoTracking().Include(m => m.Parts)
            .Where(m => m.Status == DebtMoveStatus.Offered && m.AskedTenureId != null && own.Contains(m.AskedTenureId.Value)
                && db.Tenures.Any(t => t.Id == m.AskedTenureId && (t.ToDate == null || t.ToDate >= today)))
            .OrderBy(m => m.Id).ToListAsync(cancellationToken);
        var rows = await OfferedAsync(moves, cancellationToken);
        var line = await debts.LinesAsync(rows, cancellationToken);
        var firstOwed = await debts.FirstTenuresAsync(rows, cancellationToken);
        var leftIds = moves.Select(m => m.FromTenureId).ToList();
        var left = await db.Tenures.AsNoTracking().Where(t => leftIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.ToDate, cancellationToken);
        return [.. moves.Select(m =>
        {
            var amounts = m.StillOpen(rows.Select(r => r.Debt.Debt));
            var offered = rows.Where(r => amounts.ContainsKey(r.Debt.Debt.Id)).GroupBy(r => r.Reference).Select(g =>
            {
                var (first, due) = (g.First(), g.First().Debt.Debt.DueDate);
                var (from, to) = TenureDebts.DaysOf([.. g], firstOwed);
                return new OfferedDebt(first.ChargeName, from, to, due, due < today, g.Sum(r => amounts[r.Debt.Debt.Id].Rials), [.. g.Select(r =>
                {
                    var (category, block) = line(r);
                    var debt = r.Debt.Debt;
                    return new OfferedLine((DebtKind)(int)debt.Kind, category, (Contracts.Ledger.FundCode)(int)debt.Fund, block, amounts[debt.Id].Rials);
                })]);
            }).ToList();
            return new OwnDebtOffer(m.Id, m.AskedTenureId!.Value, building.DateOf(m.MadeAt), left[m.FromTenureId] ?? today, offered.Sum(d => d.Amount), offered);
        }).Where(o => o.Amount > 0)];
    }

    /// <summary>The resident's own answer to an offer to one of their <paramref name="own"/> tenures.</summary>
    internal async Task<Result<OwnDebtOfferAnswer>> AnswerOwnAsync(
        long id, AnswerDebtOfferRequest input, IReadOnlyCollection<long> own, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Accept is not { } accepted)
        {
            return new DomainError(PeopleErrors.Required, "accept");
        }

        var ended = await idempotency.RunAsync(
            Answered,
            key,
            new { id, accepted },
            token => EndAsync(
                id,
                own,
                accepted,
                (move, now) => Task.FromResult<IReadOnlyList<DomainError>>(move.Answer(accepted, request.UserId!.Value, now) is { } refused ? [refused] : []),
                token),
            cancellationToken);
        if (!ended.IsSuccess)
        {
            return Result.Failure<OwnDebtOfferAnswer>(ended.Errors);
        }

        var taken = accepted ? await db.Obligations.AsNoTracking().Where(o => o.MoveId == id).SumAsync(o => o.AmountRials, cancellationToken) : 0;
        return new OwnDebtOfferAnswer(id, accepted, taken);
    }

    private async Task<Result<long>> MoveAsync(MoveDebtsRequest input, CancellationToken token)
    {
        await treasury.LockLimitsAsync(token);
        var today = await treasury.TodayAsync(token);
        var errors = new List<DomainError>();
        var reason = TextRules.RequiredText(input.Reason, DebtMove.NoteMaxLength, "reason", errors);
        if (!Enum.IsDefined(input.To))
        {
            errors.Add(new DomainError(TextRules.InvalidFormat, "to"));
        }

        var from = await db.Tenures.AsNoTracking().SingleOrDefaultAsync(t => t.Id == input.TenureId, token);
        if (from is null)
        {
            errors.Add(new DomainError(PeopleErrors.UnknownReference, "tenureId"));
        }
        else if (from.Kind != TenureKind.Residency)
        {
            errors.Add(new DomainError(PeopleErrors.NotApplicable, "tenureId"));
        }

        if (errors.Count > 0)
        {
            return Result.Failure<long>(errors);
        }

        if (!from!.HasEndedBy(today))
        {
            return new DomainError(PaymentErrors.ResidencyNotEnded);
        }

        if (await db.DebtMoves.AnyAsync(m => m.FromTenureId == from.Id && m.Status == DebtMoveStatus.Offered, token))
        {
            return new DomainError(PaymentErrors.MoveWaiting);
        }

        var kind = input.To == MoveReceiver.Owner ? TenureKind.Ownership : TenureKind.Residency;
        if (await RunningAsync(from, kind, today, token) is not { } receiver)
        {
            return new DomainError(PaymentErrors.NoReceiver);
        }

        var open = (await debts.RowsAsync(db.Obligations.Where(o => o.TenureId == from.Id).Where(Obligation.HasOpen), token)).Select(r => r.Debt).ToList();
        var started = DebtMove.Start(from.Id, kind == TenureKind.Residency ? receiver.Id : null, open, reason, request.UserId!.Value, clock.GetUtcNow());
        if (!started.IsSuccess)
        {
            return Result.Failure<long>(started.Errors);
        }

        if (await debts.CheckNoClaimAsync(from.Id, [.. open.Select(d => d.Key).Distinct()], token) is { } waiting)
        {
            return waiting;
        }

        // The debts that move name the move, so it is saved first.
        var move = started.Value;
        db.DebtMoves.Add(move);
        await db.SaveAsync(token);
        if (kind == TenureKind.Ownership && await CarryAsync(move, from, receiver, open, today, token) is { Count: > 0 } refused)
        {
            return Result.Failure<long>(refused);
        }

        audit.Record(kind == TenureKind.Ownership ? "payments.debt_moved" : "payments.debt_offered", nameof(DebtMove), move.Id, new
        {
            move.FromTenureId,
            move.AskedTenureId,
            move.ToTenureId,
            Amount = Money.Sum(move.Parts.Select(p => p.Amount)).Rials,
            Parts = move.Parts.Select(p => new { p.ObligationId, Amount = p.AmountRials }).ToList(),
            move.Reason,
            move.JournalEntryId,
        });
        await db.SaveAsync(token);
        return Result.Success(move.Id);
    }

    /// <summary>Ends an offer with its answer and moves the debts to who owes them by it. <paramref name="own"/> are the tenures of a
    /// resident who answers, null for the manager.</summary>
    private async Task<Result<long>> EndAsync(
        long id, IReadOnlyCollection<long>? own, bool accepted, Func<DebtMove, DateTimeOffset, Task<IReadOnlyList<DomainError>>> answer, CancellationToken token)
    {
        await treasury.LockLimitsAsync(token);
        if (await db.DebtMoves.Include(m => m.Parts).SingleOrDefaultAsync(m => m.Id == id, token) is not { } move
            || (own is not null && (move.AskedTenureId is not { } mine || !own.Contains(mine))))
        {
            return new DomainError(ErrorCodes.NotFound);
        }

        var errors = await answer(move, clock.GetUtcNow());
        if (errors.Count > 0)
        {
            return Result.Failure<long>(errors);
        }

        var today = await treasury.TodayAsync(token);
        var from = await db.Tenures.AsNoTracking().SingleAsync(t => t.Id == move.FromTenureId, token);
        var asked = await db.Tenures.AsNoTracking().SingleAsync(t => t.Id == move.AskedTenureId, token);

        // Who moved out meanwhile takes no debts over, but may still say no.
        var receiver = !accepted ? await RunningAsync(from, TenureKind.Ownership, today, token) : asked.HasEndedBy(today) ? null : asked;
        if (accepted && receiver is null)
        {
            return new DomainError(PaymentErrors.NoReceiver);
        }

        var ids = move.Parts.Select(p => p.ObligationId).ToList();
        var offered = (await debts.RowsAsync(db.Obligations.Where(o => ids.Contains(o.Id)), token)).Select(r => r.Debt).ToList();
        var open = move.StillOpen(offered.Select(d => d.Debt));
        if (await debts.CheckNoClaimAsync(from.Id, [.. offered.Where(d => open.ContainsKey(d.Debt.Id)).Select(d => d.Key).Distinct()], token) is { } waiting)
        {
            return waiting;
        }

        // An answer of no is kept, also when nothing is left to move or nobody owns the apartment now.
        if ((accepted || (receiver is not null && open.Count > 0)) && await CarryAsync(move, from, receiver!, offered, today, token) is { Count: > 0 } refused)
        {
            return Result.Failure<long>(refused);
        }

        audit.Record(Answered, nameof(DebtMove), id, new
        {
            move.FromTenureId,
            move.AskedTenureId,
            move.ToTenureId,
            IsAccepted = accepted,
            Amount = move.ToTenureId is null ? 0 : Money.Sum(open.Values).Rials,
            move.IsAnswerRecorded,
            Note = move.EndNote,
            move.AnswerFileId,
            move.JournalEntryId,
        });
        await db.SaveAsync(token);
        return Result.Success(id);
    }

    private async Task<IReadOnlyList<DomainError>> CarryAsync(DebtMove move, Tenure from, Tenure to, IReadOnlyList<TenureDebt> open, DateOnly today, CancellationToken token)
    {
        var moved = move.MoveTo(from, to, open, today);
        if (!moved.IsSuccess)
        {
            return moved.Errors;
        }

        var (received, draft) = moved.Value;
        db.Obligations.AddRange(received);
        return (await treasury.PostAsync(move, draft, null, null, token)).Errors;
    }

    private async Task<DomainError?> TakeBackAsync(DebtMove record, CancellationToken token)
    {
        var received = await db.Obligations.Where(o => o.MoveId == record.Id).ToListAsync(token);
        var firstIds = received.Select(o => o.MovedFromId).ToList();
        var keys = (await debts.RowsAsync(db.Obligations.AsNoTracking().Where(o => o.MoveId == record.Id), token)).Select(r => r.Debt.Key).Distinct().ToList();
        return record.TakeBack(received, await db.Obligations.Where(o => firstIds.Contains(o.Id)).ToListAsync(token))
            ?? await debts.CheckNoClaimAsync(record.ToTenureId!.Value, keys, token);
    }

    /// <summary>The ownership or residency of the same apartment that runs today, other than <paramref name="from"/>
    /// itself.</summary>
    private Task<Tenure?> RunningAsync(Tenure from, TenureKind kind, DateOnly today, CancellationToken token) => db.Tenures.AsNoTracking().SingleOrDefaultAsync(
        t => t.ApartmentId == from.ApartmentId && t.Id != from.Id && t.Kind == kind && t.FromDate <= today && (t.ToDate == null || t.ToDate >= today), token);

    private async Task<Result<DebtMoveDetails>> AnswerAsync(Result<long> saved, CancellationToken cancellationToken) =>
        saved.IsSuccess ? await GetAsync(saved.Value, cancellationToken) : Result.Failure<DebtMoveDetails>(saved.Errors);

    private async Task<Func<long?, PayerReference?>> PayersAsync(IEnumerable<long?> tenureIds, CancellationToken cancellationToken)
    {
        var payers = (await debts.PayersAsync(tenureIds.OfType<long>(), cancellationToken)).ToDictionary(p => p.Reference.TenureId, p => p.Reference);
        return id => id is { } tenure ? payers[tenure] : null;
    }

    private Task<IReadOnlyList<DebtRow>> OfferedAsync(IEnumerable<DebtMove> moves, CancellationToken cancellationToken)
    {
        var ids = moves.SelectMany(m => m.Parts).Select(p => p.ObligationId).Distinct().ToList();
        return debts.RowsAsync(db.Obligations.AsNoTracking().Where(o => ids.Contains(o.Id)), cancellationToken);
    }

    private async Task<IReadOnlyList<DebtMoveDetails>> DescribeAsync(IReadOnlyList<DebtMove> rows, CancellationToken cancellationToken)
    {
        var first = await OfferedAsync(rows, cancellationToken);
        var line = await debts.LinesAsync(first, cancellationToken);
        var ids = rows.Select(m => m.Id).ToList();
        var received = (await db.Obligations.AsNoTracking().Where(o => o.MoveId != null && ids.Contains(o.MoveId.Value))
                .Select(o => new { Move = o.MoveId!.Value, From = o.MovedFromId!.Value, o.AmountRials }).ToListAsync(cancellationToken))
            .ToLookup(o => o.Move);
        var payers = await PayersAsync(rows.SelectMany(m => new[] { m.FromTenureId, m.AskedTenureId, m.ToTenureId }), cancellationToken);
        var reversals = await treasury.ReversalsAsync(rows.Select(m => m.JournalEntryId), cancellationToken);
        var reversalIds = reversals.Values.Select(r => r.JournalEntryId).ToList();
        var reversedBy = await db.JournalEntries.AsNoTracking().Where(e => reversalIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.PostedByUserId, cancellationToken);
        var people = await users.FindManyAsync(
            [.. rows.SelectMany(m => new[] { m.MadeByUserId, m.EndedByUserId }).Concat(reversedBy.Values).OfType<long>().Distinct()], cancellationToken);
        var answers = await files.ItemsAsync(rows.Select(m => m.AnswerFileId), cancellationToken);
        return [.. rows.Select(m =>
        {
            var amounts = m.JournalEntryId is not null ? received[m.Id].ToDictionary(o => o.From, o => o.AmountRials)
                : m.Status == DebtMoveStatus.Offered ? m.StillOpen(first.Select(r => r.Debt.Debt)).ToDictionary(o => o.Key, o => o.Value.Rials)
                : m.Parts.ToDictionary(p => p.ObligationId, p => p.AmountRials);
            var reversal = m.JournalEntryId is { } entry ? reversals.GetValueOrDefault(entry) : null;
            return new DebtMoveDetails(
                m.Id,
                payers(m.FromTenureId)!,
                payers(m.AskedTenureId),
                payers(m.ToTenureId),
                (Contracts.Payments.DebtMoveStatus)(int)m.Status,
                amounts.Values.Sum(),
                [.. first.Where(r => amounts.ContainsKey(r.Debt.Debt.Id)).Select(r =>
                {
                    var (category, block) = line(r);
                    var debt = r.Debt.Debt;
                    return new PaidLine(r.Reference, (DebtKind)(int)debt.Kind, category, (Contracts.Ledger.FundCode)(int)debt.Fund, block, amounts[debt.Id]);
                })],
                m.Reason,
                m.MadeAt,
                NameOf(m.MadeByUserId),
                m.EndedAt is { } at
                    ? new DebtMoveEnd(at, NameOf(m.EndedByUserId), m.IsAnswerRecorded, m.EndNote, m.AnswerFileId is { } file ? answers[file] : null)
                    : null,
                m.MovedOn,
                m.JournalEntryId,
                reversal,
                reversal is null ? null : NameOf(reversedBy[reversal.JournalEntryId]));
        })];

        string? NameOf(long? user) => user is { } id ? people.GetValueOrDefault(id)?.DisplayName : null;
    }
}
