using BuildingHub.Application.Access;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Files;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;
using MoneyAccountKind = BuildingHub.Domain.Treasury.MoneyAccountKind;
using PaymentMethod = BuildingHub.Domain.Payments.PaymentMethod;

namespace BuildingHub.Application.Payments;

/// <summary>Which payments to list, by the day they were paid.</summary>
public sealed record PaymentFilter(DateOnly? From, DateOnly? To, long? ApartmentId, long? TenureId, Contracts.Treasury.MoneyAccountKind? ReceivedIn);

/// <summary>
/// Payments of owners and residents (R-0011 FR-1, R-0010 FR-4, FR-5, FR-8). Recording one raises what is paid of its debts and
/// posts its entry in one transaction, under the building's lock, which reversing a charge takes too: so two payments at once
/// cannot pay the same rial of a debt, and no charge is reversed under a payment.
/// </summary>
public sealed class TenurePayments(
    IAppDb db, TenureDebts debts, TreasuryPosting treasury, StoredFiles files, Idempotency idempotency, AuditLog audit, IUserAccounts users)
{
    /// <summary>Payments, the latest recorded first, or sorted by <c>date</c> or <c>amount</c>.</summary>
    public async Task<Result<PaymentList>> ListAsync(PaymentFilter filter, string? sort, string? dir, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var parsed = ListQuery.Parse(sort, dir, page, pageSize, "date", "amount");
        if (!parsed.IsSuccess)
        {
            return Result.Failure<PaymentList>(parsed.Errors);
        }

        var query = parsed.Value;
        var into = (MoneyAccountKind?)(int?)filter.ReceivedIn;
        var payments = db.Payments.AsNoTracking().Where(p =>
            (filter.From == null || p.PaidOn >= filter.From)
            && (filter.To == null || p.PaidOn <= filter.To)
            && (filter.TenureId == null || p.TenureId == filter.TenureId)
            && (filter.ApartmentId == null || db.Tenures.Any(t => t.Id == p.TenureId && t.ApartmentId == filter.ApartmentId))
            && (into == null || p.ReceivedIn == into));
        var sorted = (query.Sort, query.Descending) switch
        {
            ("date", true) => payments.OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.Id),
            ("date", false) => payments.OrderBy(p => p.PaidOn).ThenBy(p => p.Id),
            ("amount", true) => payments.OrderByDescending(p => p.AmountRials).ThenByDescending(p => p.Id),
            ("amount", false) => payments.OrderBy(p => p.AmountRials).ThenBy(p => p.Id),
            (_, true) => payments.OrderByDescending(p => p.Id),
            (_, false) => payments.OrderBy(p => p.Id),
        };
        var total = await payments.CountAsync(cancellationToken);
        var amount = await payments.Where(p => !db.JournalEntries.Any(r => r.ReversesEntryId == p.JournalEntryId)).SumAsync(p => p.AmountRials, cancellationToken);
        var rows = await sorted.Skip(query.Skip).Take(query.PageSize).Include(p => p.Allocations).ToListAsync(cancellationToken);
        var settled = await SettledAsync(rows, cancellationToken);
        var reversals = await treasury.ReversalsAsync(rows.Select(p => p.JournalEntryId), cancellationToken);
        return new PaymentList(
            await DescribeAsync(rows, settled, reversals, cancellationToken), query.Page, query.PageSize, total, amount);
    }

    public async Task<Result<PaymentDetails>> GetAsync(long id, CancellationToken cancellationToken)
    {
        if (await db.Payments.AsNoTracking().Include(p => p.Allocations).SingleOrDefaultAsync(p => p.Id == id, cancellationToken) is not { } payment)
        {
            return new DomainError(ErrorCodes.NotFound);
        }

        var settled = await SettledAsync([payment], cancellationToken);
        var line = await debts.LinesAsync(settled, cancellationToken);
        var amounts = payment.Allocations.ToDictionary(a => a.ObligationId, a => a.AmountRials);
        var reversals = await treasury.ReversalsAsync([payment.JournalEntryId], cancellationToken);
        var reversal = reversals.Values.SingleOrDefault();
        var entries = await db.JournalEntries.AsNoTracking()
            .Where(e => e.Id == payment.JournalEntryId || e.ReversesEntryId == payment.JournalEntryId)
            .Select(e => new { e.Id, e.EntryDate, e.Description, e.PostedByUserId })
            .ToDictionaryAsync(e => e.Id, cancellationToken);
        var people = await users.FindManyAsync([.. entries.Values.Select(e => e.PostedByUserId).OfType<long>().Distinct()], cancellationToken);
        var entry = entries[payment.JournalEntryId!.Value];
        var claimed = await db.PaymentClaims.AsNoTracking().Where(c => c.Id == payment.ClaimId).Select(c => c.ReceiptFileId).SingleOrDefaultAsync(cancellationToken);
        var receipt = await files.ItemsAsync([payment.ReceiptFileId ?? claimed], cancellationToken);
        return new PaymentDetails(
            (await DescribeAsync([payment], settled, reversals, cancellationToken))[0],
            entry.EntryDate,
            payment.Reference,
            entry.Description,
            receipt.Values.SingleOrDefault(),
            [.. settled.Select(d =>
            {
                var (category, block) = line(d);
                var debt = d.Debt.Debt;
                return new PaidLine(d.Reference, (DebtKind)(int)debt.Kind, category, (Contracts.Ledger.FundCode)(int)debt.Fund, block, amounts[debt.Id]);
            })],
            (Contracts.Ledger.FundCode?)(int?)payment.CreditFund,
            NameOf(entry.PostedByUserId),
            reversal,
            reversal is null ? null : NameOf(entries[reversal.JournalEntryId].PostedByUserId),
            payment.ClaimId);

        string? NameOf(long? userId) => userId is { } user ? people.GetValueOrDefault(user)?.DisplayName : null;
    }

    public async Task<Result<PaymentDetails>> RecordAsync(RecordPaymentRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AnswerAsync(
            await idempotency.RunAsync("payments.payment_recorded", key, input, token => RecordAsync(input, null, token), cancellationToken), cancellationToken);
    }

    /// <summary>Takes a payment back and opens the debts it had paid again (R-0010 FR-8), unless its credit was used
    /// since.</summary>
    public async Task<Result<PaymentDetails>> ReverseAsync(long id, ReverseRecordRequest input, Guid key, CancellationToken cancellationToken) => await AnswerAsync(
        await treasury.ReverseAsync(db.Payments, "payments.payment_reversed", id, input, key, cancellationToken, after: ReopenDebtsAsync), cancellationToken);

    /// <summary>Records a payment inside the caller's transaction, also the one a <paramref name="claim"/> is approved into,
    /// which pays the debts the claim is meant for first (R-0010 FR-4, FR-5).</summary>
    internal async Task<Result<long>> RecordAsync(RecordPaymentRequest input, PaymentClaim? claim, CancellationToken token)
    {
        await treasury.LockLimitsAsync(token);
        var building = await db.Buildings.AsNoTracking().SingleAsync(token);
        if (!building.IsLive)
        {
            return new DomainError(LedgerErrors.BooksNotStarted);
        }

        // What was paid before the books started is part of the opening balances (R-0032 FR-6).
        if (input.PaidOn < building.GoLiveDate)
        {
            return new DomainError(LedgerErrors.NoFiscalYear);
        }

        var today = await treasury.TodayAsync(token);
        var created = Payment.Create(
            input.TenureId, input.PaidOn, today, input.Amount, (PaymentMethod)(int)input.Method, (MoneyAccountKind?)(int?)input.ReceivedIn, input.Reference);
        var errors = new List<DomainError>(created.Errors);
        var tenure = await db.Tenures.AsNoTracking().SingleOrDefaultAsync(t => t.Id == input.TenureId, token);
        if (tenure is null)
        {
            errors.Add(new DomainError(PeopleErrors.UnknownReference, "tenureId"));
        }

        var note = TextRules.OptionalText(input.Note, JournalEntry.DescriptionMaxLength, "note", errors);
        if (await CheckEntryDateAsync(input.PaidOn, input.EntryDate, today, token) is { } wrongDate)
        {
            errors.Add(wrongDate);
        }

        if (errors.Count > 0)
        {
            return Result.Failure<long>(errors);
        }

        // Paid and deactivated debts are looked at only to say of a named one that nothing is open.
        var payment = created.Value;
        var owed = db.Obligations.Where(o => o.TenureId == tenure!.Id && !o.IsCancelled);
        var open = (await debts.RowsAsync(input.Split is null ? owed.Where(Obligation.HasOpen) : owed, token)).Select(r => r.Debt).ToList();
        errors.AddRange(payment.Settle(tenure!.Kind, open, input.Split?.Select(s => new PaymentPart(new DebtKey(s?.ChargeId, s?.OpeningDebtId, s?.MoveId), s?.Amount ?? 0)).ToList(), claim?.Debts.Select(d => d.Key)));
        if (errors.Count > 0)
        {
            return Result.Failure<long>(errors);
        }

        if (input.ReceiptFileId is { } receipt)
        {
            var linked = await files.LinkAsync([receipt], "receiptFileId", 1, imagesOnly: false, token);
            if (!linked.IsSuccess)
            {
                return Result.Failure<long>(linked.Errors);
            }

            payment.Attach(receipt);
        }

        if (claim is not null)
        {
            payment.ApprovedFrom(claim.Id);
        }

        db.Payments.Add(payment);
        var posted = await treasury.PostAsync(payment, payment.Draft(tenure.Kind, open, input.EntryDate ?? input.PaidOn, note), "receivedIn", null, token);
        if (!posted.IsSuccess)
        {
            return Result.Failure<long>(posted.Errors);
        }

        audit.Record("payments.payment_recorded", nameof(Payment), payment.Id, new
        {
            payment.TenureId,
            payment.PaidOn,
            posted.Value.EntryDate,
            Amount = payment.AmountRials,
            Method = payment.Method.ToString(),
            ReceivedIn = payment.ReceivedIn.ToString(),
            Allocations = payment.Allocations.Select(a => new { a.ObligationId, Amount = a.AmountRials }).ToList(),
            Credit = payment.CreditRials,
            CreditFund = payment.CreditFund?.ToString(),
            payment.ReceiptFileId,
            payment.ClaimId,
            payment.JournalEntryId,
        });
        await db.SaveAsync(token);
        return Result.Success(payment.Id);
    }

    /// <summary>The entry has the day of payment; only when that year is closed does the manager choose a later one.</summary>
    private async Task<DomainError?> CheckEntryDateAsync(DateOnly paidOn, DateOnly? entryDate, DateOnly today, CancellationToken token)
    {
        if (entryDate is not { } date || date == paidOn)
        {
            return null;
        }

        if (date < paidOn || date > today)
        {
            return new DomainError(PeopleErrors.OutOfRange, "entryDate");
        }

        return await db.FiscalYears.AnyAsync(y => y.StartDate <= paidOn && paidOn <= y.EndDate && y.Status == FiscalYearStatus.Closed, token)
            ? null
            : new DomainError(PeopleErrors.NotApplicable, "entryDate");
    }

    private async Task<DomainError?> ReopenDebtsAsync(Payment record, CancellationToken token)
    {
        var payment = await db.Payments.AsNoTracking().Include(p => p.Allocations).SingleAsync(p => p.Id == record.Id, token);
        payment.ReopenDebts(await db.Obligations.Where(o => db.PaymentAllocations.Any(a => a.PaymentId == record.Id && a.ObligationId == o.Id)).ToListAsync(token));
        return payment.CreditFund is { } fund ? await debts.CheckCreditLeftAsync(payment.TenureId, fund, token) : null;
    }

    private async Task<Result<PaymentDetails>> AnswerAsync(Result<long> saved, CancellationToken cancellationToken) =>
        saved.IsSuccess ? await GetAsync(saved.Value, cancellationToken) : Result.Failure<PaymentDetails>(saved.Errors);

    /// <summary>The debts the payments paid, in the order debts are paid.</summary>
    private Task<IReadOnlyList<DebtRow>> SettledAsync(IReadOnlyList<Payment> payments, CancellationToken cancellationToken)
    {
        var ids = payments.Select(p => p.Id).ToList();
        return debts.RowsAsync(
            db.Obligations.AsNoTracking().Where(o => db.PaymentAllocations.Any(a => ids.Contains(a.PaymentId) && a.ObligationId == o.Id)), cancellationToken);
    }

    private async Task<IReadOnlyList<PaymentItem>> DescribeAsync(
        IReadOnlyList<Payment> payments, IReadOnlyList<DebtRow> settled, IReadOnlyDictionary<long, RecordReversal> reversals, CancellationToken cancellationToken)
    {
        var payers = (await debts.PayersAsync(payments.Select(p => p.TenureId), cancellationToken)).ToDictionary(p => p.Reference.TenureId, p => p.Reference);
        return [.. payments.Select(p =>
        {
            var paid = p.Allocations.Select(a => a.ObligationId).ToHashSet();
            return new PaymentItem(
                p.Id,
                payers[p.TenureId],
                p.PaidOn,
                (Contracts.Payments.PaymentMethod)(int)p.Method,
                (Contracts.Treasury.MoneyAccountKind)(int)p.ReceivedIn,
                p.AmountRials,
                p.CreditRials,
                [.. settled.Where(d => paid.Contains(d.Debt.Debt.Id)).Select(d => d.Reference).Distinct()],
                p.JournalEntryId!.Value,
                reversals.ContainsKey(p.JournalEntryId.Value));
        })];
    }
}
