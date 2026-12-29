using System.Text.Json.Serialization;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;

namespace BuildingHub.Contracts.Reports;

/// <summary>What a report covers. Months and seasons are Solar Hijri; <c>FiscalYear</c> is also the initial and a gap-filler
/// period; <c>Custom</c> is any range of days.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ReportPeriodKind>))]
public enum ReportPeriodKind
{
    FiscalYear,
    Month,
    Season,
    Custom,
}

/// <summary>The period of a report. <c>Start</c> and <c>End</c> are the whole period, <c>From</c> and <c>To</c> the days the
/// report covers: not before the start of the books, not after today while the period runs, and within one term for a past
/// manager. <c>Label</c> is the Solar Hijri year of a fiscal year, or two joined with a hyphen; null for the other kinds.
/// <c>Previous</c> and <c>Next</c> are days in the periods beside it, null where there is nothing to show.</summary>
public sealed record ReportPeriod(
    ReportPeriodKind Kind, DateOnly From, DateOnly To, DateOnly Start, DateOnly End, string? Label, bool IsGap, DateOnly? Previous, DateOnly? Next);

/// <summary>An account of the chart, as a report names it.</summary>
public sealed record AccountReference(string Code, string NameFa, string NameEn, AccountType Type);

/// <summary>An account in a fund. <c>Opening</c> and <c>Closing</c> are debits less credits of everything posted before the
/// period and up to its end, <c>Debit</c> and <c>Credit</c> what was posted in it.</summary>
public sealed record TrialBalanceItem(
    string AccountCode, string NameFa, string NameEn, AccountType Type, FundCode Fund, long Opening, long Debit, long Credit, long Closing);

/// <summary>The accounts of each fund with a balance or movements, by code, in rials. The ledger as it was posted, so the
/// closing entries of a year are in it. Within each fund the debits and credits are equal and the balances add up to zero, unless
/// the report is of one block: entries balance per fund, not per block.</summary>
public sealed record TrialBalanceResponse(ReportPeriod Period, IReadOnlyList<TrialBalanceItem> Items);

/// <summary>An account in the general ledger; see <see cref="TrialBalanceItem"/> for the amounts.</summary>
public sealed record GeneralLedgerAccount(AccountReference Account, long Opening, long Debit, long Credit, long Closing);

/// <summary>The accounts with movements in the period, by code. The movements of each are its account ledger.</summary>
public sealed record GeneralLedger(ReportPeriod Period, IReadOnlyList<GeneralLedgerAccount> Accounts);

/// <summary>What an entry moved in an account and fund. <c>Balance</c> is the balance after it, debits less credits.
/// <c>Payer</c> is set when the entry is about one owner or resident.</summary>
public sealed record AccountMovement(
    long EntryId, long Number, DateOnly Date, JournalEntryKind Kind, string Description, FundCode Fund, long Debit, long Credit, long Balance, PayerReference? Payer);

/// <summary>An account with a page of its movements, the oldest first. The amounts are of the whole period, whatever the
/// page.</summary>
public sealed record AccountLedger(
    ReportPeriod Period, AccountReference Account, long Opening, long Debit, long Credit, long Closing,
    IReadOnlyList<AccountMovement> Items, int Page, int PageSize, int Total);

/// <summary>What an entry changed in what a payer owes. <c>Paid</c> is all that lowered it: payments, credit used, debts written
/// off or moved, and charges taken back; <c>Kind</c> tells which. <c>Owed</c> is what was owed after it.</summary>
public sealed record TenureMovement(long EntryId, long Number, DateOnly Date, JournalEntryKind Kind, string Description, long Charged, long Paid, long Owed);

/// <summary>What one owner or resident was charged and paid, the oldest first. Credit is not part of it. For the payers
/// themselves the debts the manager does not count are left out (R-0011 FR-10), and only charges have a description, since a
/// reason may name others.</summary>
public sealed record TenureLedger(
    ReportPeriod Period, PayerReference Payer, long Opening, long Charged, long Paid, long Closing,
    IReadOnlyList<TenureMovement> Items, int Page, int PageSize, int Total);

/// <summary>An account with its amount on the account's normal side: credits for income, liabilities and fund balances.</summary>
public sealed record ReportAmount(AccountReference Account, long Amount);

/// <summary><c>Result</c> is the income less both kinds of costs.</summary>
public sealed record IncomeTotals(long Income, long RunningCosts, long MajorCosts, long Result);

/// <summary>The income statement of a fund. Major costs are the capital and the exceptional ones (R-0012 AC-3).</summary>
public sealed record FundIncome(
    FundCode Fund, IReadOnlyList<ReportAmount> Income, IReadOnlyList<ReportAmount> RunningCosts, IReadOnlyList<ReportAmount> MajorCosts, IncomeTotals Totals);

/// <summary>Income and costs of the period, without the closing entries of a year. Funds and accounts without an amount are left
/// out.</summary>
public sealed record IncomeStatement(ReportPeriod Period, IReadOnlyList<FundIncome> Funds, IncomeTotals Totals);

/// <summary>What a fund is worth. <c>MovedThisYear</c> came from or went to other funds in the fiscal year of the day;
/// <c>ResultThisYear</c> is the income less costs of that year up to the day, as long as closing has not added it to the fund;
/// <c>EarlierYears</c> is the rest, the opening balances included. <c>Total</c> is their sum.</summary>
public sealed record FundWorth(long EarlierYears, long MovedThisYear, long ResultThisYear, long Total);

/// <summary><c>Assets</c> are always the <c>Liabilities</c> and the total <c>Worth</c> together.</summary>
public sealed record BalanceSheetTotals(long Assets, long Liabilities, FundWorth Worth);

public sealed record FundBalanceSheet(FundCode Fund, IReadOnlyList<ReportAmount> Assets, IReadOnlyList<ReportAmount> Liabilities, BalanceSheetTotals Totals);

/// <summary>What every fund has, owes and is worth on one day, <c>AsOf</c>: the last day the period covers.</summary>
public sealed record BalanceSheet(ReportPeriod Period, DateOnly AsOf, IReadOnlyList<FundBalanceSheet> Funds, BalanceSheetTotals Totals);
