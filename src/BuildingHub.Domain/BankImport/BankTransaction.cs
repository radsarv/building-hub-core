using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.People;

namespace BuildingHub.Domain.BankImport;

/// <summary>Where a bank transaction was first read from.</summary>
public enum BankTransactionSource
{
    /// <summary>A message of the bank that the manager pasted.</summary>
    Message,

    /// <summary>A statement file.</summary>
    Statement,

    /// <summary>The manager typed it.</summary>
    Manual,
}

/// <summary>
/// A deposit into or withdrawal from the building's bank account as the bank tells it (<c>BankImport.BankTransaction</c>,
/// R-0013). It is not in the ledger: only what the manager confirms is posted (FR-6). The account has each movement once,
/// whatever it was read from (FR-4).
/// </summary>
public sealed class BankTransaction : TrackedEntity, ITenantOwned
{
    private BankTransaction()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long MoneyAccountId { get; private set; }

    /// <summary>The day and the minute the bank writes, in Tehran.</summary>
    public DateOnly Date { get; private set; }

    public TimeOnly Time { get; private set; }

    /// <summary>The second, where a statement told it.</summary>
    public int? Second { get; private set; }

    public BankDirection Direction { get; private set; }

    /// <summary>In rials, so that queries can add it up.</summary>
    public long AmountRials { get; private set; }

    public Money Amount => Money.FromRials(AmountRials);

    /// <summary>The account's balance after it.</summary>
    public Money Balance { get; private set; }

    public BankTransactionSource Source { get; private set; }

    public string? Description { get; private set; }

    /// <summary>The other party: a card or account number, or a name.</summary>
    public string? Counterparty { get; private set; }

    /// <summary>What people's bank identifiers are compared with (R-0020 FR-5).</summary>
    public string? CounterpartyKey { get; private set; }

    public string? SerialNumber { get; private set; }

    public string? DepositId { get; private set; }

    /// <summary>The import that added it, or that completed what a message or the manager had told.</summary>
    public long? StatementImportId { get; private set; }

    public BankMovement Movement => new(Date, Time, Direction, Amount, Balance);

    /// <summary>Whether a statement can complete it: it says nothing beyond the movement. What the manager typed is never
    /// replaced.</summary>
    public bool IsBare => Description is null && Counterparty is null && SerialNumber is null && DepositId is null;

    public static BankTransaction FromMessage(long moneyAccountId, BankMovement movement) => Of(moneyAccountId, movement, BankTransactionSource.Message);

    public static BankTransaction FromStatement(long moneyAccountId, BankMovement movement, BankDetails details, long importId)
    {
        var created = Of(moneyAccountId, movement, BankTransactionSource.Statement);
        created.Complete(details, importId);
        return created;
    }

    /// <summary>Checks and creates what the manager typed (FR-7). The balance is required, because duplicates and gaps are
    /// found by it.</summary>
    public static Result<BankTransaction> Typed(long moneyAccountId, BankMovement movement, string? counterparty, string? description)
    {
        var errors = new List<DomainError>();
        if (!Enum.IsDefined(movement.Direction))
        {
            errors.Add(new DomainError(TextRules.InvalidFormat, "direction"));
        }

        if (!IsAmount(movement.Amount))
        {
            errors.Add(new DomainError(PeopleErrors.OutOfRange, "amount"));
        }

        if (!IsBalance(movement.Balance))
        {
            errors.Add(new DomainError(PeopleErrors.OutOfRange, "balance"));
        }

        var identifier = string.IsNullOrWhiteSpace(counterparty) ? null : CheckedBankIdentifier.Read(counterparty);
        if (identifier is { IsSuccess: false })
        {
            errors.Add(identifier.Errors[0] with { Field = "counterparty" });
        }

        var text = TextRules.OptionalText(description, BankDetails.DescriptionMaxLength, "description", errors);
        if (errors.Count > 0)
        {
            return Result.Failure<BankTransaction>(errors);
        }

        var created = Of(moneyAccountId, movement, BankTransactionSource.Manual);
        (created.Description, created.Counterparty, created.CounterpartyKey) = (text, identifier?.Value.Value, identifier?.Value.SearchKey);
        return created;
    }

