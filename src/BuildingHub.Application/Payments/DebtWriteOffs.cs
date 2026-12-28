using BuildingHub.Application.Access;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Payments;

/// <summary>Debts of ended tenures that the shortfall coverage reserve bears (R-0011 FR-7), and their reversal. Like payments,
/// both run under the building's lock, so a rial is never both paid and written off.</summary>
public sealed class DebtWriteOffs(IAppDb db, TenureDebts debts, TreasuryPosting treasury, Idempotency idempotency, AuditLog audit, IUserAccounts users)
{
    /// <summary>Write-offs of the building or of one tenure, the latest first.</summary>
    public async Task<Result<PagedList<WriteOffDetails>>> ListAsync(long? tenureId, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var parsed = ListQuery.Parse(null, null, page, pageSize);
        if (!parsed.IsSuccess)
        {
            return Result.Failure<PagedList<WriteOffDetails>>(parsed.Errors);
        }

        var query = parsed.Value;
        var found = db.WriteOffs.AsNoTracking().Where(w => tenureId == null || w.TenureId == tenureId);
        var total = await found.CountAsync(cancellationToken);
        var rows = await found.OrderByDescending(w => w.Id).Skip(query.Skip).Take(query.PageSize).Include(w => w.Parts).ToListAsync(cancellationToken);
        return new PagedList<WriteOffDetails>(await DescribeAsync(rows, cancellationToken), query.Page, query.PageSize, total);
    }

    public async Task<Result<WriteOffDetails>> GetAsync(long id, CancellationToken cancellationToken) =>
        await db.WriteOffs.AsNoTracking().Include(w => w.Parts).SingleOrDefaultAsync(w => w.Id == id, cancellationToken) is { } writeOff
            ? (await DescribeAsync([writeOff], cancellationToken))[0]
            : new DomainError(ErrorCodes.NotFound);

    public async Task<Result<WriteOffDetails>> WriteOffAsync(WriteOffRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AnswerAsync(await idempotency.RunAsync("payments.debt_written_off", key, input, token => WriteOffAsync(input, token), cancellationToken), cancellationToken);
    }

    /// <summary>Takes a write-off back: the tenure owes the debts again, and the reserve gets back what it paid.</summary>
    public async Task<Result<WriteOffDetails>> ReverseAsync(long id, ReverseRecordRequest input, Guid key, CancellationToken cancellationToken) => await AnswerAsync(
        await treasury.ReverseAsync(db.WriteOffs, "payments.write_off_reversed", id, input, key, cancellationToken, after: ReopenDebtsAsync), cancellationToken);

    private async Task<Result<long>> WriteOffAsync(WriteOffRequest input, CancellationToken token)
    {
        await treasury.LockLimitsAsync(token);
        var today = await treasury.TodayAsync(token);
        var errors = new List<DomainError>();
        TreasuryRules.CheckDayAndAmount(input.Date, today, input.Amount, errors);
        var reason = TextRules.RequiredText(input.Reason, JournalEntry.DescriptionMaxLength, "reason", errors);
        var tenure = await db.Tenures.AsNoTracking().SingleOrDefaultAsync(t => t.Id == input.TenureId, token);
        if (tenure is null)
        {
            errors.Add(new DomainError(PeopleErrors.UnknownReference, "tenureId"));
        }

        if (errors.Count > 0)
        {
            return Result.Failure<long>(errors);
        }

        if (!tenure!.HasEndedBy(today))
        {
            return new DomainError(PaymentErrors.TenureNotEnded);
        }

        var open = (await debts.RowsAsync(db.Obligations.Where(o => o.TenureId == tenure.Id).Where(Obligation.HasOpen), token)).Select(r => r.Debt).ToList();
        if (input.For is { Count: > 0 } named)
        {
            var keys = named.Select(d => new DebtKey(d?.ChargeId, d?.OpeningDebtId, d?.MoveId)).ToList();
            errors.AddRange(DebtKey.Check(keys, open));
            if (errors.Count > 0)
            {
                return Result.Failure<long>(errors);
            }

            open = [.. open.Where(d => keys.Contains(d.Key))];
        }

        var made = WriteOff.Of(tenure.Kind, tenure.Id, input.Date, reason, open, Money.FromRials(input.Amount), await treasury.MoneyAtHandAsync(token));
        if (!made.IsSuccess)
        {
            return Result.Failure<long>(made.Errors);
        }

        var (writeOff, draft) = made.Value;
        var taken = writeOff.Parts.Select(p => p.ObligationId).ToHashSet();
        if (await debts.CheckNoClaimAsync(tenure.Id, [.. open.Where(d => taken.Contains(d.Debt.Id)).Select(d => d.Key).Distinct()], token) is { } waiting)
        {
            return waiting;
        }

        db.WriteOffs.Add(writeOff);
        var posted = await treasury.PostAsync(writeOff, draft, null, null, token);
        if (!posted.IsSuccess)
        {
            return Result.Failure<long>(posted.Errors);
        }

        audit.Record("payments.debt_written_off", nameof(WriteOff), writeOff.Id, new
        {
            writeOff.TenureId,
            writeOff.Date,
            Amount = writeOff.Amount.Rials,
            Parts = writeOff.Parts.Select(p => new { p.ObligationId, Amount = p.AmountRials }).ToList(),
            Reason = reason,
            writeOff.JournalEntryId,
        });
        await db.SaveAsync(token);
        return Result.Success(writeOff.Id);
    }

