using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.BankImport;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Errors;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.BankImport;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;
using BankDirection = BuildingHub.Domain.BankImport.BankDirection;
using BankTransactionSource = BuildingHub.Domain.BankImport.BankTransactionSource;

namespace BuildingHub.Application.BankImport;

/// <summary>
/// The deposits and withdrawals of the bank account (R-0013). Nothing here is posted (FR-6). The endpoints let the active
/// manager see and change them; the auditor sees the overview only, because a transaction that is not reviewed may be the
/// holder's own (R-0029 FR-9). The audit trail, which keeps everything, therefore never gets their texts.
/// </summary>
public sealed class BankTransactions(IAppDb db, AuditLog audit, BankImportAccounts accounts, TreasuryPosting treasury, IRequestContext request)
{
    /// <summary>What there is, up to when, and what is missing (R-0029 FR-12).</summary>
    public async Task<BankImportOverview> GetOverviewAsync(CancellationToken cancellationToken)
    {
        var account = await accounts.FindAsync(cancellationToken);
        var sums = await db.BankTransactions.AsNoTracking()
            .GroupBy(t => t.Direction)
            .Select(g => new { g.Key, Count = g.Count(), Rials = g.Sum(t => t.AmountRials) })
            .ToListAsync(cancellationToken);
        IReadOnlyList<BankGapItem> gaps = [];
        DateOnly? statementsTo = null, messagesTo = null;
        BankStatementImportItem? last = null;
        if (account is not null)
        {
            var id = account.Account.Id;
            var known = await accounts.KnownAsync(id, cancellationToken);
            gaps = [.. BankImportAccounts.Chain(account, known.Values, []).Gaps.Select(g => BankImportAccounts.Item(g))];
            messagesTo = known.Values.Where(k => k.Source == BankTransactionSource.Message).Select(k => (DateOnly?)k.Movement.Date).Max();
            statementsTo = await db.BankStatementImports.AsNoTracking().Where(i => i.MoneyAccountId == id).MaxAsync(i => (DateOnly?)i.LastDate, cancellationToken);
            if (request.Roles.Contains(Role.Manager))
            {
                last = await db.BankStatementImports.AsNoTracking()
                    .Where(i => i.MoneyAccountId == id)
                    .OrderByDescending(i => i.Id)
                    .Select(i => new BankStatementImportItem(i.Id, i.CreatedAt, i.FirstDate, i.LastDate, i.Added, i.Completed))
                    .FirstOrDefaultAsync(cancellationToken);
            }
        }

        return new BankImportOverview(account?.Item, statementsTo, messagesTo, sums.Sum(s => s.Count), Rials(BankDirection.Deposit), Rials(BankDirection.Withdrawal), gaps, last);

        long Rials(BankDirection direction) => sums.Where(s => s.Key == direction).Sum(s => s.Rials);
    }

    /// <summary>The transactions of all accounts the building had, the latest first.</summary>
    public async Task<Result<PagedList<BankTransactionItem>>> ListAsync(int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var parsed = ListQuery.Parse(null, null, page, pageSize);
        if (!parsed.IsSuccess)
        {
            return Result.Failure<PagedList<BankTransactionItem>>(parsed.Errors);
        }

        var query = parsed.Value;
        var total = await db.BankTransactions.CountAsync(cancellationToken);
        var rows = await db.BankTransactions.AsNoTracking()
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.Time).ThenByDescending(t => t.Id)
            .Skip(query.Skip).Take(query.PageSize)
            .ToListAsync(cancellationToken);
        return new PagedList<BankTransactionItem>(rows.ConvertAll(Item), query.Page, query.PageSize, total);
    }

    /// <summary>Adds what the manager typed (FR-7), also for banks without a template. When the balance does not fit the
    /// transactions beside it, nothing is added until the manager accepts that.</summary>
    public async Task<Result<AddBankTransactionResponse>> AddAsync(AddBankTransactionRequest input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        try
        {
            return await db.InTransactionAsync<AddBankTransactionResponse>(
                async token =>
                {
                    await treasury.LockLimitsAsync(token);
                    var account = await accounts.RequireAsync(readable: false, token);
                    if (!account.IsSuccess)
                    {
                        return Result.Failure<AddBankTransactionResponse>(account.Errors);
                    }

                    var (id, from) = (account.Value.Account.Id, account.Value.Account.ActiveFrom);
                    var movement = new BankMovement(input.Date, input.Time, (BankDirection)input.Direction, Money.FromRials(input.Amount), Money.FromRials(input.Balance));
                    var typed = BankTransaction.Typed(id, movement, input.Counterparty, input.Description);
                    if (input.Date < from || input.Date > await treasury.TodayAsync(token))
                    {
                        return Result.Failure<AddBankTransactionResponse>([new DomainError(PeopleErrors.OutOfRange, "date"), .. typed.Errors]);
                    }

                    if (!typed.IsSuccess)
                    {
                        return Result.Failure<AddBankTransactionResponse>(typed.Errors);
                    }

                    var known = await accounts.KnownAsync(id, token);
                    if (known.ContainsKey(movement))
                    {
                        return new DomainError(BankImportErrors.AlreadyThere);
                    }

                    var gaps = BankImportAccounts.GapsBeside(BankImportAccounts.Chain(account.Value, known.Values, [(movement, null)]), new HashSet<BankMovement> { movement });
                    if (gaps.Count > 0 && !input.AcceptGaps)
                    {
                        return new AddBankTransactionResponse(null, gaps);
                    }

                    db.BankTransactions.Add(typed.Value);
                    await db.SaveAsync(token);
                    Record("transaction_added", typed.Value);
                    await db.SaveAsync(token);
                    return new AddBankTransactionResponse(Item(typed.Value), gaps);
                },
                cancellationToken);
        }
        catch (DbUpdateException e) when (db.IsUniqueViolation(e, BankImportAccounts.SameTransactionIndex))
        {
            return new DomainError(BankImportErrors.AlreadyThere);
        }
    }

    /// <summary>Deletes what the manager typed. What the bank told stays.</summary>
    public async Task<Result<long>> DeleteAsync(long id, CancellationToken cancellationToken)
    {
        try
        {
            return await db.InTransactionAsync(
                async token =>
                {
                    if (await db.BankTransactions.SingleOrDefaultAsync(t => t.Id == id, token) is not { } transaction)
                    {
                        return new DomainError(ErrorCodes.NotFound);
                    }

                    // One that a statement completed is the bank's now.
                    if (transaction.Source != BankTransactionSource.Manual || transaction.StatementImportId is not null)
                    {
                        return new DomainError(BankImportErrors.NotManual);
                    }

                    db.BankTransactions.Remove(transaction);
                    Record("transaction_deleted", transaction);
                    await db.SaveAsync(token);
                    return Result.Success(id);
                },
                cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new DomainError(ErrorCodes.Conflict);
        }
    }

    private void Record(string action, BankTransaction transaction) => audit.Record("bank_import." + action, nameof(BankTransaction), transaction.Id, new
    {
        transaction.MoneyAccountId,
        transaction.Date,
        transaction.Time,
        Direction = transaction.Direction.ToString(),
        Amount = transaction.AmountRials,
        Balance = transaction.Balance.Rials,
    });

    private static BankTransactionItem Item(BankTransaction t) => new(
        t.Id,
        t.MoneyAccountId,
        t.Date,
        t.Time,
        (Contracts.BankImport.BankDirection)t.Direction,
        t.AmountRials,
        t.Balance.Rials,
        (Contracts.BankImport.BankTransactionSource)t.Source,
        t.Description,
        t.Counterparty,
        t.SerialNumber,
        t.DepositId);
}