    public static bool IsAmount(Money amount) => amount.IsPositive && amount <= JournalLine.MaxAmount;

    public static bool IsBalance(Money balance) => !balance.IsNegative && balance <= JournalLine.MaxAmount;

    /// <summary>Adds what a statement tells about the same movement.</summary>
    public void Complete(BankDetails details, long importId)
    {
        ArgumentNullException.ThrowIfNull(details);
        (Second, Description, Counterparty) = (details.Second, details.Description, details.Counterparty);
        (CounterpartyKey, SerialNumber, DepositId) = (details.CounterpartyKey, details.SerialNumber, details.DepositId);
        // What a statement added stays with the import that added it.
        StatementImportId = Source == BankTransactionSource.Statement ? StatementImportId ?? importId : importId;
    }

    /// <summary>Takes back what an import added to it.</summary>
    public void Uncomplete()
    {
        if (Source == BankTransactionSource.Statement)
        {
            throw new InvalidOperationException("What a statement added is deleted with its import.");
        }

        (Second, Description, Counterparty, CounterpartyKey, SerialNumber, DepositId, StatementImportId) = (null, null, null, null, null, null, null);
    }

    private static BankTransaction Of(long moneyAccountId, BankMovement movement, BankTransactionSource source) => new()
    {
        MoneyAccountId = moneyAccountId,
        Date = movement.Date,
        Time = movement.Time,
        Direction = movement.Direction,
        AmountRials = movement.Amount.Rials,
        Balance = movement.Balance,
        Source = source,
    };
}

/// <summary>A statement file whose transactions were added (<c>BankImport.BankStatementImport</c>, R-0013 FR-3). The file itself
/// is not kept (R-0029 FR-9). The last import can be taken back.</summary>
public sealed class BankStatementImport : TrackedEntity, ITenantOwned
{
    private BankStatementImport()
    {
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long MoneyAccountId { get; private set; }

    /// <summary>The first and last day of the file, which tell up to when statements are imported (R-0029 FR-12).</summary>
    public DateOnly FirstDate { get; private set; }

    public DateOnly LastDate { get; private set; }

    /// <summary>The transactions it added.</summary>
    public int Added { get; private set; }

    /// <summary>The transactions of messages and the manager that it completed.</summary>
    public int Completed { get; private set; }

    public static BankStatementImport Of(long moneyAccountId, DateOnly firstDate, DateOnly lastDate, int added, int completed) => new()
    {
        MoneyAccountId = moneyAccountId,
        FirstDate = firstDate,
        LastDate = lastDate,
        Added = added,
        Completed = completed,
    };
}

public static class BankImportErrors
{
    /// <summary>Messages and statements of the account's bank cannot be read yet: type the transactions by hand.</summary>
    public const string BankNotSupported = "bank_import.bank_not_supported";

    /// <summary>The text is no message of a known bank (R-0013 FR-7).</summary>
    public const string MessageUnreadable = "bank_import.message_unreadable";

    /// <summary>Neither CSV nor an <c>.xlsx</c> workbook, or a damaged file.</summary>
    public const string StatementUnreadable = "bank_import.statement_unreadable";

    /// <summary>The statement has no column for the field.</summary>
    public const string ColumnMissing = "bank_import.column_missing";

    /// <summary>A row of the statement whose day, time, amount or balance cannot be read; it is left out.</summary>
    public const string RowUnreadable = "bank_import.row_unreadable";

    /// <summary>The account has the same transaction already.</summary>
    public const string AlreadyThere = "bank_import.already_there";

    /// <summary>Only what the manager typed is deleted by itself.</summary>
    public const string NotManual = "bank_import.not_manual";

    /// <summary>Another import came after this one: take that one back first.</summary>
    public const string NotLastImport = "bank_import.not_last_import";
}
