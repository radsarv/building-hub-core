using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;

namespace BuildingHub.Domain.BankImport;

public enum BankDirection
{
    /// <summary>Into the account.</summary>
    Deposit,

    /// <summary>Out of the account.</summary>
    Withdrawal,
}

/// <summary>
/// One movement of a bank account as the bank tells it (R-0013 FR-4): the same values, to the minute, are the same movement,
/// whether they come from a message, a statement or the manager. <c>Date</c> and <c>Time</c> are those the bank writes, in
/// Tehran; <c>Balance</c> is the one after the movement.
/// </summary>
public readonly record struct BankMovement(DateOnly Date, TimeOnly Time, BankDirection Direction, Money Amount, Money Balance)
{
    /// <summary>To the minute: messages have no seconds.</summary>
    public TimeOnly Time { get; } = new(Time.Hour, Time.Minute);

    public Money BalanceBefore => Direction == BankDirection.Deposit ? Balance - Amount : Balance + Amount;
}

/// <summary>What a statement tells beyond the movement itself; messages tell none of it. Texts are normalised (FR-8) and cut
/// to what the database keeps, because the bank wrote them and nobody can shorten them.</summary>
public sealed record BankDetails
{
    public const int DescriptionMaxLength = 300;
    public const int NumberMaxLength = 40;

    private BankDetails()
    {
    }

    /// <summary>The second of the movement's minute, which orders movements of one minute.</summary>
    public int Second { get; private init; }

    public string? Description { get; private init; }

    /// <summary>The other party: a card or account number, or a name.</summary>
    public string? Counterparty { get; private init; }

    /// <summary>What people's bank identifiers are compared with (R-0020 FR-5); null when the other party is neither a number
    /// nor a name.</summary>
    public string? CounterpartyKey { get; private init; }

    public string? SerialNumber { get; private init; }

    public string? DepositId { get; private init; }

    /// <summary>Whether it tells anything about the movement.</summary>
    public bool IsEmpty => Description is null && Counterparty is null && SerialNumber is null && DepositId is null;

    public static BankDetails Of(int second, string? description, string? counterparty, string? serialNumber, string? depositId)
    {
        var identifier = CheckedBankIdentifier.Read(counterparty);
        return new BankDetails
        {
            Second = second,
            Description = Cut(description, DescriptionMaxLength),
            Counterparty = identifier.IsSuccess ? identifier.Value.Value : Cut(counterparty, CheckedBankIdentifier.MaxLength),
            CounterpartyKey = identifier.IsSuccess ? identifier.Value.SearchKey : null,
            SerialNumber = Cut(serialNumber, NumberMaxLength),
            DepositId = Cut(depositId, NumberMaxLength),
        };
    }

    private static string? Cut(string? text, int length)
    {
        var words = (PersianText.Clean(text) ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var spaced = string.Join(' ', words);
        return spaced.Length switch
        {
            0 => null,
            var all when all > length => spaced[..length].TrimEnd(),
            _ => spaced,
        };
    }
}
