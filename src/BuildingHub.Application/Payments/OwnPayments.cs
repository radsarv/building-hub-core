using BuildingHub.Application.Access;
using BuildingHub.Application.Common;
using BuildingHub.Application.Files;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Payments;

/// <summary>
/// What owners and residents see and send of their own tenures, ended ones included, whatever other roles they have (R-0004
/// FR-5, R-0010 FR-1, FR-7): debts, credit, payments and claims, and the account to pay into (R-0029 FR-20). Everyone who
/// pays for a tenure sees the same. Notes, receipts and names on payments the manager recorded are not given, because they
/// are the manager's own records.
/// </summary>
public sealed class OwnPayments(IAppDb db, DataScopes scopes, TenureDebts debts, PaymentClaims claims, DebtMoves moves, OtherSides sides, TreasuryPosting treasury, StoredFiles files)
{
    /// <summary>The debts and the credit of each tenure, also when it has none.</summary>
    public async Task<IReadOnlyList<PayerAccount>> AccountsAsync(CancellationToken cancellationToken) =>
        await debts.AccountsAsync(await TenuresAsync(cancellationToken), cancellationToken, forPayers: true);

    /// <summary>Payments, the latest recorded first.</summary>
    public async Task<Result<PagedList<OwnPayment>>> ListPaymentsAsync(long? tenureId, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var parsed = ListQuery.Parse(null, null, page, pageSize);
        if (!parsed.IsSuccess)
        {
            return Result.Failure<PagedList<OwnPayment>>(parsed.Errors);
        }

        var (query, own) = (parsed.Value, await TenuresAsync(cancellationToken));
        var payments = db.Payments.AsNoTracking().Where(p => own.Contains(p.TenureId) && (tenureId == null || p.TenureId == tenureId));
        var total = await payments.CountAsync(cancellationToken);
        var rows = await payments.OrderByDescending(p => p.Id).Skip(query.Skip).Take(query.PageSize).Include(p => p.Allocations).ToListAsync(cancellationToken);
        return new PagedList<OwnPayment>(await DescribeAsync(rows, cancellationToken), query.Page, query.PageSize, total);
    }

    /// <summary>Claims, the latest first.</summary>
    public async Task<Result<PagedList<OwnClaim>>> ListClaimsAsync(long? tenureId, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var parsed = ListQuery.Parse(null, null, page, pageSize);
        if (!parsed.IsSuccess)
        {
            return Result.Failure<PagedList<OwnClaim>>(parsed.Errors);
        }

        var (query, own) = (parsed.Value, await TenuresAsync(cancellationToken));
        var found = db.PaymentClaims.AsNoTracking().Where(c => own.Contains(c.TenureId) && (tenureId == null || c.TenureId == tenureId));
        var total = await found.CountAsync(cancellationToken);
        var rows = await found.OrderByDescending(c => c.Id).Skip(query.Skip).Take(query.PageSize).Include(c => c.Debts).ToListAsync(cancellationToken);
        return new PagedList<OwnClaim>(await DescribeAsync(rows, cancellationToken), query.Page, query.PageSize, total);
    }

    public async Task<Result<OwnClaim>> GetClaimAsync(long id, CancellationToken cancellationToken)
    {
        var own = await TenuresAsync(cancellationToken);
        return await db.PaymentClaims.AsNoTracking().Include(c => c.Debts).SingleOrDefaultAsync(c => c.Id == id && own.Contains(c.TenureId), cancellationToken) is { } claim
            ? (await DescribeAsync([claim], cancellationToken))[0]
            : new DomainError(ErrorCodes.NotFound);
    }

    /// <summary>What the form of a claim shows before anything is sent.</summary>
    public async Task<ClaimForm> FormAsync(CancellationToken cancellationToken)
    {
        var warn = (await db.Buildings.AsNoTracking().SingleAsync(cancellationToken)).WarnMissingAttachments;
        if (await db.MoneyAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.Kind == MoneyAccountKind.Bank && a.ActiveTo == null, cancellationToken) is not { } account)
        {
            return new ClaimForm(null, warn);
        }

