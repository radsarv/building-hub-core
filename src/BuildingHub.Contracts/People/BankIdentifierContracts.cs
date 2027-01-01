using System.Text.Json.Serialization;

namespace BuildingHub.Contracts.People;

/// <summary>What a bank statement names a person by (R-0020 FR-1): an IBAN, a card, an account number, or a name as the
/// bank writes it. The server finds it out from the text.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BankIdentifierKind>))]
public enum BankIdentifierKind
{
    Iban,
    Card,
    Account,
    NameAlias,
}

/// <summary>Where the building knows a number or name from.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<BankIdentifierSource>))]
public enum BankIdentifierSource
{
    /// <summary>A bank identifier of a person, which only recognises transactions.</summary>
    Identifier,

    /// <summary>Where the building pays a provider (R-0027 FR-4); changed there, with a second factor.</summary>
    PaymentDetail,

    /// <summary>Where the building reimburses a manager (R-0027 FR-6).</summary>
    ManagerPaymentDetail,
}

/// <summary>One of a person's bank identifiers. <c>Value</c> is for the active manager and the auditor only; others get
/// <c>Last4</c>, at most the last four characters, and no warning (FR-9). <c>Id</c> is null for a payment detail, which
/// is not changed here. <c>CheckDigitsWrong</c> is a warning (FR-3). <c>LastTransactionOn</c> is the day of the last bank
/// transaction with it, for the active manager only.</summary>
public sealed record BankIdentifierItem(
    long? Id,
    BankIdentifierSource Source,
    BankIdentifierKind Kind,
    string? Value,
    string Last4,
    bool CheckDigitsWrong,
    DateOnly? LastTransactionOn = null);

/// <summary>Adds an identifier to a person. <c>MoveHere</c> takes it from the person who has it; without it that is
/// refused (FR-4, AC-3).</summary>
public sealed record AddBankIdentifierRequest(string? Identifier, bool MoveHere = false);

public sealed record UpdateBankIdentifierRequest(string? Identifier);

public sealed record MoveBankIdentifierRequest(long ToPartyId);

public sealed record BankIdentifierLookupRequest(string? Identifier);

/// <summary>An identifier as it would be saved, and whose it is: nobody's, one person's, and with payment details
/// perhaps several people's.</summary>
public sealed record BankIdentifierLookupResponse(
    BankIdentifierKind Kind,
    string Value,
    bool CheckDigitsWrong,
    IReadOnlyList<BankIdentifierOwner> Owners);

/// <summary>Whose a number or name is; <c>PartyId</c> is null for a manager's own payment detail.</summary>
public sealed record BankIdentifierOwner(BankIdentifierSource Source, long? PartyId, string? DisplayName);

/// <summary>
/// What an Excel file of identifiers holds (FR-7, FR-8). <c>Rows</c> = <c>FineRows</c> + <c>WarningRows</c> +
/// <c>ErrorRows</c>; rows without an identifier are not counted. <c>Identifiers</c> of <c>People</c> are saved, or would
/// be once no error is left. <c>Findings</c> are the rows with an error or a warning.
/// </summary>
public sealed record BankIdentifierImport(
    bool Saved,
    int Rows,
    int FineRows,
    int WarningRows,
    int ErrorRows,
    int Identifiers,
    int People,
    IReadOnlyList<BankIdentifierImportRow> Findings);

/// <summary>A row as it is in the file, by its number in Excel, and the person it was taken for.</summary>
public sealed record BankIdentifierImportRow(
    int Row,
    string? Person,
    string? Identifier,
    BankIdentifierKind? Kind,
    long? PartyId,
    string? PartyName,
    IReadOnlyList<ImportFinding> Findings);

/// <summary>An error or a warning of a row, with the other row or the other person it is about.</summary>
public sealed record ImportFinding(string Code, bool IsError, int? OtherRow = null, string? OtherName = null);
