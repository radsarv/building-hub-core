using BuildingHub.Application.Common;
using BuildingHub.Contracts.BankImport;
using BuildingHub.Domain.BankImport;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using BankTransactionSource = BuildingHub.Domain.BankImport.BankTransactionSource;

namespace BuildingHub.Application.BankImport;

/// <summary>The bank account in use, with the template of its bank, or null when its messages and statements cannot be read
/// yet.</summary>
internal sealed record OpenBankAccount(MoneyAccount Account, Bank Bank, MoneyAccountNumber Number, IBankTemplate? Template)
{
    public BankImportAccount Item => new(Account.Id, Bank.NameFa, Bank.NameEn, Number.Last4, Account.ActiveFrom, Template is not null);

    /// <summary>Whether <paramref name="number"/> is this account's, whatever zeros it begins with.</summary>
    public bool Has(string number) => number.TrimStart('0') == Number.Value.TrimStart('0');
}

/// <summary>What is known of a transaction that the account has.</summary>
internal sealed record KnownTransaction(BankMovement Movement, int? Second, BankTransactionSource Source, bool IsBare);

/// <summary>What messages, statements and typed transactions share: the account in use, its transactions and the gaps between
/// them (R-0013 FR-4, FR-9).</summary>
public sealed class BankImportAccounts(IAppDb db, IEnumerable<IBankTemplate> templates)
{
    public const string SameTransactionIndex = "IX_BankTransaction_Same";

    /// <summary>The bank account in use; null while the building has none.</summary>
    internal async Task<OpenBankAccount?> FindAsync(CancellationToken cancellationToken)
    {
        if (await db.MoneyAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.Kind == MoneyAccountKind.Bank && a.ActiveTo == null, cancellationToken) is not { } account)
        {
            return null;
        }

        var bank = await db.Banks.AsNoTracking().SingleAsync(b => b.Id == account.BankId, cancellationToken);
        var number = await db.MoneyAccountNumbers.AsNoTracking().SingleAsync(n => n.MoneyAccountId == account.Id && n.Kind == BankNumberKind.Account, cancellationToken);
        return new OpenBankAccount(account, bank, number, templates.FirstOrDefault(t => t.BankNameEn == bank.NameEn));
    }

    /// <summary>The bank account in use, or why nothing can be added to it.</summary>
    internal async Task<Result<OpenBankAccount>> RequireAsync(bool readable, CancellationToken cancellationToken) =>
        await FindAsync(cancellationToken) switch
        {
            null => new DomainError(TreasuryErrors.BankAccountRequired),
            { Template: null } when readable => new DomainError(BankImportErrors.BankNotSupported),
            var found => found,
        };

    internal async Task<Dictionary<BankMovement, KnownTransaction>> KnownAsync(long accountId, CancellationToken cancellationToken)
    {
        var rows = await db.BankTransactions.AsNoTracking()
            .Where(t => t.MoneyAccountId == accountId)
            .Select(t => new
            {
                t.Date,
                t.Time,
                t.Second,
                t.Direction,
                t.AmountRials,
                t.Balance,
                t.Source,
                IsBare = t.Description == null && t.Counterparty == null && t.SerialNumber == null && t.DepositId == null,
            })
            .ToListAsync(cancellationToken);
        return rows
            .Select(t => new KnownTransaction(new BankMovement(t.Date, t.Time, t.Direction, Money.FromRials(t.AmountRials), t.Balance), t.Second, t.Source, t.IsBare))
            .ToDictionary(t => t.Movement);
    }

    /// <summary>The account's transactions together with <paramref name="added"/> ones, in order.</summary>
    internal static BankChain Chain(OpenBankAccount account, IEnumerable<KnownTransaction> known, IEnumerable<(BankMovement Movement, int? Second)> added) =>
        BankChain.Of(known.Select(k => (k.Movement, k.Second)).Concat(added), account.Account.OpeningBankBalance);

    internal static BankGapItem Item(BankGap gap, int? row = null) => new(
        gap.Earlier is { } earlier ? new BankMoment(earlier.Date, earlier.Time) : null,
        new BankMoment(gap.Later.Date, gap.Later.Time),
        gap.Expected.Rials,
        gap.Later.BalanceBefore.Rials,
        gap.Change.Rials,
        row);

    /// <summary>The gaps beside <paramref name="movements"/>.</summary>
    internal static List<BankGapItem> GapsBeside(BankChain chain, IReadOnlySet<BankMovement> movements) =>
        [.. chain.Gaps.Where(g => movements.Contains(g.Later) || (g.Earlier is { } earlier && movements.Contains(earlier))).Select(g => Item(g))];
}