        var bank = await db.Banks.AsNoTracking().SingleAsync(b => b.Id == account.BankId, cancellationToken);
        var numbers = await db.MoneyAccountNumbers.AsNoTracking().Where(n => n.MoneyAccountId == account.Id).ToDictionaryAsync(n => n.Kind, n => n.Value, cancellationToken);
        return new ClaimForm(
            new AccountToPayInto(
                bank.NameFa,
                bank.NameEn,
                account.Holders,
                numbers.GetValueOrDefault(BankNumberKind.Account),
                numbers.GetValueOrDefault(BankNumberKind.Iban),
                numbers.GetValueOrDefault(BankNumberKind.Card)),
            warn);
    }

    public async Task<Result<OwnClaim>> SendAsync(SendClaimRequest input, Guid key, CancellationToken cancellationToken) =>
        await AnswerAsync(await claims.SendAsync(input, await TenuresAsync(cancellationToken), key, cancellationToken), cancellationToken);

    public async Task<Result<OwnClaim>> WithdrawAsync(long id, Guid key, CancellationToken cancellationToken) =>
        await AnswerAsync(await claims.WithdrawAsync(id, await TenuresAsync(cancellationToken), key, cancellationToken), cancellationToken);

    /// <summary>Debts of a former resident that the user is asked to take over (R-0011 FR-9).</summary>
    public async Task<IReadOnlyList<OwnDebtOffer>> OffersAsync(CancellationToken cancellationToken) =>
        await moves.OffersAsync(await TenuresAsync(cancellationToken), cancellationToken);

    public async Task<Result<OwnDebtOfferAnswer>> AnswerOfferAsync(long id, AnswerDebtOfferRequest input, Guid key, CancellationToken cancellationToken) =>
        await moves.AnswerOwnAsync(id, input, await TenuresAsync(cancellationToken), key, cancellationToken);

    /// <summary>The debt status of the other side of each running tenure (R-0004 FR-10).</summary>
    public async Task<IReadOnlyList<OtherSide>> OtherSidesAsync(CancellationToken cancellationToken) =>
        await sides.OfAsync(await TenuresAsync(cancellationToken), cancellationToken);

    private async Task<List<long>> TenuresAsync(CancellationToken cancellationToken) =>
        [.. (await scopes.OwnTenuresAsync(cancellationToken)).Select(t => t.TenureId)];

    private async Task<Result<OwnClaim>> AnswerAsync(Result<long> saved, CancellationToken cancellationToken) =>
        saved.IsSuccess ? await GetClaimAsync(saved.Value, cancellationToken) : Result.Failure<OwnClaim>(saved.Errors);

    private async Task<IReadOnlyList<OwnPayment>> DescribeAsync(IReadOnlyList<Payment> payments, CancellationToken cancellationToken)
    {
        var ids = payments.Select(p => p.Id).ToList();
        var settled = await debts.RowsAsync(
            db.Obligations.AsNoTracking().Where(o => db.PaymentAllocations.Any(a => ids.Contains(a.PaymentId) && a.ObligationId == o.Id)), cancellationToken);
        var reversals = await treasury.ReversalsAsync(payments.Select(p => p.JournalEntryId), cancellationToken);
        return [.. payments.Select(p =>
        {
            var paid = p.Allocations.ToDictionary(a => a.ObligationId, a => a.AmountRials);
            var reversal = reversals.GetValueOrDefault(p.JournalEntryId!.Value);
            return new OwnPayment(
                p.Id,
                p.TenureId,
                p.ClaimId,
                p.PaidOn,
                (Contracts.Payments.PaymentMethod)(int)p.Method,
                p.Reference,
                p.AmountRials,
                p.CreditRials,
                [.. settled.Where(d => paid.ContainsKey(d.Debt.Debt.Id)).GroupBy(d => d.Reference).Select(g => new PaidDebt(g.Key, g.Sum(d => paid[d.Debt.Debt.Id])))],
                reversal?.Date,
                reversal?.Reason);
        })];
    }

    private async Task<IReadOnlyList<OwnClaim>> DescribeAsync(IReadOnlyList<PaymentClaim> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(c => c.Id).ToList();
        var payments = (await DescribeAsync(
                await db.Payments.AsNoTracking().Include(p => p.Allocations).Where(p => p.ClaimId != null && ids.Contains(p.ClaimId.Value)).ToListAsync(cancellationToken),
                cancellationToken))
            .ToDictionary(p => p.ClaimId!.Value);
        var outcomes = await claims.OutcomesAsync(rows, cancellationToken);
        var named = await claims.NameDebtsAsync(rows, cancellationToken);
        var receipts = await files.ItemsAsync(rows.Select(c => c.ReceiptFileId), cancellationToken);
        return [.. rows.Select(c => new OwnClaim(
            c.Id,
            c.TenureId,
            (Contracts.Payments.ClaimStatus)(int)c.Status,
            c.AmountRials,
            c.PaidOn,
            (Contracts.Payments.PaymentMethod)(int)c.Method,
            c.Reference,
            c.ReceiptFileId is { } file ? receipts[file] : null,
            c.ReceiptText,
            named(c),
            payments.GetValueOrDefault(c.Id),
            claims.CanWithdraw(c),
            claims.History(c, outcomes.GetValueOrDefault(c.Id), nameOf: null)))];
    }
}
