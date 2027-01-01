using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.BankImport;
using BuildingHub.Contracts.Errors;
using BuildingHub.Domain.BankImport;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.BankImport;

/// <summary>
/// Imports statement files of the bank account (R-0013 FR-3, FR-4, FR-8, FR-9). A file is checked first, and the same file is
/// sent again to save; it is never kept (R-0029 FR-9). Transactions the account has already are not added again; those
/// that came from messages get the other party and the text that only a statement tells. The last import can be taken back.
/// </summary>
public sealed class BankStatements(IAppDb db, AuditLog audit, BankImportAccounts accounts, TreasuryPosting treasury, ISpreadsheets spreadsheets)
{
    /// <summary>Rows with content, the header included.</summary>
    public const int MaxRows = 10_000;

    /// <summary>Says what the file holds. Nothing is saved.</summary>
    public async Task<Result<BankStatementResponse>> CheckAsync(byte[] file, CancellationToken cancellationToken)
    {
        var read = await ReadAsync(file, cancellationToken);
        return read.IsSuccess
            ? Describe(await CheckAsync(read.Value, cancellationToken), null, saved: false)
            : Result.Failure<BankStatementResponse>(read.Errors);
    }

    /// <summary>Checks the file and adds what is new.</summary>
    public async Task<Result<BankStatementResponse>> SaveAsync(byte[] file, CancellationToken cancellationToken)
    {
        try
        {
            return await db.InTransactionAsync<BankStatementResponse>(
                async token =>
                {
                    // Of two imports at once, the second waits and finds the transactions of the first.
                    await treasury.LockLimitsAsync(token);
                    var read = await ReadAsync(file, token);
                    if (!read.IsSuccess)
                    {
                        return Result.Failure<BankStatementResponse>(read.Errors);
                    }

                    var statement = await CheckAsync(read.Value, token);
                    return Describe(statement, await AddAsync(statement, token), saved: true);
                },
                cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new DomainError(ErrorCodes.Conflict);
        }
        catch (DbUpdateException e) when (db.IsUniqueViolation(e, BankImportAccounts.SameTransactionIndex))
        {
            return new DomainError(ErrorCodes.Conflict);
        }
    }

    /// <summary>Takes the last import back: its transactions are deleted, and those of messages lose what it told about
    /// them.</summary>
    public async Task<Result<long>> TakeBackAsync(long id, CancellationToken cancellationToken)
    {
        try
        {
            return await db.InTransactionAsync(
                async token =>
                {
                    await treasury.LockLimitsAsync(token);
                    if (await db.BankStatementImports.SingleOrDefaultAsync(i => i.Id == id, token) is not { } import)
                    {
                        return new DomainError(ErrorCodes.NotFound);
                    }

                    if (await db.BankStatementImports.AnyAsync(i => i.MoneyAccountId == import.MoneyAccountId && i.Id > id, token))
                    {
                        return new DomainError(BankImportErrors.NotLastImport);
                    }

                    foreach (var transaction in await db.BankTransactions.Where(t => t.StatementImportId == id).ToListAsync(token))
                    {
                        if (transaction.Source == Domain.BankImport.BankTransactionSource.Statement)
                        {
                            db.BankTransactions.Remove(transaction);
                        }
                        else
                        {
                            transaction.Uncomplete();
                        }
                    }

                    db.BankStatementImports.Remove(import);
                    audit.Record("bank_import.statement_taken_back", nameof(BankStatementImport), id, Counts(import));
                    await db.SaveAsync(token);
                    return Result.Success(id);
                },
                cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new DomainError(ErrorCodes.Conflict);
        }
    }

    private async Task<Result<(OpenBankAccount Account, IReadOnlyList<ReadStatementRow> Rows)>> ReadAsync(byte[] file, CancellationToken cancellationToken)
    {
        var account = await accounts.RequireAsync(readable: true, cancellationToken);
        if (!account.IsSuccess)
        {
            return Result.Failure<(OpenBankAccount, IReadOnlyList<ReadStatementRow>)>(account.Errors);
        }

        // An .xlsx workbook is a zip file, and begins like one.
        var sheet = file.AsSpan().StartsWith("PK"u8) ? spreadsheets.Read(file, null, MaxRows) : spreadsheets.ReadCsv(file, MaxRows);
        if (!sheet.IsSuccess)
        {
            return sheet.Errors[0].Code == ImportErrors.TooManyRows ? sheet.Errors[0] : new DomainError(BankImportErrors.StatementUnreadable);
        }

        var rows = account.Value.Template!.ReadStatement(sheet.Value);
        return rows.IsSuccess ? (account.Value, rows.Value) : Result.Failure<(OpenBankAccount, IReadOnlyList<ReadStatementRow>)>(rows.Errors);
    }

    private async Task<CheckedStatement> CheckAsync((OpenBankAccount Account, IReadOnlyList<ReadStatementRow> Rows) read, CancellationToken cancellationToken)
    {
        var (account, rows) = read;
        var today = await treasury.TodayAsync(cancellationToken);
        var known = await accounts.KnownAsync(account.Account.Id, cancellationToken);
        var statement = new CheckedStatement(account, rows.Count);
        foreach (var row in rows)
        {
            if (row is not { Movement: { } movement, Details: { } details })
            {
                statement.Findings.Add(new BankStatementFinding(row.Number, BankImportErrors.RowUnreadable, IsError: true));
                continue;
            }

            if (movement.Date > today)
            {
                statement.Findings.Add(new BankStatementFinding(row.Number, PeopleErrors.OutOfRange, IsError: true));
                continue;
            }

            statement.Days.Add(movement.Date);
            if (movement.Date < account.Account.ActiveFrom)
            {
                statement.BeforeAccount++;
                continue;
            }

            if (row.CounterpartyLost)
            {
                statement.Findings.Add(new BankStatementFinding(row.Number, ImportErrors.DigitsLost, IsError: false));
            }

            if (!statement.RowOf.TryAdd(movement, row.Number))
            {
                statement.AlreadyThere++;
            }
            else if (known.TryGetValue(movement, out var same))
            {
                statement.AlreadyThere++;
                if (same.IsBare && !details.IsEmpty)
                {
                    statement.Completed.Add(movement, details);
                }
            }
            else
            {
                statement.New.Add(movement, details);
            }
        }

        var chain = BankImportAccounts.Chain(account, known.Values, statement.New.Select(n => (n.Key, (int?)n.Value.Second)));
        statement.Gaps.AddRange(chain.Gaps
            .Where(g => statement.RowOf.ContainsKey(g.Later) || (g.Earlier is { } earlier && statement.RowOf.ContainsKey(earlier)))
            .Select(g => BankImportAccounts.Item(g, statement.RowOf.TryGetValue(g.Later, out var row) ? row : null)));

        // The file names no account. One whose first transaction does not follow, and that has nothing in common with what is
        // there, may be another account's.
        if (statement.New.Count > 0 && statement.AlreadyThere == 0)
        {
            var first = chain.Movements.First(statement.RowOf.ContainsKey);
            statement.MayBeOtherAccount = chain.Gaps.Any(g => g.Later == first);
        }

        return statement;
    }

    /// <summary>Saves the new and the completed transactions; null when there are none.</summary>
    private async Task<long?> AddAsync(CheckedStatement statement, CancellationToken token)
    {
        if (statement.New.Count + statement.Completed.Count == 0)
        {
            return null;
        }

        var accountId = statement.Account.Account.Id;
        var import = BankStatementImport.Of(
            accountId, statement.RowOf.Keys.Min(m => m.Date), statement.RowOf.Keys.Max(m => m.Date), statement.New.Count, statement.Completed.Count);
        db.BankStatementImports.Add(import);
        await db.SaveAsync(token);

        db.BankTransactions.AddRange(statement.New.Select(n => BankTransaction.FromStatement(accountId, n.Key, n.Value, import.Id)));
        if (statement.Completed.Count > 0)
        {
            var bare = await db.BankTransactions
                .Where(t => t.MoneyAccountId == accountId && t.Description == null && t.Counterparty == null && t.SerialNumber == null && t.DepositId == null)
                .ToListAsync(token);
            foreach (var transaction in bare)
            {
                if (statement.Completed.TryGetValue(transaction.Movement, out var details))
                {
                    transaction.Complete(details, import.Id);
                }
            }
        }

        audit.Record("bank_import.statement_imported", nameof(BankStatementImport), import.Id, Counts(import));
        await db.SaveAsync(token);
        return import.Id;
    }

    private static object Counts(BankStatementImport import) => new { import.MoneyAccountId, import.FirstDate, import.LastDate, import.Added, import.Completed };

    private static BankStatementResponse Describe(CheckedStatement statement, long? importId, bool saved) => new(
        saved,
        importId,
        statement.Account.Item,
        statement.Days.Count > 0 ? statement.Days.Min : null,
        statement.Days.Count > 0 ? statement.Days.Max : null,
        statement.Rows,
        statement.New.Count,
        statement.AlreadyThere,
        statement.Completed.Count,
        statement.BeforeAccount,
        statement.MayBeOtherAccount,
        statement.Gaps,
        statement.Findings);

    /// <summary>A file and what was found out about its rows.</summary>
    private sealed class CheckedStatement(OpenBankAccount account, int rows)
    {
        public OpenBankAccount Account => account;

        public int Rows => rows;

        /// <summary>The days of every row that was read.</summary>
        public SortedSet<DateOnly> Days { get; } = [];

        /// <summary>The first row of each movement since the account is used.</summary>
        public Dictionary<BankMovement, int> RowOf { get; } = [];

        public Dictionary<BankMovement, BankDetails> New { get; } = [];

        /// <summary>What the file tells about transactions that had no text.</summary>
        public Dictionary<BankMovement, BankDetails> Completed { get; } = [];

        public int AlreadyThere { get; set; }

        public int BeforeAccount { get; set; }

        public bool MayBeOtherAccount { get; set; }

        public List<BankGapItem> Gaps { get; } = [];

        public List<BankStatementFinding> Findings { get; } = [];
    }
}
