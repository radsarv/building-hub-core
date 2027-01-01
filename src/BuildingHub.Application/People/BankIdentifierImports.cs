using System.Globalization;
using System.Resources;
using BuildingHub.Application.Access;
using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.People;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;
using BankIdentifierKind = BuildingHub.Contracts.People.BankIdentifierKind;

namespace BuildingHub.Application.People;

/// <summary>
/// Imports bank identifiers from an Excel sheet (R-0020 FR-7, FR-8). The manager gets a file with the names and codes of
/// everyone in the building, fills in the numbers and has it checked. Nothing is kept between the check and the import:
/// the same file is sent again, checked again, and saved when it has no error. People who are not in the building are
/// errors, never new records.
/// </summary>
public sealed class BankIdentifierImports(
    IAppDb db,
    AuditLog audit,
    BankIdentifierOwners owners,
    ISpreadsheets spreadsheets,
    IUserAccounts users,
    IRequestContext request)
{
    public const string Sheet = "PersonBankIdentifiers";

    /// <summary>Rows with content, the header and people without a number included.</summary>
    public const int MaxRows = 10_000;

    /// <summary>The digits of a quantity that Excel keeps.</summary>
    private const int SheetNumberDigits = 15;

    /// <summary>How much of a cell an answer repeats.</summary>
    private const int ShownLength = 200;

    private static readonly CultureInfo Persian = CultureInfo.GetCultureInfo("fa");

    /// <summary>The headers of the columns in Persian and English; a file in either language is read.</summary>
    private static readonly ResourceManager Headers = new("BuildingHub.Application.People.BankIdentifierSheet", typeof(BankIdentifierImports).Assembly);

    /// <summary>The file to fill in, in <paramref name="language"/> or else the user's.</summary>
    public async Task<Result<byte[]>> TemplateAsync(string? language, CancellationToken cancellationToken)
    {
        if (language is not (null or "fa" or "en"))
        {
            return new DomainError(TextRules.InvalidFormat, "language");
        }

        var account = language is null && request.UserId is { } userId ? await users.FindAsync(userId, cancellationToken) : null;
        var persian = (language ?? account?.Language) != "en";
        var people = await db.Parties.AsNoTracking().OrderBy(p => p.DisplayName).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.DisplayName })
            .ToListAsync(cancellationToken);
        return spreadsheets.Write(
            Sheet,
            persian,
            [Header("Code", persian), Header("Person", persian), Header("Identifier", persian)],
            [.. people.Select(p => (IReadOnlyList<string>)[p.Id.ToString(CultureInfo.InvariantCulture), p.DisplayName, ""])]);
    }

    /// <summary>Says what the file holds and what is wrong with it. Nothing is saved.</summary>
    public async Task<Result<BankIdentifierImport>> CheckAsync(byte[] file, CancellationToken cancellationToken)
    {
        var read = Read(file);
        return read.IsSuccess
            ? Describe(await CheckAsync(read.Value, cancellationToken), saved: false)
            : Result.Failure<BankIdentifierImport>(read.Errors);
    }

    /// <summary>Checks the file and saves its identifiers, all or none.</summary>
    public async Task<Result<BankIdentifierImport>> SaveAsync(byte[] file, CancellationToken cancellationToken)
    {
        var read = Read(file);
        if (!read.IsSuccess)
        {
            return Result.Failure<BankIdentifierImport>(read.Errors);
        }

        try
        {
            return await db.InTransactionAsync<BankIdentifierImport>(
                async token =>
                {
                    var rows = await CheckAsync(read.Value, token);
                    if (rows.Exists(r => r.HasErrors))
                    {
                        return new DomainError(ImportErrors.HasErrors);
                    }

                    var kept = rows.Where(r => r.IsKept).ToList();
                    if (kept.Count > 0)
                    {
                        db.PartyBankIdentifiers.AddRange(kept.Select(r => PartyBankIdentifier.Of(r.Party!.Id, r.Identifier!)));
                        audit.Record("bank_identifiers.imported", nameof(PartyBankIdentifier), null, new
                        {
                            Identifiers = kept.Count,
                            PartyIds = kept.Select(r => r.Party!.Id).Distinct().Order().ToList(),
                        });
                        await db.SaveAsync(token);
                    }

                    return Describe(rows, saved: true);
                },
                cancellationToken);
        }
        catch (DbUpdateException e) when (db.IsUniqueViolation(e, BankIdentifiers.SearchKeyIndex) || db.IsReferenceViolation(e))
        {
            // An identifier was added, or a person merged away, at the same moment.
            return new DomainError(ErrorCodes.Conflict);
        }
    }

    /// <summary>The rows of the sheet that have an identifier; the others are people whose number nobody filled
    /// in.</summary>
    private Result<List<ImportedRow>> Read(byte[] file)
    {
        var sheet = spreadsheets.Read(file, Sheet, MaxRows);
        if (!sheet.IsSuccess)
        {
            return Result.Failure<List<ImportedRow>>(sheet.Errors);
        }

        var header = sheet.Value.Count > 0 ? sheet.Value[0] : new SheetRow(1, []);
        var (code, person, identifier) = (Column(header, "Code"), Column(header, "Person"), Column(header, "Identifier"));
        if (identifier < 0 || (code < 0 && person < 0))
        {
            return new DomainError(ImportErrors.SheetMissing);
        }

        return sheet.Value.Skip(1)
            .Where(r => r[identifier].Kind == SheetCellKind.Other || !string.IsNullOrWhiteSpace(r[identifier].Text))
            .Select(r => new ImportedRow(r.Number, r[code].Text.Trim(), r[person].Text.Trim(), r[identifier]))
            .ToList();
    }

    private async Task<List<ImportedRow>> CheckAsync(List<ImportedRow> read, CancellationToken cancellationToken)
    {
        // A transaction that is repeated checks the same rows again.
        var rows = read.ConvertAll(r => new ImportedRow(r.Number, r.Code, r.Name, r.Cell));
        var people = await db.Parties.AsNoTracking()
            .Select(p => new ImportedPerson(p.Id, p.DisplayName, p.SearchName))
            .ToListAsync(cancellationToken);
        var byId = people.ToDictionary(p => p.Id);
        var byName = people.ToLookup(p => p.SearchName, StringComparer.Ordinal);
        foreach (var row in rows)
        {
            FindPerson(row, byId, byName);
            ReadIdentifier(row);
        }

        foreach (var same in rows.Where(r => r.Identifier is not null && r.PersonKey is not null).GroupBy(r => r.Identifier!.SearchKey, StringComparer.Ordinal))
        {
            CompareRows([.. same]);
        }

        var kept = rows.Where(r => r.IsKept).ToList();
        var known = await owners.FindAsync(kept.Select(r => r.Identifier!.SearchKey), cancellationToken);
        foreach (var row in kept)
        {
            CompareWithBuilding(row, known[row.Identifier!.SearchKey]);
        }

        return rows;
    }

    /// <summary>The code decides when there is one, and the name has to agree with it. Names are compared whatever their
    /// letter forms and spacing (FR-8).</summary>
    private static void FindPerson(ImportedRow row, Dictionary<long, ImportedPerson> byId, ILookup<string, ImportedPerson> byName)
    {
        var name = PersianText.SearchKey(row.Name);
        if (row.Code.Length > 0)
        {
            row.PersonKey = "code:" + row.Code;
            if (!long.TryParse(PersianText.Clean(row.Code), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || !byId.TryGetValue(id, out var coded))
            {
                row.Error(ImportErrors.PersonUnknown);
                return;
            }

            if (name.Length > 0 && name != coded.SearchName)
            {
                row.Error(ImportErrors.PersonMismatch, otherName: coded.DisplayName);
                return;
            }

            row.Party = coded;
        }
        else if (name.Length == 0)
        {
            row.Error(PeopleErrors.Required);
            return;
        }
        else
        {
            row.PersonKey = "name:" + name;
            var named = byName[name].Take(2).ToList();
            if (named.Count != 1)
            {
                row.Error(named.Count == 0 ? ImportErrors.PersonUnknown : ImportErrors.PersonAmbiguous);
                return;
            }

            row.Party = named[0];
        }

        row.PersonKey = "id:" + row.Party.Id.ToString(CultureInfo.InvariantCulture);
        if (row.Name.Length > 0 && row.Name != row.Party.DisplayName)
        {
            row.Warn(ImportWarnings.NameSpelling);
        }
    }

    private static void ReadIdentifier(ImportedRow row)
    {
        if (row.Cell.Kind == SheetCellKind.Other)
        {
            row.Error(TextRules.InvalidFormat);
            return;
        }

        if (row.Cell.Kind == SheetCellKind.Number && row.Cell.Text.Count(char.IsAsciiDigit) > SheetNumberDigits)
        {
            row.Error(ImportErrors.DigitsLost);
            return;
        }

        var identifier = CheckedBankIdentifier.Read(row.Cell.Text);
        if (!identifier.IsSuccess)
        {
            row.Error(identifier.Errors[0].Code);
            return;
        }

        row.Identifier = identifier.Value;
        if (row.Cell.Kind == SheetCellKind.Number)
        {
            row.Warn(ImportWarnings.NumberCell);
        }

        if (!identifier.Value.HasValidCheckDigits)
        {
            row.Warn(ImportWarnings.CheckDigitsWrong);
        }
    }

    /// <summary>Rows with one identifier: of one person, all but the first are dropped; of several, all are errors, so that
    /// the manager decides (AC-4b).</summary>
    private static void CompareRows(List<ImportedRow> same)
    {
        var first = same[0];
        var other = same.Find(r => r.PersonKey != first.PersonKey);
        foreach (var row in same)
        {
            if (other is not null)
            {
                var against = row.PersonKey == first.PersonKey ? other : first;
                row.Error(ImportErrors.IdentifierConflict, against.Number, against.ShownName);
            }
            else if (row != first)
            {
                row.Drop(ImportWarnings.DuplicateRow, first.Number);
            }
        }
    }

    private static void CompareWithBuilding(ImportedRow row, IEnumerable<BankIdentifierOwner> known)
    {
        var all = known.ToList();
        if (all.Exists(o => o.PartyId == row.Party!.Id))
        {
            row.Drop(ImportWarnings.AlreadySaved);
        }
        else if (all.Find(o => o.Source == BankIdentifierSource.Identifier) is { } owner)
        {
            row.Error(PeopleErrors.IdentifierTaken, otherName: owner.DisplayName);
        }
        else if (all.Count > 0)
        {
            row.Warn(ImportWarnings.OthersPaymentDetail, otherName: all[0].DisplayName);
        }
    }

    private static BankIdentifierImport Describe(List<ImportedRow> rows, bool saved)
    {
        var kept = rows.Where(r => r.IsKept).ToList();
        var errors = rows.Count(r => r.HasErrors);
        var fine = rows.Count(r => r.Findings.Count == 0);
        return new BankIdentifierImport(
            saved,
            rows.Count,
            fine,
            rows.Count - fine - errors,
            errors,
            kept.Count,
            kept.Select(r => r.Party!.Id).Distinct().Count(),
            [.. rows.Where(r => r.Findings.Count > 0).Select(r => new BankIdentifierImportRow(
                r.Number,
                Shown(r.ShownName),
                Shown(r.Cell.Text),
                (BankIdentifierKind?)r.Identifier?.Kind,
                r.Party?.Id,
                r.Party?.DisplayName,
                r.Findings))]);
    }

    private static string? Shown(string text) => text.Length == 0 ? null : text[..Math.Min(text.Length, ShownLength)];

    private static int Column(SheetRow header, string name)
    {
        var names = new[] { PersianText.SearchKey(Header(name, persian: true)), PersianText.SearchKey(Header(name, persian: false)) };
        return header.Cells.Select(c => PersianText.SearchKey(c.Text)).ToList().FindIndex(names.Contains);
    }

    private static string Header(string name, bool persian) =>
        Headers.GetString(name, persian ? Persian : CultureInfo.InvariantCulture) ?? throw new InvalidOperationException($"The header {name} is missing.");

    private sealed record ImportedPerson(long Id, string DisplayName, string SearchName);

    /// <summary>A row of the file and what was found about it.</summary>
    private sealed class ImportedRow(int number, string code, string name, SheetCell cell)
    {
        private bool _dropped;

        public int Number => number;

        public string Code => code;

        public string Name => name;

        public SheetCell Cell => cell;

        /// <summary>The name of the row, or its code where it has no name.</summary>
        public string ShownName => name.Length > 0 ? name : code;

        public ImportedPerson? Party { get; set; }

        /// <summary>Tells people apart, also those who are not in the building; null when the row names nobody.</summary>
        public string? PersonKey { get; set; }

        public CheckedBankIdentifier? Identifier { get; set; }

        public List<ImportFinding> Findings { get; } = [];

        public bool HasErrors => Findings.Exists(f => f.IsError);

        /// <summary>Whether the row's identifier is saved.</summary>
        public bool IsKept => !_dropped && !HasErrors;

        public void Error(string code, int? otherRow = null, string? otherName = null) => Findings.Add(new ImportFinding(code, true, otherRow, otherName));

        public void Warn(string code, string? otherName = null) => Findings.Add(new ImportFinding(code, false, null, otherName));

        /// <summary>A warning about a row that adds nothing.</summary>
        public void Drop(string code, int? otherRow = null)
        {
            _dropped = true;
            Findings.Add(new ImportFinding(code, false, otherRow));
        }
    }
}
