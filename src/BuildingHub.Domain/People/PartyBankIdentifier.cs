using System.Globalization;
using BuildingHub.Domain.Common;

namespace BuildingHub.Domain.People;

/// <summary>What a bank statement names a person by (R-0020 FR-1).</summary>
public enum BankIdentifierKind
{
    /// <summary><c>IR</c> and 24 digits.</summary>
    Iban,

    /// <summary>16 digits.</summary>
    Card,

    /// <summary>An account number, digits only.</summary>
    Account,

    /// <summary>A name as the bank writes it.</summary>
    NameAlias,
}

/// <summary>
/// A bank identifier that passed <see cref="Read"/>. <c>Value</c> is what people see. <c>SearchKey</c> is what is
/// compared: the number itself, or for a name its <see cref="PersianText.SearchKey"/>. The key of a number has only
/// digits, after <c>IR</c> for an IBAN, and the key of a name is neither, so one key never means two things.
/// </summary>
public sealed record CheckedBankIdentifier(BankIdentifierKind Kind, string Value, string SearchKey)
{
    /// <summary>The field errors name.</summary>
    public const string Field = "identifier";

    public const int MaxLength = BuildingParty.LegalNameMaxLength;

    /// <summary>False when the check digits of a card or an IBAN are wrong: a warning, not an error (R-0020
    /// FR-3).</summary>
    public bool HasValidCheckDigits => Kind switch
    {
        BankIdentifierKind.Iban => BankNumbers.HasValidCheckDigits(BankNumberKind.Iban, Value),
        BankIdentifierKind.Card => BankNumbers.HasValidCheckDigits(BankNumberKind.Card, Value),
        _ => true,
    };

    /// <summary>Normalises what the manager typed or the bank wrote (R-0020 FR-2) and finds out its kind: an IBAN, 16
    /// digits are a card, other digits an account, and text with letters a name.</summary>
    public static Result<CheckedBankIdentifier> Read(string? text)
    {
        // Direction marks come along when numbers are copied from right-to-left text; half-spaces are spelling.
        var visible = new string([.. (text ?? "").Where(c => c == PersianText.HalfSpace[0] || char.GetUnicodeCategory(c) != UnicodeCategory.Format)]);
        var clean = string.Join(' ', (PersianText.Clean(visible) ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.', ' ');
        if (clean.Length == 0)
        {
            return new DomainError(TextRules.Required, Field);
        }

        if (BankNumbers.Normalize(BankNumberKind.Iban, clean) is { } iban)
        {
            return new CheckedBankIdentifier(BankIdentifierKind.Iban, iban, iban);
        }

        if (BankNumbers.Normalize(BankNumberKind.Card, clean) is { } card)
        {
            return new CheckedBankIdentifier(BankIdentifierKind.Card, card, card);
        }

        if (BankNumbers.Normalize(BankNumberKind.Account, clean) is { } account)
        {
            return new CheckedBankIdentifier(BankIdentifierKind.Account, account, account);
        }

        var key = PersianText.SearchKey(clean);
        if (!key.Any(char.IsLetter) || IsBrokenIban(key))
        {
            return new DomainError(TextRules.InvalidFormat, Field);
        }

        return clean.Length > MaxLength
            ? new DomainError(TextRules.TooLong, Field)
            : new CheckedBankIdentifier(BankIdentifierKind.NameAlias, clean, key);
    }

    /// <summary>"IR" and digits, but not 24 of them: a mistyped IBAN, not a name.</summary>
    private static bool IsBrokenIban(string key) =>
        key.StartsWith("ir", StringComparison.Ordinal) && key.Length > 2 && key.Skip(2).All(c => char.IsAsciiDigit(c) || c == '-');
}

/// <summary>
/// A card, account, IBAN or name by which bank transactions of a person or company are recognised (R-0020). It belongs
/// to one record of the building (FR-4). The building never pays to it: that takes a <see cref="PaymentDetail"/>, whose
/// changes need a second factor.
/// </summary>
public sealed class PartyBankIdentifier : TrackedEntity, ITenantOwned
{
    private PartyBankIdentifier()
    {
        Value = "";
        SearchKey = "";
    }

    /// <inheritdoc/>
    public long TenantId { get; private set; }

    public long PartyId { get; private set; }

    public BankIdentifierKind Kind { get; private set; }

    /// <summary>The normalised number, or the name as the bank writes it.</summary>
    public string Value { get; private set; }

    /// <summary>What transactions are compared with; unique in the building.</summary>
    public string SearchKey { get; private set; }

    /// <summary>What those who may not see the whole identifier get (FR-9).</summary>
    public string Last4 => Mask(Kind, Value);

    public static PartyBankIdentifier Of(long partyId, CheckedBankIdentifier identifier)
    {
        var created = new PartyBankIdentifier { PartyId = partyId };
        created.Change(identifier);
        return created;
    }

    public void Change(CheckedBankIdentifier identifier)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        Kind = identifier.Kind;
        Value = identifier.Value;
        SearchKey = identifier.SearchKey;
    }

    public void MoveToParty(long partyId) => PartyId = partyId;

    /// <summary>The last four characters; of a short name at most half of it, or nothing would be hidden.</summary>
    public static string Mask(BankIdentifierKind kind, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return kind == BankIdentifierKind.NameAlias ? value[^Math.Min(4, value.Length / 2)..] : BankNumbers.Last4(value);
    }
}
