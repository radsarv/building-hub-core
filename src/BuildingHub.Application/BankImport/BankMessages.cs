using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.BankImport;
using BuildingHub.Contracts.Errors;
using BuildingHub.Domain.BankImport;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.Payments;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;
using BankDirection = BuildingHub.Domain.BankImport.BankDirection;
using BankTransactionSource = BuildingHub.Domain.BankImport.BankTransactionSource;

namespace BuildingHub.Application.BankImport;

/// <summary>Messages of the bank that people paste. The manager's become transactions of the account (R-0013 FR-1, FR-4, FR-7):
/// they are checked first, and the same text is sent again to save, because nothing is kept in between. A payer's receipt
/// only fills in the claim form (R-0010 FR-9).</summary>
public sealed class BankMessages(IAppDb db, AuditLog audit, BankImportAccounts accounts, TreasuryPosting treasury, IEnumerable<IBankTemplate> templates)
{
    /// <summary>More than a hundred messages.</summary>
    public const int MaxLength = 20_000;

    /// <summary>How much of an unread piece an answer repeats.</summary>
    private const int ShownLength = 100;

    public Task<Result<BankMessagesResponse>> CheckAsync(BankMessagesRequest input, CancellationToken cancellationToken) => ReadAsync(input, save: false, cancellationToken);

    public async Task<Result<BankMessagesResponse>> SaveAsync(BankMessagesRequest input, CancellationToken cancellationToken)
    {
        try
        {
            return await db.InTransactionAsync(
                async token =>
                {
                    // Two at once would both find a message new.
                    await treasury.LockLimitsAsync(token);
                    return await ReadAsync(input, save: true, token);
                },
                cancellationToken);
        }
        catch (DbUpdateException e) when (db.IsUniqueViolation(e, BankImportAccounts.SameTransactionIndex))
        {
            return new DomainError(ErrorCodes.Conflict);
        }
    }

    /// <summary>Reads the receipt of a payment, a message of the payer's bank, whichever that is. Nothing is saved.</summary>
    public Result<ReadReceiptResponse> ReadReceipt(ReadReceiptRequest input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new List<DomainError>();
        var text = TextRules.RequiredText(input.Text, PaymentClaim.ReceiptTextMaxLength, "text", errors);
        if (errors.Count > 0)
        {
            return Result.Failure<ReadReceiptResponse>(errors);
        }

        // The payer's own message is of a withdrawal; a deposit is what the manager's bank wrote.
        var read = templates.SelectMany(t => t.ReadMessages(text)).Where(m => m.Movement is not null).ToList();
        var receipt = read.Find(m => m.Movement!.Value.Direction == BankDirection.Withdrawal) ?? read.FirstOrDefault();
        return receipt is { Movement: { } movement }
            ? new ReadReceiptResponse(movement.Date, movement.Amount.Rials, (Contracts.BankImport.BankDirection)movement.Direction, receipt.Reference)
            : new DomainError(BankImportErrors.MessageUnreadable);
    }

    private async Task<Result<BankMessagesResponse>> ReadAsync(BankMessagesRequest input, bool save, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var errors = new List<DomainError>();
        var text = TextRules.RequiredText(input.Text, MaxLength, "text", errors);
        if (errors.Count > 0)
        {
            return Result.Failure<BankMessagesResponse>(errors);
        }

        var found = await accounts.RequireAsync(readable: true, cancellationToken);
        if (!found.IsSuccess)
        {
            return Result.Failure<BankMessagesResponse>(found.Errors);
        }

        var account = found.Value;
        var today = await treasury.TodayAsync(cancellationToken);
        var known = await accounts.KnownAsync(account.Account.Id, cancellationToken);
        var added = new HashSet<BankMovement>();
        var messages = account.Template!.ReadMessages(text).Select(Classify).ToList();
        if (save && added.Count > 0)
        {
            db.BankTransactions.AddRange(added.Select(m => BankTransaction.FromMessage(account.Account.Id, m)));
            audit.Record("bank_import.messages_added", nameof(BankTransaction), null, new { MoneyAccountId = account.Account.Id, Added = added.Count });
            await db.SaveAsync(cancellationToken);
        }

        var gaps = BankImportAccounts.GapsBeside(BankImportAccounts.Chain(account, known.Values, added.Select(m => (m, (int?)null))), added);
        return new BankMessagesResponse(save, account.Item, added.Count, messages, gaps);

        BankMessageItem Classify(ReadMessage message)
        {
            if (message.Movement is not { } movement || movement.Date > today)
            {
                return new BankMessageItem(BankMessageResult.Unreadable, message.Text[..Math.Min(message.Text.Length, ShownLength)]);
            }

            if (!account.Has(message.AccountNumber!))
            {
                return Item(BankMessageResult.OtherAccount, movement) with { AccountLast4 = BankNumbers.Last4(message.AccountNumber!) };
            }

            if (movement.Date < account.Account.ActiveFrom)
            {
                return Item(BankMessageResult.BeforeAccount, movement);
            }

            if (known.TryGetValue(movement, out var same))
            {
                return Item(BankMessageResult.AlreadyThere, movement) with { Source = (Contracts.BankImport.BankTransactionSource)same.Source };
            }

            return added.Add(movement)
                ? Item(BankMessageResult.New, movement)
                : Item(BankMessageResult.AlreadyThere, movement) with { Source = (Contracts.BankImport.BankTransactionSource)BankTransactionSource.Message };
        }
    }

    private static BankMessageItem Item(BankMessageResult result, BankMovement movement) => new(
        result, null, movement.Date, movement.Time, (Contracts.BankImport.BankDirection)movement.Direction, movement.Amount.Rials, movement.Balance.Rials);
}
