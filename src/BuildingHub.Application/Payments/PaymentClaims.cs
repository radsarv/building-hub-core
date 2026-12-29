using BuildingHub.Application.Access;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Files;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;
using ClaimStatus = BuildingHub.Domain.Payments.ClaimStatus;
using PaymentMethod = BuildingHub.Domain.Payments.PaymentMethod;

namespace BuildingHub.Application.Payments;

/// <summary>Which claims to list.</summary>
public sealed record ClaimFilter(Contracts.Payments.ClaimStatus? Status, long? ApartmentId, long? TenureId);

/// <summary>
/// Claims of owners and residents that they paid (R-0010 FR-1 to FR-7). Approving one records its payment in the same
/// transaction. Reviewing and withdrawing take the building's lock, so a claim ends once (AC-4). What payers themselves see
/// and send is in <see cref="OwnPayments"/>.
/// </summary>
public sealed class PaymentClaims(
    IAppDb db,
    TenureDebts debts,
    TenurePayments payments,
    TreasuryPosting treasury,
    StoredFiles files,
    Idempotency idempotency,
    AuditLog audit,
    IUserAccounts users,
    Messaging.Notices notices,
    DataScopes scopes,
    IRequestContext request,
    TimeProvider clock)
{
    /// <summary>Claims, the latest first, or sorted by <c>date</c> or <c>amount</c>.</summary>
    public async Task<Result<ClaimList>> ListAsync(ClaimFilter filter, string? sort, string? dir, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var parsed = ListQuery.Parse(sort, dir, page, pageSize, "date", "amount");
        if (!parsed.IsSuccess)
        {
            return Result.Failure<ClaimList>(parsed.Errors);
        }

        var query = parsed.Value;
        var status = (ClaimStatus?)(int?)filter.Status;
        var claims = db.PaymentClaims.AsNoTracking().Where(c =>
            (status == null || c.Status == status)
            && (filter.TenureId == null || c.TenureId == filter.TenureId)
            && (filter.ApartmentId == null || db.Tenures.Any(t => t.Id == c.TenureId && t.ApartmentId == filter.ApartmentId)));
        var sorted = (query.Sort, query.Descending) switch
        {
            ("date", true) => claims.OrderByDescending(c => c.PaidOn).ThenByDescending(c => c.Id),
            ("date", false) => claims.OrderBy(c => c.PaidOn).ThenBy(c => c.Id),
            ("amount", true) => claims.OrderByDescending(c => c.AmountRials).ThenByDescending(c => c.Id),
            ("amount", false) => claims.OrderBy(c => c.AmountRials).ThenBy(c => c.Id),
            (_, true) => claims.OrderByDescending(c => c.Id),
            (_, false) => claims.OrderBy(c => c.Id),
        };
        var total = await claims.CountAsync(cancellationToken);
        var amount = await claims.SumAsync(c => c.AmountRials, cancellationToken);
        var rows = await sorted.Skip(query.Skip).Take(query.PageSize).ToListAsync(cancellationToken);
        return new ClaimList(await DescribeAsync(rows, await OutcomesAsync(rows, cancellationToken), cancellationToken), query.Page, query.PageSize, total, amount);
    }

    public async Task<Result<ClaimDetails>> GetAsync(long id, CancellationToken cancellationToken)
    {
        if (await db.PaymentClaims.AsNoTracking().Include(c => c.Debts).SingleOrDefaultAsync(c => c.Id == id, cancellationToken) is not { } claim)
        {
            return new DomainError(ErrorCodes.NotFound);
        }

        var outcomes = await OutcomesAsync([claim], cancellationToken);
        var receipt = await files.ItemsAsync([claim.ReceiptFileId], cancellationToken);
        var named = await NameDebtsAsync([claim], cancellationToken);
        var outcome = outcomes.GetValueOrDefault(claim.Id);
        var people = await users.FindManyAsync(
            [.. new[] { claim.SentByUserId, outcome?.Review.ByUserId, outcome?.Reversal?.ByUserId }.OfType<long>().Distinct()], cancellationToken);
        return new ClaimDetails(
            (await DescribeAsync([claim], outcomes, cancellationToken))[0],
            claim.Reference,
            receipt.Values.SingleOrDefault(),
            claim.ReceiptText,
            named(claim),
            await SimilarAsync(claim, cancellationToken),
            CanWithdraw(claim),
            History(claim, outcome, userId => people.GetValueOrDefault(userId)?.DisplayName));
    }

    /// <summary>Keeps money the manager has not seen yet as a claim of its payer (R-0010 FR-2).</summary>
    public async Task<Result<ClaimDetails>> RecordAsync(SendClaimRequest input, Guid key, CancellationToken cancellationToken) =>
        await AnswerAsync(await SendAsync(input, null, key, cancellationToken), cancellationToken);

    /// <summary>Approves a claim and records its payment (R-0010 FR-3 to FR-5).</summary>
    public async Task<Result<ClaimDetails>> ApproveAsync(long id, ApproveClaimRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AnswerAsync(
            await EndAsync(
                "payments.claim_approved",
                id,
                key,
                new { id, input },
                null,
                async (claim, token) => claim.Approve(input.Amount ?? claim.AmountRials, input.Reason, request.UserId!.Value, await IsOwnAsync(claim, token), clock.GetUtcNow()),
                cancellationToken,
                after: (claim, review, token) => payments.RecordAsync(
                    new RecordPaymentRequest(
                        claim.TenureId,
                        claim.PaidOn,
                        review.ApprovedRials!.Value,
                        (Contracts.Payments.PaymentMethod)(int)claim.Method,
                        input.ReceivedIn,
                        input.Split,
                        claim.Reference,
                        input.Note,
                        input.EntryDate),
                    claim,
                    token)),
            cancellationToken);
    }

    public async Task<Result<ClaimDetails>> RejectAsync(long id, RejectClaimRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AnswerAsync(
            await EndAsync(
                "payments.claim_rejected",
                id,
                key,
                new { id, input },
                null,
                async (claim, token) => claim.Reject(input.Reason, request.UserId!.Value, await IsOwnAsync(claim, token), clock.GetUtcNow()),
                cancellationToken),
            cancellationToken);
    }

    /// <summary>Takes back a claim the manager sent or recorded.</summary>
    public async Task<Result<ClaimDetails>> WithdrawAsync(long id, Guid key, CancellationToken cancellationToken) =>
        await AnswerAsync(await WithdrawAsync(id, null, key, cancellationToken), cancellationToken);

    /// <summary>Saves a claim of one of the user's <paramref name="own"/> tenures, or of any tenure for the manager when it is
    /// null.</summary>
    internal async Task<Result<long>> SendAsync(SendClaimRequest input, IReadOnlyCollection<long>? own, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await idempotency.RunAsync("payments.claim_sent", key, new { input, ForOthers = own is null }, token => SendAsync(input, own, token), cancellationToken);
    }

    /// <summary>Takes back a claim the user sent (R-0010 FR-7), one of <paramref name="own"/> tenures when they are given.</summary>
    internal Task<Result<long>> WithdrawAsync(long id, IReadOnlyCollection<long>? own, Guid key, CancellationToken cancellationToken) => EndAsync(
        "payments.claim_withdrawn",
        id,
        key,
        new { id },
        own,
        (claim, _) => Task.FromResult(claim.SentByUserId == request.UserId
            ? claim.Withdraw(request.UserId.Value, clock.GetUtcNow())
            : new DomainError(PaymentErrors.ClaimNotSender)),
        cancellationToken);

    internal bool CanWithdraw(PaymentClaim claim) => claim.Status == ClaimStatus.Submitted && claim.SentByUserId == request.UserId;

    /// <summary>Everything that happened to a claim, the first first. <paramref name="nameOf"/> is null for payers, who are not
    /// told who acted for the manager.</summary>
    internal IReadOnlyList<ClaimEvent> History(PaymentClaim claim, ClaimOutcome? outcome, Func<long, string?>? nameOf)
    {
        var events = new List<ClaimEvent>
        {
            new(ClaimEventKind.Sent, claim.SentAt, Actor(claim.SentByUserId, claim.IsRecordedByManager), nameOf?.Invoke(claim.SentByUserId), claim.AmountRials, null),
        };
        if (outcome?.Review is { } review)
        {
            var kind = review.Action switch
            {
                ClaimAction.Approved => ClaimEventKind.Approved,
                ClaimAction.Rejected => ClaimEventKind.Rejected,
                _ => ClaimEventKind.Withdrawn,
            };
            var byManager = review.Action != ClaimAction.Withdrawn || claim.IsRecordedByManager;
            events.Add(new ClaimEvent(kind, review.At, Actor(review.ByUserId, byManager), nameOf?.Invoke(review.ByUserId), review.ApprovedRials, review.Reason));
        }

        if (outcome?.Reversal is { } reversal)
        {
            events.Add(new ClaimEvent(
                ClaimEventKind.Reversed,
                reversal.At,
                Actor(reversal.ByUserId, true),
                reversal.ByUserId is { } user ? nameOf?.Invoke(user) : null,
                null,
                reversal.Reason));
        }

        return events;

        ClaimActor Actor(long? userId, bool manager) => userId == request.UserId ? ClaimActor.You : manager ? ClaimActor.Manager : ClaimActor.Payer;
    }

    /// <summary>The claims that ended, by claim.</summary>
    internal async Task<IReadOnlyDictionary<long, ClaimOutcome>> OutcomesAsync(IReadOnlyList<PaymentClaim> claims, CancellationToken cancellationToken)
    {
        var ids = claims.Select(c => c.Id).ToList();
        var reviews = await db.ClaimReviews.AsNoTracking().Where(r => ids.Contains(r.ClaimId)).ToListAsync(cancellationToken);
        var paid = await db.Payments.AsNoTracking().Where(p => p.ClaimId != null && ids.Contains(p.ClaimId.Value))
            .Select(p => new { ClaimId = p.ClaimId!.Value, p.Id, p.JournalEntryId })
            .ToDictionaryAsync(p => p.ClaimId, cancellationToken);
        var entries = paid.Values.Select(p => p.JournalEntryId).ToList();
        var reversals = await db.JournalEntries.AsNoTracking().Where(e => e.ReversesEntryId != null && entries.Contains(e.ReversesEntryId))
            .Select(e => new { EntryId = e.ReversesEntryId!.Value, Reversal = new ClaimReversal(e.PostedAt, e.PostedByUserId, e.Description) })
            .ToDictionaryAsync(e => e.EntryId, e => e.Reversal, cancellationToken);
        return reviews.ToDictionary(r => r.ClaimId, r =>
        {
            var payment = paid.GetValueOrDefault(r.ClaimId);
            return new ClaimOutcome(r, payment?.Id, payment?.JournalEntryId is { } entry ? reversals.GetValueOrDefault(entry) : null);
        });
    }

    /// <summary>Names the debts the claims are meant for.</summary>
    internal async Task<Func<PaymentClaim, IReadOnlyList<DebtReference>>> NameDebtsAsync(IReadOnlyList<PaymentClaim> claims, CancellationToken cancellationToken)
    {
        var ids = claims.SelectMany(c => c.Debts).Select(d => d.ChargeId).OfType<long>().Distinct().ToList();
        var names = await db.ChargeBatches.AsNoTracking().Where(b => ids.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, cancellationToken);
        return claim => [.. claim.Debts.OrderBy(d => d.Id).Select(d => new DebtReference(d.ChargeId, d.OpeningDebtId, d.ChargeId is { } charge ? names[charge] : null, d.MoveId))];
    }

    private async Task<Result<long>> SendAsync(SendClaimRequest input, IReadOnlyCollection<long>? own, CancellationToken token)
    {
        var building = await db.Buildings.AsNoTracking().SingleAsync(token);
        if (!building.IsLive)
        {
            return new DomainError(LedgerErrors.BooksNotStarted);
        }

        // It could never be approved: what was paid before the books started is in the opening balances (R-0032 FR-6).
        if (input.PaidOn < building.GoLiveDate)
        {
            return new DomainError(LedgerErrors.NoFiscalYear);
        }

        var created = PaymentClaim.Create(
            new PaymentClaimInput(input.TenureId, input.PaidOn, input.Amount, (PaymentMethod)(int)input.Method, input.Reference, input.ReceiptText),
            await treasury.TodayAsync(token),
            request.UserId!.Value,
            own is null,
            clock.GetUtcNow());
        var errors = new List<DomainError>(created.Errors);
        if (own is null ? !await db.Tenures.AnyAsync(t => t.Id == input.TenureId, token) : !own.Contains(input.TenureId))
        {
            errors.Add(new DomainError(PeopleErrors.UnknownReference, "tenureId"));
        }

        if (errors.Count > 0)
        {
            return Result.Failure<long>(errors);
        }

        var claim = created.Value;
        if (input.For is { Count: > 0 } named)
        {
            var open = await debts.RowsAsync(
                db.Obligations.AsNoTracking().Where(o => o.TenureId == claim.TenureId).Where(Obligation.HasOpen), token);
            errors.AddRange(claim.MeantFor([.. named.Select(d => new DebtKey(d?.ChargeId, d?.OpeningDebtId, d?.MoveId))], open.Select(r => r.Debt)));
            if (errors.Count > 0)
            {
                return Result.Failure<long>(errors);
            }
        }

        if (input.ReceiptFileId is { } receipt)
        {
            var linked = await files.LinkAsync([receipt], "receiptFileId", 1, imagesOnly: false, token);
            if (!linked.IsSuccess)
            {
                return Result.Failure<long>(linked.Errors);
            }

            claim.Attach(receipt);
        }

        db.PaymentClaims.Add(claim);
        await db.SaveAsync(token);
        audit.Record("payments.claim_sent", nameof(PaymentClaim), claim.Id, new
        {
            claim.TenureId,
            claim.PaidOn,
            Amount = claim.AmountRials,
            Method = claim.Method.ToString(),
            For = claim.Debts.Select(d => new { d.ChargeId, d.OpeningDebtId, d.MoveId }).ToList(),
            claim.ReceiptFileId,
            HasReceiptText = claim.ReceiptText is not null,
            claim.IsRecordedByManager,
        });
        await notices.ClaimSentAsync(claim, token);
        await db.SaveAsync(token);
        return Result.Success(claim.Id);
    }

    /// <summary>Ends the wait of a claim once, under the building's lock. <paramref name="after"/> does what follows from it in
    /// the same transaction.</summary>
    private Task<Result<long>> EndAsync(
        string operation,
        long id,
        Guid key,
        object input,
        IReadOnlyCollection<long>? own,
        Func<PaymentClaim, CancellationToken, Task<Result<ClaimReview>>> end,
        CancellationToken cancellationToken,
        Func<PaymentClaim, ClaimReview, CancellationToken, Task<Result<long>>>? after = null) => idempotency.RunAsync(
        operation,
        key,
        input,
        async token =>
        {
            await treasury.LockLimitsAsync(token);
            if (await db.PaymentClaims.Include(c => c.Debts).SingleOrDefaultAsync(c => c.Id == id, token) is not { } claim || own?.Contains(claim.TenureId) == false)
            {
                return new DomainError(ErrorCodes.NotFound);
            }

            var ended = await end(claim, token);
            if (!ended.IsSuccess)
            {
                return Result.Failure<long>(ended.Errors);
            }

            var review = ended.Value;
            db.ClaimReviews.Add(review);
            long? paymentId = null;
            if (after is not null)
            {
                var followed = await after(claim, review, token);
                if (!followed.IsSuccess)
                {
                    return Result.Failure<long>(followed.Errors);
                }

                paymentId = followed.Value;
            }

            audit.Record(operation, nameof(PaymentClaim), id, new { Amount = claim.AmountRials, ApprovedAmount = review.ApprovedRials, review.Reason, review.IsOwn, PaymentId = paymentId });
            await notices.ClaimReviewedAsync(claim, review, token);
            await db.SaveAsync(token);
            return Result.Success(id);
        },
        cancellationToken);

    private async Task<Result<ClaimDetails>> AnswerAsync(Result<long> saved, CancellationToken cancellationToken) =>
        saved.IsSuccess ? await GetAsync(saved.Value, cancellationToken) : Result.Failure<ClaimDetails>(saved.Errors);

    private async Task<bool> IsOwnAsync(PaymentClaim claim, CancellationToken cancellationToken) =>
        (await scopes.OwnTenuresAsync(cancellationToken)).Any(t => t.TenureId == claim.TenureId);

    /// <summary>What may be the same money (R-0010 FR-3): claims of the tenure that wait or are in the books, and payments
    /// recorded without a claim.</summary>
    private async Task<IReadOnlyList<SimilarPayment>> SimilarAsync(PaymentClaim claim, CancellationToken cancellationToken)
    {
        var inForce = db.Payments.AsNoTracking().Where(p => p.TenureId == claim.TenureId && !db.JournalEntries.Any(r => r.ReversesEntryId == p.JournalEntryId));
        var claims = await db.PaymentClaims.AsNoTracking()
            .Where(c => c.Id != claim.Id && c.TenureId == claim.TenureId
                && (c.Status == ClaimStatus.Submitted || inForce.Any(p => p.ClaimId == c.Id))
                && ((claim.Reference != null && c.Reference == claim.Reference) || (c.AmountRials == claim.AmountRials && c.PaidOn == claim.PaidOn)))
            .OrderBy(c => c.Id)
            .Select(c => new SimilarPayment(c.Id, null, c.PaidOn, c.AmountRials, c.Reference))
            .ToListAsync(cancellationToken);
        var recorded = await inForce
            .Where(p => p.ClaimId == null
                && ((claim.Reference != null && p.Reference == claim.Reference) || (p.AmountRials == claim.AmountRials && p.PaidOn == claim.PaidOn)))
            .OrderBy(p => p.Id)
            .Select(p => new SimilarPayment(null, p.Id, p.PaidOn, p.AmountRials, p.Reference))
            .ToListAsync(cancellationToken);
        return [.. claims, .. recorded];
    }

    private async Task<IReadOnlyList<ClaimItem>> DescribeAsync(
        IReadOnlyList<PaymentClaim> claims, IReadOnlyDictionary<long, ClaimOutcome> outcomes, CancellationToken cancellationToken)
    {
        var payers = (await debts.PayersAsync(claims.Select(c => c.TenureId), cancellationToken)).ToDictionary(p => p.Reference.TenureId, p => p.Reference);

        // One that waits is the manager's own when the tenure is; a reviewed one, when it was the reviewer's.
        var manager = await db.ManagementTerms.AsNoTracking().Where(t => t.EndedAt == null).Select(t => (long?)t.UserId).SingleOrDefaultAsync(cancellationToken);
        var managers = manager is { } user ? (await scopes.TenuresOfUserAsync(user, cancellationToken)).Select(t => t.TenureId).ToHashSet() : [];
        return [.. claims.Select(c =>
        {
            var outcome = outcomes.GetValueOrDefault(c.Id);
            return new ClaimItem(
                c.Id,
                payers[c.TenureId],
                (Contracts.Payments.ClaimStatus)(int)c.Status,
                c.AmountRials,
                outcome?.Review.ApprovedRials,
                c.PaidOn,
                (Contracts.Payments.PaymentMethod)(int)c.Method,
                c.SentAt,
                c.ReceiptFileId is not null || c.ReceiptText is not null,
                c.IsRecordedByManager,
                outcome is null ? managers.Contains(c.TenureId) : outcome.Review.IsOwn,
                outcome?.PaymentId,
                outcome?.Reversal is not null);
        })];
    }
}

/// <summary>How a claim ended: its review, the payment it became, and that payment's reversal.</summary>
internal sealed record ClaimOutcome(ClaimReview Review, long? PaymentId, ClaimReversal? Reversal);

internal sealed record ClaimReversal(DateTimeOffset At, long? ByUserId, string Reason);
