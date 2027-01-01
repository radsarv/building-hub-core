using BuildingHub.Application.Common;
using BuildingHub.Domain.BankImport;
using BuildingHub.Domain.Common;

namespace BuildingHub.Application.BankImport;

/// <summary>A piece of pasted text: a message that was read, or one that was not, whose <c>Movement</c> is null.</summary>
public sealed record ReadMessage(string Text, string? AccountNumber = null, BankMovement? Movement = null, string? Reference = null);

/// <summary>A row of a statement, counted from 1 without the header. <c>Movement</c> and <c>Details</c> are null when it cannot be
/// read.</summary>
public sealed record ReadStatementRow(int Number, BankMovement? Movement = null, BankDetails? Details = null)
{
    /// <summary>Whether Excel kept the other party as a quantity and changed its last digits, so that it was left out.</summary>
    public bool CounterpartyLost { get; init; }
}

/// <summary>How one bank writes its messages and statements (R-0013 FR-11). Templates are part of the code, each with tests on
/// samples.</summary>
public interface IBankTemplate
{
    /// <summary>The bank, by its English name in the installation's list.</summary>
    string BankNameEn { get; }

    /// <summary>Every message of the text in its order, and what is left between them.</summary>
    IReadOnlyList<ReadMessage> ReadMessages(string text);

    /// <summary>Reads a statement, or says which columns it has not.</summary>
    Result<IReadOnlyList<ReadStatementRow>> ReadStatement(IReadOnlyList<SheetRow> rows);
}
