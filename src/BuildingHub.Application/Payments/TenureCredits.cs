using BuildingHub.Application.Access;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Files;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using MoneyAccountKind = BuildingHub.Domain.Treasury.MoneyAccountKind;

namespace BuildingHub.Application.Payments;

/// <summary>
/// What is done with the credit of tenures (R-0011 FR-3 to FR-5): it pays their open debts, is paid back, or moves to another
/// tenure of the same people, and each of these is taken back by a reversing entry. All of it runs under the building's lock,
/// so credit is never used twice, nor taken back below what was used of it.
/// </summary>
public sealed class TenureCredits(
    IAppDb db, TenureDebts debts, TreasuryPosting treasury, StoredFiles files, Idempotency idempotency, AuditLog audit, IUserAccounts users)
{
    /// <summary>What using credit would pay now: of every tenure that has both credit and open debts, or of one tenure, then
    /// also only <paramref name="amount"/> of it.</summary>
    public async Task<Result<IReadOnlyList<UsableCredit>>> UsableAsync(long? tenureId, long? amount, CancellationToken cancellationToken)
    {
        var errors = new List<DomainError>();
        if (amount is { } rials)
        {
            TreasuryRules.CheckAmount(rials, "amount", errors);
            if (tenureId is null)
            {
                errors.Add(new DomainError(PeopleErrors.Required, "tenureId"));
            }
        }

        if (errors.Count > 0)
        {
            return Result.Failure<IReadOnlyList<UsableCredit>>(errors);
        }

        var planned = await PlanAsync(tenureId, amount, tracked: false, cancellationToken);
        return Result.Success<IReadOnlyList<UsableCredit>>([.. planned.Select(p =>
        {
            var paid = p.Application.Parts.ToLookup(a => a.ObligationId, a => a.AmountRials);
            return new UsableCredit(
                p.Payer,
                p.Credit.Rials,
                p.Application.Amount.Rials,
                p.Debts.Sum(d => d.Debt.Debt.Open.Rials),
                [.. p.Debts.Where(d => paid.Contains(d.Debt.Debt.Id)).GroupBy(d => d.Reference).Select(g => new PaidDebt(g.Key, g.Sum(d => paid[d.Debt.Debt.Id].Sum())))]);
        })]);
    }

    /// <summary>The tenures the credit of a tenure can be transferred to, by apartment.</summary>
    public async Task<Result<IReadOnlyList<PayerBalance>>> TransferTargetsAsync(long tenureId, CancellationToken cancellationToken)
    {
        if (await FindTenureAsync(tenureId, cancellationToken) is not { } from)
        {
            return new DomainError(ErrorCodes.NotFound);
        }

        var people = from.PeopleIds();
        var others = await db.Tenures.AsNoTracking().Include(t => t.CoOwners)
            .Where(t => t.Id != tenureId && (t.CoOwners.Any(c => people.Contains(c.PartyId)) || (t.ContactPartyId != null && people.Contains(t.ContactPartyId.Value))))
            .ToListAsync(cancellationToken);
        var accounts = await debts.AccountsAsync([.. others.Where(from.HasSamePeople).Select(t => t.Id)], cancellationToken);
        return Result.Success<IReadOnlyList<PayerBalance>>([.. accounts.Select(a => a.Balance)]);
    }

    /// <summary>How the credit of a tenure came about and where it went.</summary>
    public async Task<Result<CreditHistory>> HistoryAsync(long tenureId, CancellationToken cancellationToken)
    {
        if ((await debts.PayersAsync([tenureId], cancellationToken)).SingleOrDefault() is not { } payer)
        {
            return new DomainError(ErrorCodes.NotFound);
        }

        var payments = await db.Payments.AsNoTracking().Where(p => p.TenureId == tenureId && p.CreditRials > 0).ToListAsync(cancellationToken);
        var applications = await db.CreditApplications.AsNoTracking().Include(a => a.Parts).Where(a => a.TenureId == tenureId).ToListAsync(cancellationToken);
        var refunds = await db.Refunds.AsNoTracking().Where(r => r.TenureId == tenureId).ToListAsync(cancellationToken);
        var transfers = await db.CreditTransfers.AsNoTracking().Where(t => t.FromTenureId == tenureId || t.ToTenureId == tenureId).ToListAsync(cancellationToken);
        var opening = await db.OpeningBalances.AsNoTracking().Where(o => o.ConfirmedAt != null)
            .SelectMany(o => o.Figures).Where(f => f.Kind == OpeningFigureKind.Credit && f.TenureId == tenureId)
            .SumAsync(f => f.AmountRials, cancellationToken);
        var startDay = (await db.Buildings.AsNoTracking().SingleAsync(cancellationToken)).GoLiveDate;

        var settled = await SettledAsync(applications, cancellationToken);
        var others = await PayersAsync(transfers.Select(t => Other(t)), cancellationToken);
        var entryIds = payments.Select(p => p.JournalEntryId).Concat(applications.Select(a => a.JournalEntryId))
            .Concat(refunds.Select(r => r.JournalEntryId)).Concat(transfers.Select(t => t.JournalEntryId)).OfType<long>().ToList();
        var dates = await db.JournalEntries.AsNoTracking().Where(e => entryIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.EntryDate, cancellationToken);
        var reversals = await treasury.ReversalsAsync(entryIds.Select(id => (long?)id), cancellationToken);

        var changes = new List<CreditChange>();
        if (opening > 0)
        {
            changes.Add(new CreditChange(CreditChangeKind.Opening, null, startDay, opening, 0, null, [], null, null, null, false));
        }

        changes.AddRange(payments.Select(p => Change(CreditChangeKind.Payment, p, p.CreditRials) with { PaymentAmount = p.AmountRials }));
        changes.AddRange(applications.Select(a => Change(CreditChangeKind.Application, a, -a.Amount.Rials) with
        {
            For = [.. settled.Where(d => a.Parts.Any(p => p.ObligationId == d.Debt.Debt.Id)).Select(d => d.Reference).Distinct()],
        }));
        changes.AddRange(refunds.Select(r => Change(CreditChangeKind.Refund, r, -r.AmountRials) with { PaidFrom = (Contracts.Treasury.MoneyAccountKind)(int)r.PaidFrom }));
        changes.AddRange(transfers.Select(t => (t.FromTenureId == tenureId
            ? Change(CreditChangeKind.TransferOut, t, -t.AmountRials)
            : Change(CreditChangeKind.TransferIn, t, t.AmountRials)) with
        { Other = others[Other(t)] }));

        var balance = 0L;
        var ordered = new List<CreditChange>();
        foreach (var change in changes.OrderBy(c => c.Date).ThenBy(c => c.JournalEntryId ?? 0))
        {
            balance += change.IsReversed ? 0 : change.Amount;
            ordered.Add(change with { Balance = balance });
        }

        ordered.Reverse();
        return new CreditHistory(payer.Reference, balance, ordered);

        long Other(CreditTransfer transfer) => transfer.FromTenureId == tenureId ? transfer.ToTenureId : transfer.FromTenureId;

        CreditChange Change(CreditChangeKind kind, ITreasuryRecord record, long amount)
        {
            var entry = record.JournalEntryId!.Value;
            return new CreditChange(kind, record.Id, dates[entry], amount, 0, null, [], null, null, entry, reversals.ContainsKey(entry));
        }
    }

    public async Task<Result<CreditUse>> GetAsync(CreditUseKind kind, long id, CancellationToken cancellationToken)
    {
        var found = kind switch
        {
            CreditUseKind.Application => await DescribeAsync(await db.CreditApplications.AsNoTracking().Include(a => a.Parts).Where(a => a.Id == id).ToListAsync(cancellationToken), cancellationToken),
            CreditUseKind.Refund => await DescribeAsync(await db.Refunds.AsNoTracking().Where(r => r.Id == id).ToListAsync(cancellationToken), cancellationToken),
            _ => await DescribeAsync(await db.CreditTransfers.AsNoTracking().Where(t => t.Id == id).ToListAsync(cancellationToken), cancellationToken),
        };
        return found.Count == 0 ? new DomainError(ErrorCodes.NotFound) : found[0];
    }

    /// <summary>Uses credit of one tenure for its open debts (FR-3).</summary>
    public async Task<Result<CreditUse>> ApplyAsync(ApplyCreditRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AnswerAsync(CreditUseKind.Application, await idempotency.RunAsync("payments.credit_applied", key, input, ApplyAsync, cancellationToken), cancellationToken);

        async Task<Result<long>> ApplyAsync(CancellationToken token)
        {
            var errors = new List<DomainError>();
            if (input.Amount is { } rials)
            {
                TreasuryRules.CheckAmount(rials, "amount", errors);
            }

            if (!await db.Tenures.AnyAsync(t => t.Id == input.TenureId, token))
            {
                errors.Add(new DomainError(PeopleErrors.UnknownReference, "tenureId"));
            }

            if (errors.Count > 0)
            {
                return Result.Failure<long>(errors);
            }

            await treasury.LockLimitsAsync(token);
            var planned = (await PlanAsync(input.TenureId, input.Amount, tracked: true, token)).SingleOrDefault();
            if (input.Amount is { } wanted && (planned?.Application.Amount.Rials ?? 0) < wanted)
            {
                return new DomainError(await WhyLessAsync(input.TenureId, wanted, token), "amount");
            }

            return planned is null ? new DomainError(PaymentErrors.NoUsableCredit) : await PostAsync(planned, token);
        }
    }

    /// <summary>Uses the credit of every tenure that has both credit and open debts, with an entry for each (FR-3). Nothing to
    /// use is no error.</summary>
    public async Task<Result<IReadOnlyList<CreditUse>>> ApplyAllAsync(Guid key, CancellationToken cancellationToken)
    {
        var applied = await idempotency.RunAsync<List<long>>(
            "payments.credit_applied_to_all",
            key,
            new { },
            async token =>
            {
                await treasury.LockLimitsAsync(token);
                var ids = new List<long>();
                foreach (var planned in await PlanAsync(null, null, tracked: true, token))
                {
                    var posted = await PostAsync(planned, token);
                    if (!posted.IsSuccess)
                    {
                        return Result.Failure<List<long>>(posted.Errors);
                    }

                    ids.Add(posted.Value);
                }

                return ids;
            },
            cancellationToken);
        if (!applied.IsSuccess)
        {
            return Result.Failure<IReadOnlyList<CreditUse>>(applied.Errors);
        }

        var uses = await db.CreditApplications.AsNoTracking().Include(a => a.Parts).Where(a => applied.Value.Contains(a.Id)).OrderBy(a => a.Id).ToListAsync(cancellationToken);
        return Result.Success(await DescribeAsync(uses, cancellationToken));
    }

    /// <summary>Records that credit was paid back from the bank or the cash box (FR-4).</summary>
    public async Task<Result<CreditUse>> RefundAsync(RefundCreditRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AnswerAsync(CreditUseKind.Refund, await idempotency.RunAsync("payments.credit_refunded", key, input, RefundAsync, cancellationToken), cancellationToken);

        async Task<Result<long>> RefundAsync(CancellationToken token)
        {
            await treasury.LockLimitsAsync(token);
            var errors = new List<DomainError>();
            var (tenure, fund) = await HolderAsync(input.TenureId, "tenureId", input.Fund, input.Amount, PaymentErrors.RefundExceedsCredit, errors, token);
            var created = Refund.Create(input.TenureId, input.Date, await treasury.TodayAsync(token), input.Amount, fund, (MoneyAccountKind)(int)input.PaidFrom);
            errors.AddRange(created.Errors);
            var note = TextRules.OptionalText(input.Note, JournalEntry.DescriptionMaxLength, "note", errors);
            if (errors.Count > 0)
            {
                return Result.Failure<long>(errors);
            }

            var refund = created.Value;
            if (input.FileId is { } file)
            {
                var linked = await files.LinkAsync([file], "fileId", 1, imagesOnly: false, token);
                if (!linked.IsSuccess)
                {
                    return Result.Failure<long>(linked.Errors);
                }

                refund.Attach(file);
            }

            db.Refunds.Add(refund);
            var posted = await treasury.PostAsync(refund, refund.Draft(tenure!.Kind, note), "paidFrom", null, token);
            if (!posted.IsSuccess)
            {
                return Result.Failure<long>(posted.Errors);
            }

            if ((await treasury.BalancesAsync(refund.PaidFrom.LedgerAccount(), null, token)).GetValueOrDefault(fund) < 0)
            {
                return new DomainError(TreasuryErrors.BalanceTooLow, "amount");
            }

            audit.Record("payments.credit_refunded", nameof(Refund), refund.Id, new
            {
                refund.TenureId,
                refund.Date,
                Amount = refund.AmountRials,
                Fund = refund.Fund.ToString(),
                PaidFrom = refund.PaidFrom.ToString(),
                refund.FileId,
                refund.JournalEntryId,
            });
            await db.SaveAsync(token);
            return Result.Success(refund.Id);
        }
    }

    /// <summary>Moves credit to another tenure of the same people (FR-5).</summary>
    public async Task<Result<CreditUse>> TransferAsync(TransferCreditRequest input, Guid key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return await AnswerAsync(CreditUseKind.Transfer, await idempotency.RunAsync("payments.credit_transferred", key, input, TransferAsync, cancellationToken), cancellationToken);

        async Task<Result<long>> TransferAsync(CancellationToken token)
        {
            await treasury.LockLimitsAsync(token);
            var errors = new List<DomainError>();
            var (from, fund) = await HolderAsync(input.FromTenureId, "fromTenureId", input.Fund, input.Amount, PaymentErrors.MoreThanCredit, errors, token);
            var to = await FindTenureAsync(input.ToTenureId, token);
            TreasuryRules.CheckAmount(input.Amount, "amount", errors);
            var reason = TextRules.RequiredText(input.Reason, JournalEntry.DescriptionMaxLength, "reason", errors);
            if (to is null)
            {
                errors.Add(new DomainError(PeopleErrors.UnknownReference, "toTenureId"));
            }
            else if (from is not null && from.Id == to.Id)
            {
                errors.Add(new DomainError(PeopleErrors.Duplicate, "toTenureId"));
            }
            else if (from is not null && !from.HasSamePeople(to))
            {
                errors.Add(new DomainError(PaymentErrors.OtherPeople, "toTenureId"));
            }

            if (errors.Count > 0)
            {
                return Result.Failure<long>(errors);
            }

            var moved = CreditTransfer.Move(from!, to!, fund, Money.FromRials(input.Amount), await MoneyAsync(token), await treasury.TodayAsync(token), reason);
            if (!moved.IsSuccess)
            {
                return Result.Failure<long>(moved.Errors);
            }

            var (transfer, draft) = moved.Value;
            db.CreditTransfers.Add(transfer);
            var posted = await treasury.PostAsync(transfer, draft, null, null, token);
            if (!posted.IsSuccess)
            {
                return Result.Failure<long>(posted.Errors);
            }

            audit.Record("payments.credit_transferred", nameof(CreditTransfer), transfer.Id, new
            {
                transfer.FromTenureId,
                transfer.ToTenureId,
                transfer.Date,
                Amount = transfer.AmountRials,
                FromFund = transfer.FromFund.ToString(),
                ToFund = transfer.ToFund.ToString(),
                Reason = reason,
                transfer.JournalEntryId,
            });
            await db.SaveAsync(token);
            return Result.Success(transfer.Id);
        }
    }

    /// <summary>Takes a use of credit back: an application opens its debts again, a refund that was not made is credit again,
    /// and a transfer goes back unless the credit was used where it went.</summary>
    public async Task<Result<CreditUse>> ReverseAsync(CreditUseKind kind, long id, ReverseRecordRequest input, Guid key, CancellationToken cancellationToken)
    {
        var reversed = kind switch
        {
            CreditUseKind.Application => await treasury.ReverseAsync(
                db.CreditApplications, "payments.credit_application_reversed", id, input, key, cancellationToken, after: ReopenDebtsAsync),
            CreditUseKind.Refund => await treasury.ReverseAsync(db.Refunds, "payments.credit_refund_reversed", id, input, key, cancellationToken),
            _ => await treasury.ReverseAsync(
                db.CreditTransfers,
                "payments.credit_transfer_reversed",
                id,
                input,
                key,
                cancellationToken,
                after: (transfer, token) => debts.CheckCreditLeftAsync(transfer.ToTenureId, transfer.ToFund, token)),
        };
        return await AnswerAsync(kind, reversed, cancellationToken);
    }

    /// <summary>Works out what credit pays, tenure by tenure in the order of their apartments. The debts are paid in memory;
    /// they are saved only when they are tracked.</summary>
    private async Task<IReadOnlyList<PlannedUse>> PlanAsync(long? tenureId, long? most, bool tracked, CancellationToken token)
    {
        var credits = await debts.CreditsAsync(tenureId is { } id ? [id] : null, token);
        var ids = credits.Keys.ToList();
        var open = db.Obligations.Where(o => ids.Contains(o.TenureId) && !o.IsCancelled && o.PaidRials < o.AmountRials);
        var rows = (await debts.RowsAsync(tracked ? open : open.AsNoTracking(), token)).ToLookup(r => r.Debt.Debt.TenureId);
        var payers = await debts.PayersAsync(ids.Where(rows.Contains), token);
        var money = await MoneyAsync(token);
        var today = await treasury.TodayAsync(token);
        var planned = new List<PlannedUse>();
        foreach (var payer in payers.Select(p => p.Reference))
        {
            var (credit, owed) = (credits[payer.TenureId], rows[payer.TenureId].ToList());
            if (CreditApplication.Use(
                    (TenureKind)(int)payer.TenureKind,
                    payer.TenureId,
                    today,
                    owed.Select(r => r.Debt),
                    credit,
                    money,
                    most is { } rials ? Money.FromRials(rials) : null) is var (application, draft))
            {
                planned.Add(new PlannedUse(payer, Money.Sum(credit.Values), owed, application, draft));
            }
        }

        return planned;
    }

    private async Task<Result<long>> PostAsync(PlannedUse planned, CancellationToken token)
    {
        var application = planned.Application;
        db.CreditApplications.Add(application);
        var posted = await treasury.PostAsync(application, planned.Draft, null, null, token);
        if (!posted.IsSuccess)
        {
            return Result.Failure<long>(posted.Errors);
        }

        audit.Record("payments.credit_applied", nameof(CreditApplication), application.Id, new
        {
            application.TenureId,
            application.Date,
            Amount = application.Amount.Rials,
            Parts = application.Parts.Select(p => new { p.ObligationId, CreditFund = p.CreditFund.ToString(), Amount = p.AmountRials }).ToList(),
            application.JournalEntryId,
        });
        await db.SaveAsync(token);
        return Result.Success(application.Id);
    }

    /// <summary>Why less than <paramref name="wanted"/> could be used.</summary>
    private async Task<string> WhyLessAsync(long tenureId, long wanted, CancellationToken token)
    {
        var balance = (await debts.AccountsAsync([tenureId], token)).Single().Balance;
        return balance.Credit < wanted ? PaymentErrors.MoreThanCredit
            : balance.Owed < wanted ? PaymentErrors.MoreThanOpen
            : TreasuryErrors.BalanceTooLow;
    }

    /// <summary>The tenure whose credit is meant and the fund it is taken from: the only one with credit unless one is named.
    /// More than there is of it is refused with <paramref name="tooMuch"/>.</summary>
    private async Task<(Tenure? Tenure, FundCode Fund)> HolderAsync(
        long tenureId, string field, Contracts.Ledger.FundCode? wanted, long rials, string tooMuch, List<DomainError> errors, CancellationToken token)
    {
        if (await FindTenureAsync(tenureId, token) is not { } tenure)
        {
            errors.Add(new DomainError(PeopleErrors.UnknownReference, field));
            return (null, default);
        }

        var credit = (await debts.CreditsAsync([tenureId], token)).GetValueOrDefault(tenureId);
        var fund = (FundCode?)(int?)wanted;
        if (fund is { } named && !Enum.IsDefined(named))
        {
            errors.Add(new DomainError(TextRules.InvalidFormat, "fund"));
            return (tenure, default);
        }

        if (fund is null && credit is { Count: > 1 })
        {
            errors.Add(new DomainError(PeopleErrors.Required, "fund"));
            return (tenure, default);
        }

        var from = fund ?? credit?.Keys.Single() ?? ChartOfAccounts.FundOf(tenure.Kind);
        if (rials > (credit?.GetValueOrDefault(from).Rials ?? 0))
        {
            errors.Add(new DomainError(tooMuch, "amount"));
        }

        return (tenure, from);
    }

    private Task<Tenure?> FindTenureAsync(long id, CancellationToken token) =>
        db.Tenures.AsNoTracking().Include(t => t.CoOwners).SingleOrDefaultAsync(t => t.Id == id, token);

    private async Task<MoneyAtHand> MoneyAsync(CancellationToken token) =>
        new(await treasury.BalancesAsync(ChartOfAccounts.Bank, null, token), await treasury.BalancesAsync(ChartOfAccounts.CashBox, null, token));

    private async Task<DomainError?> ReopenDebtsAsync(CreditApplication record, CancellationToken token)
    {
        var application = await db.CreditApplications.AsNoTracking().Include(a => a.Parts).SingleAsync(a => a.Id == record.Id, token);
        application.ReopenDebts(await db.Obligations.Where(o => db.CreditApplicationParts.Any(p => p.ApplicationId == record.Id && p.ObligationId == o.Id)).ToListAsync(token));
        return null;
    }

    private async Task<Result<CreditUse>> AnswerAsync(CreditUseKind kind, Result<long> saved, CancellationToken cancellationToken) =>
        saved.IsSuccess ? await GetAsync(kind, saved.Value, cancellationToken) : Result.Failure<CreditUse>(saved.Errors);

    /// <summary>The debts the applications paid, in the order debts are paid.</summary>
    private Task<IReadOnlyList<DebtRow>> SettledAsync(IReadOnlyList<CreditApplication> applications, CancellationToken cancellationToken)
    {
        var ids = applications.Select(a => a.Id).ToList();
        return debts.RowsAsync(
            db.Obligations.AsNoTracking().Where(o => db.CreditApplicationParts.Any(p => ids.Contains(p.ApplicationId) && p.ObligationId == o.Id)), cancellationToken);
    }

    private async Task<Dictionary<long, PayerReference>> PayersAsync(IEnumerable<long> tenureIds, CancellationToken cancellationToken) =>
        (await debts.PayersAsync(tenureIds, cancellationToken)).ToDictionary(p => p.Reference.TenureId, p => p.Reference);

    private async Task<IReadOnlyList<CreditUse>> DescribeAsync(IReadOnlyList<CreditApplication> applications, CancellationToken cancellationToken)
    {
        var settled = await SettledAsync(applications, cancellationToken);
        var line = await debts.LinesAsync(settled, cancellationToken);
        return await DescribeAsync(
            CreditUseKind.Application,
            applications,
            a => a.TenureId,
            (a, use) =>
            {
                var paid = a.Parts.ToLookup(p => p.ObligationId, p => p.AmountRials);
                return use with
                {
                    Date = a.Date,
                    Amount = a.Amount.Rials,
                    From = [.. a.Parts.GroupBy(p => p.CreditFund).OrderBy(g => g.Key).Select(g => new FundAmount((Contracts.Ledger.FundCode)(int)g.Key, g.Sum(p => p.AmountRials)))],
                    Paid = [.. settled.Where(d => paid.Contains(d.Debt.Debt.Id)).Select(d =>
                    {
                        var (category, block) = line(d);
                        var debt = d.Debt.Debt;
                        return new PaidLine(d.Reference, (DebtKind)(int)debt.Kind, category, (Contracts.Ledger.FundCode)(int)debt.Fund, block, paid[debt.Id].Sum());
                    })],
                };
            },
            cancellationToken);
    }

    private async Task<IReadOnlyList<CreditUse>> DescribeAsync(IReadOnlyList<Refund> refunds, CancellationToken cancellationToken)
    {
        var items = await files.ItemsAsync(refunds.Select(r => r.FileId), cancellationToken);
        return await DescribeAsync(
            CreditUseKind.Refund,
            refunds,
            r => r.TenureId,
            (r, use) => use with
            {
                Date = r.Date,
                Amount = r.AmountRials,
                From = [new FundAmount((Contracts.Ledger.FundCode)(int)r.Fund, r.AmountRials)],
                PaidFrom = (Contracts.Treasury.MoneyAccountKind)(int)r.PaidFrom,
                File = r.FileId is { } file ? items[file] : null,
            },
            cancellationToken);
    }

    private async Task<IReadOnlyList<CreditUse>> DescribeAsync(IReadOnlyList<CreditTransfer> transfers, CancellationToken cancellationToken)
    {
        var receivers = await PayersAsync(transfers.Select(t => t.ToTenureId), cancellationToken);
        return await DescribeAsync(
            CreditUseKind.Transfer,
            transfers,
            t => t.FromTenureId,
            (t, use) => use with
            {
                Date = t.Date,
                Amount = t.AmountRials,
                From = [new FundAmount((Contracts.Ledger.FundCode)(int)t.FromFund, t.AmountRials)],
                To = receivers[t.ToTenureId],
                ToFund = (Contracts.Ledger.FundCode)(int)t.ToFund,
            },
            cancellationToken);
    }

    /// <summary>What the three kinds have in common; <paramref name="complete"/> adds the rest.</summary>
    private async Task<IReadOnlyList<CreditUse>> DescribeAsync<T>(
        CreditUseKind kind, IReadOnlyList<T> records, Func<T, long> tenureOf, Func<T, CreditUse, CreditUse> complete, CancellationToken cancellationToken)
        where T : ITreasuryRecord
    {
        var payers = await PayersAsync(records.Select(tenureOf), cancellationToken);
        var ids = records.Select(r => r.JournalEntryId!.Value).ToList();
        var reversals = await treasury.ReversalsAsync(records.Select(r => r.JournalEntryId), cancellationToken);
        var entries = await db.JournalEntries.AsNoTracking()
            .Where(e => ids.Contains(e.Id) || (e.ReversesEntryId != null && ids.Contains(e.ReversesEntryId.Value)))
            .Select(e => new { e.Id, e.Description, e.PostedByUserId })
            .ToDictionaryAsync(e => e.Id, cancellationToken);
        var people = await users.FindManyAsync([.. entries.Values.Select(e => e.PostedByUserId).OfType<long>().Distinct()], cancellationToken);
        return [.. records.Select(r =>
        {
            var entry = r.JournalEntryId!.Value;
            var reversal = reversals.GetValueOrDefault(entry);
            return complete(r, new CreditUse(
                kind, r.Id, payers[tenureOf(r)], default, 0, [], [], null, null, null, null, entries[entry].Description, entry, NameOf(entry), reversal, reversal is null ? null : NameOf(reversal.JournalEntryId)));
        })];

        string? NameOf(long entry) => entries[entry].PostedByUserId is { } user ? people.GetValueOrDefault(user)?.DisplayName : null;
    }

    /// <summary>What credit pays of a tenure's open debts, with its entry.</summary>
    private sealed record PlannedUse(PayerReference Payer, Money Credit, IReadOnlyList<DebtRow> Debts, CreditApplication Application, JournalEntryDraft Draft);
}
