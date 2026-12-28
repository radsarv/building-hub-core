using BuildingHub.Application.Common;
using BuildingHub.Domain.Charges;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using BuildingHub.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Ledger;

/// <summary>Something wrong in the ledger: the rule, the row's type and its id.</summary>
public sealed record LedgerFinding(string Rule, string EntityType, long EntityId);

/// <summary>Checks the whole ledger of the current building (R-0007 NFR-1). The posting service and the database keep
/// these rules on every write, so a finding means that rows were changed around them: it is an incident
/// (docs/deployment/README.md).</summary>
public sealed class LedgerConsistency(IAppDb db)
{
    public async Task<IReadOnlyList<LedgerFinding>> CheckAsync(CancellationToken cancellationToken)
    {
        var findings = new List<LedgerFinding>();

        // Every entry balances within each fund, so the trial balance per fund is zero for any period.
        var unbalanced = await db.JournalLines.AsNoTracking()
            .GroupBy(l => new { l.JournalEntryId, l.FundId })
            .Where(g => g.Sum(l => l.DebitRials) != g.Sum(l => l.CreditRials))
            .Select(g => g.Key.JournalEntryId).Distinct().ToListAsync(cancellationToken);
        Add("fund_unbalanced", nameof(JournalEntry), unbalanced);
        Add("without_lines", nameof(JournalEntry), await db.JournalEntries.AsNoTracking().Where(e => !e.Lines.Any()).Select(e => e.Id).ToListAsync(cancellationToken));
        Add("outside_its_year", nameof(JournalEntry), await db.JournalEntries.AsNoTracking()
            .Where(e => !db.FiscalYears.Any(y => y.Id == e.FiscalYearId && y.StartDate <= e.EntryDate && e.EntryDate <= y.EndDate))
            .Select(e => e.Id).ToListAsync(cancellationToken));

        // The numbers of a year are unique, so they have no gap when they start at 1 and there are as many as the last.
        var years = await db.FiscalYears.AsNoTracking().Include(y => y.Numbers).OrderBy(y => y.StartDate).ToListAsync(cancellationToken);
        var numbers = await db.JournalEntries.AsNoTracking().GroupBy(e => e.FiscalYearId)
            .Select(g => new { g.Key, Count = g.LongCount(), First = g.Min(e => e.Number), Last = g.Max(e => e.Number) })
            .ToDictionaryAsync(g => g.Key, cancellationToken);
        Add("number_gap", nameof(FiscalYear), years
            .Where(y => numbers.TryGetValue(y.Id, out var n)
                ? n.First != 1 || n.Last != n.Count || y.Numbers.NextNumber != n.Last + 1
                : y.Numbers.NextNumber != 1)
            .Select(y => y.Id));
        Add("year_gap", nameof(FiscalYear), years.Zip(years.Skip(1)).Where(p => p.Second.StartDate != p.First.EndDate.AddDays(1)).Select(p => p.Second.Id));

        // Closing left no income or expenses in a closed year.
        var results = await db.JournalLines.AsNoTracking()
            .Join(db.JournalEntries, l => l.JournalEntryId, e => e.Id, (l, e) => new { l.AccountId, l.FundId, e.FiscalYearId, Net = l.DebitRials - l.CreditRials })
            .Where(l => db.FiscalYears.Any(y => y.Id == l.FiscalYearId && y.Status == FiscalYearStatus.Closed))
            .GroupBy(l => new { l.AccountId, l.FundId, l.FiscalYearId })
            .Where(g => g.Sum(l => l.Net) != 0)
            .Select(g => new { g.Key.AccountId, g.Key.FiscalYearId })
            .ToListAsync(cancellationToken);
        var yearly = (await db.Accounts.AsNoTracking().ToListAsync(cancellationToken)).Where(a => a.CountsWithinYear).Select(a => a.Id).ToHashSet();
        Add("closed_with_result", nameof(FiscalYear), results.Where(r => yearly.Contains(r.AccountId)).Select(r => r.FiscalYearId).Distinct());

        // Lines of the bank and the cash box, and no others, name a money account of that kind, and a replaced bank account
        // has nothing left (R-0029 FR-5, AC-8).
        var (bank, cash) = (MoneyAccountKind.Bank, MoneyAccountKind.CashBox);
        Add("money_account", nameof(JournalLine), await db.JournalLines.AsNoTracking()
            .Where(l => db.Accounts.Any(a => a.Id == l.AccountId && a.Code == ChartOfAccounts.Bank)
                ? !db.MoneyAccounts.Any(m => m.Id == l.MoneyAccountId && m.Kind == bank)
                : db.Accounts.Any(a => a.Id == l.AccountId && a.Code == ChartOfAccounts.CashBox)
                    ? !db.MoneyAccounts.Any(m => m.Id == l.MoneyAccountId && m.Kind == cash)
                    : l.MoneyAccountId != null)
            .Select(l => l.Id).ToListAsync(cancellationToken));
        var replaced = await db.JournalLines.AsNoTracking()
            .Where(l => db.MoneyAccounts.Any(m => m.Id == l.MoneyAccountId && m.ActiveTo != null))
            .GroupBy(l => new { l.MoneyAccountId, l.FundId })
            .Where(g => g.Sum(l => l.DebitRials) != g.Sum(l => l.CreditRials))
            .Select(g => g.Key.MoneyAccountId!.Value).Distinct().ToListAsync(cancellationToken);
        Add("replaced_account_not_empty", nameof(MoneyAccount), replaced);

        // What each tenure owes in the ledger is what is left of its debts, fund by fund, deactivated ones included and moved ones
        // where they are now (ADR 0005, R-0008 FR-9, R-0011 FR-8, FR-10).
        var owed = await ByTenureAsync(ChartOfAccounts.ReceivableFromResidents, ChartOfAccounts.ReceivableFromOwners);
        var debts = await db.Obligations.AsNoTracking().Where(o => !o.IsCancelled)
            .GroupBy(o => new { o.TenureId, o.Fund })
            .Select(g => new TenureSum(g.Key.TenureId, g.Key.Fund, g.Sum(o => o.AmountRials - o.PaidRials - o.WrittenOffRials - o.MovedRials)))
            .ToListAsync(cancellationToken);
        Add("debts_differ", nameof(Tenure), Differing(owed, debts));

        // What is paid of a debt is what the payments and the credit in force paid of it (R-0010 FR-5, FR-8, R-0011 FR-3).
        var inForce = db.Payments.AsNoTracking().Where(p => !db.JournalEntries.Any(r => r.ReversesEntryId == p.JournalEntryId));
        var used = db.CreditApplications.AsNoTracking().Where(u => !db.JournalEntries.Any(r => r.ReversesEntryId == u.JournalEntryId));
        Add("paid_differs", nameof(Obligation), await db.Obligations.AsNoTracking()
            .Where(o => o.PaidRials != db.PaymentAllocations.Where(a => a.ObligationId == o.Id && inForce.Any(p => p.Id == a.PaymentId)).Sum(a => a.AmountRials)
                + db.CreditApplicationParts.Where(c => c.ObligationId == o.Id && used.Any(u => u.Id == c.ApplicationId)).Sum(c => c.AmountRials))
            .Select(o => o.Id).ToListAsync(cancellationToken));

        // What is written off of a debt is what the write-offs in force took, and the entry of each has the same amount (FR-7).
        Add("written_off_differs", nameof(Obligation), await db.Obligations.AsNoTracking()
            .Where(o => o.WrittenOffRials != db.WriteOffParts.Where(p => p.ObligationId == o.Id
                && db.WriteOffs.Any(w => w.Id == p.WriteOffId && !db.JournalEntries.Any(r => r.ReversesEntryId == w.JournalEntryId))).Sum(p => p.AmountRials))
            .Select(o => o.Id).ToListAsync(cancellationToken));
        Add("write_off_differs", nameof(WriteOff), await db.WriteOffs.AsNoTracking()
            .Where(w => db.WriteOffParts.Where(p => p.WriteOffId == w.Id).Sum(p => p.AmountRials)
                != db.JournalLines.Where(l => l.JournalEntryId == w.JournalEntryId && db.Accounts.Any(a => a.Id == l.AccountId && a.Code == ChartOfAccounts.WriteOffs))
                    .Sum(l => l.DebitRials))
            .Select(w => w.Id).ToListAsync(cancellationToken));

        // What is moved of a debt is what another tenure owes instead, by moves in force; the entry of each move has the same
        // amount (FR-8).
        Add("moved_differs", nameof(Obligation), await db.Obligations.AsNoTracking()
            .Where(o => o.MovedRials != db.Obligations.Where(r => r.MovedFromId == o.Id && !r.IsCancelled).Sum(r => r.AmountRials))
            .Select(o => o.Id).ToListAsync(cancellationToken));
        Add("move_differs", nameof(DebtMove), await db.DebtMoves.AsNoTracking()
            .Where(m => db.Obligations.Where(o => o.MoveId == m.Id).Sum(o => o.AmountRials)
                    != db.JournalLines.Where(l => l.JournalEntryId == m.JournalEntryId && l.TenureId == m.ToTenureId).Sum(l => l.DebitRials)
                || db.Obligations.Any(o => o.MoveId == m.Id && o.IsCancelled != db.JournalEntries.Any(r => r.ReversesEntryId == m.JournalEntryId)))
            .Select(m => m.Id).ToListAsync(cancellationToken));

        // Every rial of a payment settled a debt or became credit, and its entry has the same amount (R-0011).
        Add("payment_differs", nameof(Payment), await db.Payments.AsNoTracking()
            .Where(p => p.AmountRials != p.CreditRials + db.PaymentAllocations.Where(a => a.PaymentId == p.Id).Sum(a => a.AmountRials)
                || p.AmountRials != db.JournalLines.Where(l => l.JournalEntryId == p.JournalEntryId).Sum(l => l.DebitRials))
            .Select(p => p.Id).ToListAsync(cancellationToken));

        // An approved claim has one payment of the approved amount, and no other claim has any (R-0010 FR-5).
        Add("claim_differs", nameof(PaymentClaim), await db.PaymentClaims.AsNoTracking()
            .Where(c => (c.Status == ClaimStatus.Approved) != db.Payments.Any(p =>
                p.ClaimId == c.Id && p.TenureId == c.TenureId && db.ClaimReviews.Any(r => r.ClaimId == c.Id && r.ApprovedRials == p.AmountRials)))
            .Select(c => c.Id).ToListAsync(cancellationToken));

        // The advances of a tenure are its opening credit and what payments left over, less what was used, paid back and
        // transferred, fund by fund, and never below zero (R-0011 FR-2 to FR-5).
        var advances = await ByTenureAsync(ChartOfAccounts.AdvancesFromResidents, ChartOfAccounts.AdvancesFromOwners);
        var opening = await db.OpeningBalances.AsNoTracking().Where(o => o.ConfirmedAt != null)
            .SelectMany(o => o.Figures).Where(f => f.Kind == OpeningFigureKind.Credit)
            .Select(f => new TenureSum(f.TenureId, f.Fund, -f.AmountRials))
            .ToListAsync(cancellationToken);
        var left = await inForce.Where(p => p.CreditFund != null)
            .GroupBy(p => new { p.TenureId, p.CreditFund })
            .Select(g => new TenureSum(g.Key.TenureId, g.Key.CreditFund!.Value, -g.Sum(p => p.CreditRials)))
            .ToListAsync(cancellationToken);
        var applied = await used.SelectMany(u => u.Parts, (u, p) => new { u.TenureId, p.CreditFund, p.AmountRials })
            .GroupBy(p => new { p.TenureId, p.CreditFund })
            .Select(g => new TenureSum(g.Key.TenureId, g.Key.CreditFund, g.Sum(p => p.AmountRials)))
            .ToListAsync(cancellationToken);
        var refunded = await db.Refunds.AsNoTracking().Where(f => !db.JournalEntries.Any(r => r.ReversesEntryId == f.JournalEntryId))
            .GroupBy(f => new { f.TenureId, f.Fund })
            .Select(g => new TenureSum(g.Key.TenureId, g.Key.Fund, g.Sum(f => f.AmountRials)))
            .ToListAsync(cancellationToken);
        var transfers = await db.CreditTransfers.AsNoTracking().Where(t => !db.JournalEntries.Any(r => r.ReversesEntryId == t.JournalEntryId)).ToListAsync(cancellationToken);
        var moved = transfers.SelectMany(t => new[] { new TenureSum(t.FromTenureId, t.FromFund, t.AmountRials), new TenureSum(t.ToTenureId, t.ToFund, -t.AmountRials) });
        Add("credit_differs", nameof(Tenure), Differing(advances, [.. opening, .. left, .. applied, .. refunded, .. moved]));
        Add("credit_below_zero", nameof(Tenure), advances.Where(a => a.Net > 0).Select(a => a.TenureId ?? 0).Distinct());
        return findings;

        void Add(string rule, string type, IEnumerable<long> ids) => findings.AddRange(ids.Select(id => new LedgerFinding(rule, type, id)));

        // Debits less credits of the two accounts.
        Task<List<TenureSum>> ByTenureAsync(string residents, string owners) => db.JournalLines.AsNoTracking()
            .Where(l => db.Accounts.Any(a => a.Id == l.AccountId && (a.Code == residents || a.Code == owners)))
            .Join(db.Funds, l => l.FundId, f => f.Id, (l, f) => new { l.TenureId, Fund = f.Code, Net = l.DebitRials - l.CreditRials })
            .GroupBy(l => new { l.TenureId, l.Fund })
            .Select(g => new TenureSum(g.Key.TenureId, g.Key.Fund, g.Sum(l => l.Net)))
            .ToListAsync(cancellationToken);
    }

    /// <summary>The tenures whose sums in the ledger are not those of the records behind them, in any fund; 0 for lines that
    /// name none.</summary>
    private static IEnumerable<long> Differing(IEnumerable<TenureSum> ledger, IEnumerable<TenureSum> records) =>
        ledger.Concat(records.Select(r => r with { Net = -r.Net }))
            .GroupBy(s => (s.TenureId, s.Fund))
            .Where(g => g.Sum(s => s.Net) != 0)
            .Select(g => g.Key.TenureId ?? 0).Distinct();

    /// <summary>An amount of a tenure in a fund.</summary>
    private sealed record TenureSum(long? TenureId, FundCode Fund, long Net);
}