    private async Task<DomainError?> ReopenDebtsAsync(WriteOff record, CancellationToken token)
    {
        var writeOff = await db.WriteOffs.AsNoTracking().Include(w => w.Parts).SingleAsync(w => w.Id == record.Id, token);
        writeOff.ReopenDebts(await db.Obligations.Where(o => db.WriteOffParts.Any(p => p.WriteOffId == record.Id && p.ObligationId == o.Id)).ToListAsync(token));
        return null;
    }

    private async Task<Result<WriteOffDetails>> AnswerAsync(Result<long> saved, CancellationToken cancellationToken) =>
        saved.IsSuccess ? await GetAsync(saved.Value, cancellationToken) : Result.Failure<WriteOffDetails>(saved.Errors);

    private async Task<IReadOnlyList<WriteOffDetails>> DescribeAsync(IReadOnlyList<WriteOff> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(w => w.Id).ToList();
        var taken = await debts.RowsAsync(
            db.Obligations.AsNoTracking().Where(o => db.WriteOffParts.Any(p => ids.Contains(p.WriteOffId) && p.ObligationId == o.Id)), cancellationToken);
        var line = await debts.LinesAsync(taken, cancellationToken);
        var payers = (await debts.PayersAsync(rows.Select(w => w.TenureId), cancellationToken)).ToDictionary(p => p.Reference.TenureId, p => p.Reference);
        var reversals = await treasury.ReversalsAsync(rows.Select(w => w.JournalEntryId), cancellationToken);
        var entryIds = rows.Select(w => w.JournalEntryId!.Value).Concat(reversals.Values.Select(r => r.JournalEntryId)).ToList();
        var entries = await db.JournalEntries.AsNoTracking().Where(e => entryIds.Contains(e.Id))
            .Select(e => new { e.Id, e.Description, e.PostedByUserId })
            .ToDictionaryAsync(e => e.Id, cancellationToken);
        var people = await users.FindManyAsync([.. entries.Values.Select(e => e.PostedByUserId).OfType<long>().Distinct()], cancellationToken);
        return [.. rows.Select(w =>
        {
            var amounts = w.Parts.ToDictionary(p => p.ObligationId, p => p.AmountRials);
            var entry = w.JournalEntryId!.Value;
            var reversal = reversals.GetValueOrDefault(entry);
            return new WriteOffDetails(
                w.Id,
                payers[w.TenureId],
                w.Date,
                w.Amount.Rials,
                [.. taken.Where(d => amounts.ContainsKey(d.Debt.Debt.Id)).Select(d =>
                {
                    var (category, block) = line(d);
                    var debt = d.Debt.Debt;
                    return new PaidLine(d.Reference, (DebtKind)(int)debt.Kind, category, (Contracts.Ledger.FundCode)(int)debt.Fund, block, amounts[debt.Id]);
                })],
                entries[entry].Description,
                entry,
                NameOf(entry),
                reversal,
                reversal is null ? null : NameOf(reversal.JournalEntryId));
        })];

        string? NameOf(long entry) => entries[entry].PostedByUserId is { } user ? people.GetValueOrDefault(user)?.DisplayName : null;
    }
}
