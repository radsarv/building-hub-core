using System.Text.Json.Serialization;

namespace BuildingHub.Contracts.BankImport;

[JsonConverter(typeof(JsonStringEnumConverter<BankDirection>))]
public enum BankDirection
{
    Deposit,
    Withdrawal,
}

/// <summary>Where a transaction was first read from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BankTransactionSource>))]
public enum BankTransactionSource
{
    Message,
    Statement,
    Manual,
}

/// <summary>What a pasted message becomes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BankMessageResult>))]
public enum BankMessageResult
{
    /// <summary>A new transaction.</summary>
    New,

    /// <summary>The account has it, from a message, a statement or the manager; or an earlier message of the text says the
    /// same.</summary>
    AlreadyThere,

    /// <summary>It is of another account than the building's.</summary>
    OtherAccount,

    /// <summary>It is from before the first day of the building's account.</summary>
    BeforeAccount,

    /// <summary>No template can read it (R-0013 FR-7): type it by hand.</summary>
    Unreadable,
}

/// <summary>The building's bank account as the import shows it. <c>CanRead</c> is false when messages and statements of its bank
/// cannot be read yet.</summary>
public sealed record BankImportAccount(long Id, string BankNameFa, string BankNameEn, string Last4, DateOnly ActiveFrom, bool CanRead);

/// <summary>A day and minute as the bank writes them, in Tehran.</summary>
public sealed record BankMoment(DateOnly Date, TimeOnly Time);

/// <summary>A place where the balance changed by <c>Change</c> without a transaction that tells why (R-0013 FR-9).
/// <c>Earlier</c> is null before the first transaction, where <c>ExpectedBalance</c> is the one the account was added with.
/// <c>FoundBalance</c> is the one before <c>Later</c>. <c>Row</c> is the row of the imported file that <c>Later</c> is, counted
/// from 1 without the header.</summary>
public sealed record BankGapItem(BankMoment? Earlier, BankMoment Later, long ExpectedBalance, long FoundBalance, long Change, int? Row = null);

/// <summary>The last import of a statement, which can be taken back.</summary>
public sealed record BankStatementImportItem(long Id, DateTimeOffset ImportedAt, DateOnly From, DateOnly To, int Added, int Completed);

/// <summary>
/// The state of the bank data. <c>ToReview</c> counts the transactions that are not reviewed, which are <c>Deposits</c> and
/// <c>Withdrawals</c> rials together. Up to <c>StatementsTo</c> and <c>MessagesTo</c> there are statements and messages of the
/// account (R-0029 FR-12), with <c>Gaps</c> between its transactions. <c>LastImport</c> is for the manager.
/// </summary>
public sealed record BankImportOverview(
    BankImportAccount? Account,
    DateOnly? StatementsTo,
    DateOnly? MessagesTo,
    int ToReview,
    long Deposits,
    long Withdrawals,
    IReadOnlyList<BankGapItem> Gaps,
    BankStatementImportItem? LastImport);

/// <summary>A transaction of the bank (R-0013). <c>Counterparty</c> is the other party, a number or a name. Messages tell
/// neither it nor the description.</summary>
public sealed record BankTransactionItem(
    long Id,
    long MoneyAccountId,
    DateOnly Date,
    TimeOnly Time,
    BankDirection Direction,
    long Amount,
    long Balance,
    BankTransactionSource Source,
    string? Description,
    string? Counterparty,
    string? SerialNumber,
    string? DepositId);

/// <summary>A transaction typed by hand (FR-7). <c>AcceptGaps</c> adds it although its balance does not fit the transactions
/// beside it.</summary>
public sealed record AddBankTransactionRequest(
    DateOnly Date,
    TimeOnly Time,
    BankDirection Direction,
    long Amount,
    long Balance,
    string? Counterparty = null,
    string? Description = null,
    bool AcceptGaps = false);

/// <summary><c>Transaction</c> is null, and nothing was added, when <c>Gaps</c> were not accepted.</summary>
public sealed record AddBankTransactionResponse(BankTransactionItem? Transaction, IReadOnlyList<BankGapItem> Gaps);

/// <summary>One or more messages of the bank, one after the other (FR-1).</summary>
public sealed record BankMessagesRequest(string? Text);

/// <summary>A message in the order of the text. <c>Text</c> is the beginning of one that cannot be read; the others have the
/// values. <c>Source</c> tells where a transaction that is there already came from, and <c>AccountLast4</c> which other account
/// it is of.</summary>
public sealed record BankMessageItem(
    BankMessageResult Result,
    string? Text = null,
    DateOnly? Date = null,
    TimeOnly? Time = null,
    BankDirection? Direction = null,
    long? Amount = null,
    long? Balance = null,
    BankTransactionSource? Source = null,
    string? AccountLast4 = null);

/// <summary>What pasted messages hold. The <c>New</c> ones were added, or would be when <c>Saved</c> is false.</summary>
public sealed record BankMessagesResponse(bool Saved, BankImportAccount Account, int New, IReadOnlyList<BankMessageItem> Messages, IReadOnlyList<BankGapItem> Gaps);

/// <summary>
/// What a statement holds (FR-3). <c>Rows</c> = <c>New</c> + <c>AlreadyThere</c> + <c>BeforeAccount</c> + the errors of
/// <c>Findings</c>. Of those already there, <c>Completed</c> came from messages or the manager and get what
/// the statement tells. <c>MayBeOtherAccount</c> warns that nothing in the file fits the account, because a file names none.
/// <c>ImportId</c> is set when something was saved.
/// </summary>
public sealed record BankStatementResponse(
    bool Saved,
    long? ImportId,
    BankImportAccount Account,
    DateOnly? From,
    DateOnly? To,
    int Rows,
    int New,
    int AlreadyThere,
    int Completed,
    int BeforeAccount,
    bool MayBeOtherAccount,
    IReadOnlyList<BankGapItem> Gaps,
    IReadOnlyList<BankStatementFinding> Findings);

/// <summary>An error, which leaves the row out, or a warning of a row of a statement, counted from 1 without the
/// header.</summary>
public sealed record BankStatementFinding(int Row, string Code, bool IsError);

/// <summary>What a pasted receipt tells for a payment claim (R-0010 FR-9). The payer checks it: the amount of a withdrawal may
/// include the bank's fee. <c>Reference</c> is null when the bank's messages have none.</summary>
public sealed record ReadReceiptResponse(DateOnly PaidOn, long Amount, BankDirection Direction, string? Reference);

/// <summary>The pasted text of a receipt.</summary>
public sealed record ReadReceiptRequest(string? Text);
