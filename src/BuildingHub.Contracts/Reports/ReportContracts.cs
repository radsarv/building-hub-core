using System.Text.Json.Serialization;
using BuildingHub.Contracts.Building;
using BuildingHub.Contracts.Ledger;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Treasury;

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
/// manager or one stay for an owner or resident who left. <c>Label</c> is the Solar Hijri year of a fiscal year, or two joined with a hyphen; null for the other kinds.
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

/// <summary>An amount of a cost category, or of an account of the ledger for what belongs to none, such as other income and the
/// collection buffer. Exactly one of the two is set.</summary>
public sealed record CategoryAmount(CostCategoryReference? Category, AccountReference? Account, long Amount);

/// <summary>What was spent on a category since the start of the books, and the part no charge has asked for yet.</summary>
public sealed record UnchargedCosts(CostCategoryReference Category, long Spent, long Charged, long Left);

/// <summary>What a fund was worth when the period started and when it ended: <c>End</c> is <c>Start</c> and <c>CameIn</c> less
/// <c>WentOut</c>, and <c>Moved</c>, what came from or went to other funds. Opening balances are in <c>Start</c>. <c>Money</c> is
/// the part of <c>End</c> in the bank and the cash box. For the shortfall coverage reserve, <c>CameIn</c> is what was collected
/// and <c>WentOut</c> what was used.</summary>
public sealed record FundSummary(FundCode Fund, long Start, long CameIn, long WentOut, long Moved, long End, long Money);

/// <summary>What payers owe the building today and what it keeps for them. <c>Overdue</c> is part of <c>Owed</c>,
/// <c>Deactivated</c> is not (R-0011 FR-10).</summary>
public sealed record OwedTotals(long Owed, long Overdue, long Deactivated, long Credit);

/// <summary>Where the building's money came from, where it went and what is left. <c>CameIn</c> and <c>WentOut</c> are the income
/// and the costs of the income statement, and <c>Funds</c> end as in the balance sheet. <c>Uncharged</c> has only categories that
/// were charged on their own at least once. A summary of some records only (<c>blockId</c>, <c>wholeBuilding</c>) has no
/// <c>Funds</c> and no <c>Owed</c>, which the blocks share. <c>Owed</c> is about today, whatever the period, so it is null too for
/// who left and for past managers.</summary>
public sealed record BuildingSummary(
    ReportPeriod Period,
    long CameIn,
    long WentOut,
    IReadOnlyList<CategoryAmount> Income,
    IReadOnlyList<CategoryAmount> Spending,
    IReadOnlyList<UnchargedCosts> Uncharged,
    IReadOnlyList<FundSummary>? Funds,
    OwedTotals? Owed);

/// <summary>What was recorded for a block in a fund. <c>Charged</c> is all its income, <c>Collected</c> what was received in the
/// period, also for older charges, and <c>Left</c> is <c>Charged</c> less <c>Spent</c>.</summary>
public sealed record BlockFund(FundCode Fund, long Charged, long Collected, long Spent, long Left);

/// <summary>What a block was charged and what was spent for it, by category; see <see cref="CategoryAmount"/>.</summary>
public sealed record BlockCategory(CostCategoryReference? Category, AccountReference? Account, long Charged, long Spent);

/// <summary>A block in the block summary. <c>Funds</c> is null when the reader sees only its totals per category (R-0028 FR-10).
/// <c>IsOwn</c> tells owners and residents their own block.</summary>
public sealed record BlockFigures(BlockReference Block, bool IsOwn, IReadOnlyList<BlockFund>? Funds, IReadOnlyList<BlockCategory> Categories);

/// <summary>The records of each block in the period (R-0028 FR-7); empty while the building has one block. <c>WholeBuilding</c> is
/// what was recorded for no block, for who reads the books, and null for owners and residents.</summary>
public sealed record BlockSummary(ReportPeriod Period, IReadOnlyList<BlockFigures> Blocks, IReadOnlyList<BlockFund>? WholeBuilding);

/// <summary>An expense as members see it. <c>Company</c> is null when the money went to a person, or to a payee without a record,
/// who may be one. An expense of an earlier period that was taken back in this one <c>IsTakenBack</c>, with an
/// <c>Amount</c> below zero.</summary>
public sealed record ReportedExpense(
    DateOnly Date, string Description, CostCategoryReference Category, BlockReference? Block, string? Company, long Amount, bool IsTakenBack);

/// <summary>What was spent on a block whose expenses the reader does not see one by one.</summary>
public sealed record BlockExpenses(BlockReference Block, long Amount);

/// <summary>A page of the expenses of a period, the latest first. <c>Amount</c> is the sum of all that match, with
/// <c>OtherBlocks</c>, which <c>Total</c> does not count. <c>Categories</c> are all that the period has, for the filter.</summary>
public sealed record ExpenseReport(
    ReportPeriod Period,
    IReadOnlyList<ReportedExpense> Items,
    int Page,
    int PageSize,
    int Total,
    long Amount,
    IReadOnlyList<BlockExpenses> OtherBlocks,
    IReadOnlyList<CostCategoryReference> Categories);

/// <summary>Whose overdue debts to list.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UnpaidShown>))]
public enum UnpaidShown
{
    All,

    /// <summary>Residents of today.</summary>
    Residents,

    /// <summary>Owners of today.</summary>
    Owners,

    /// <summary>Owners and residents who left.</summary>
    Former,
}

/// <summary>The overdue debts of a payer. <c>Since</c> is the oldest due date among them, <c>DaysLate</c> days ago.</summary>
public sealed record UnpaidItem(PayerReference Payer, DateOnly Since, int DaysLate, long Overdue);

/// <summary>Debts the manager does not count as owed (R-0011 FR-10), of so many payers.</summary>
public sealed record DeactivatedDebts(int Payers, long Amount);

/// <summary>A page of the payers with overdue debts on <c>AsOf</c>, today. <c>Overdue</c> is the sum of all that match;
/// <c>Deactivated</c> is not in it.</summary>
public sealed record UnpaidList(
    DateOnly AsOf, IReadOnlyList<UnpaidItem> Items, int Page, int PageSize, int Total, long Overdue, DeactivatedDebts Deactivated);

/// <summary>A rule by its name; without an English one the Persian is shown.</summary>
public sealed record RuleReference(long Id, string NameFa, string? NameEn);

/// <summary>What owners and residents see of overdue debts while <c>Rules</c> allow it (R-0014 FR-6): the apartments whose owner or
/// resident of today has one, without names and amounts. <c>Blocks</c> are the blocks it covers; empty while the building has
/// one.</summary>
public sealed record UnpaidApartments(DateOnly AsOf, IReadOnlyList<string> Apartments, IReadOnlyList<RuleReference> Rules, IReadOnlyList<BlockReference> Blocks);
