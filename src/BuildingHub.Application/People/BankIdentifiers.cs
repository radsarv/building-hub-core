using BuildingHub.Application.Audit;
using BuildingHub.Application.Common;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.People;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.Common;
using BuildingHub.Domain.People;
using Microsoft.EntityFrameworkCore;
using BankIdentifierKind = BuildingHub.Contracts.People.BankIdentifierKind;

namespace BuildingHub.Application.People;

/// <summary>
/// The cards, accounts, IBANs and names by which bank transactions of a person or company are recognised (R-0020 FR-1 to
/// FR-4, FR-9). The endpoints allow changes to the active manager only. They need no second factor, because the building
/// never pays to these numbers. Every change is audited with the identifier masked.
/// </summary>
public sealed class BankIdentifiers(IAppDb db, AuditLog audit, Parties parties, PaymentDetails payments, BankIdentifierOwners owners, IRequestContext request)
{
    public const string SearchKeyIndex = "IX_PartyBankIdentifier_SearchKey";

    /// <summary>A person's identifiers, and after them the payment details that recognise them too. Whoever may see the
    /// person may ask; whole values are for the active manager and the auditor (FR-9).</summary>
    public async Task<Result<IReadOnlyList<BankIdentifierItem>>> ListAsync(long partyId, CancellationToken cancellationToken)
    {
        var party = await parties.GetAsync(partyId, cancellationToken);
        return party.IsSuccess
            ? Result.Success(await DescribeAsync(partyId, cancellationToken))
            : Result.Failure<IReadOnlyList<BankIdentifierItem>>(party.Errors);
    }

    /// <summary>What an identifier is and whose, before it is added. Nothing is saved.</summary>
    public async Task<Result<BankIdentifierLookupResponse>> LookUpAsync(BankIdentifierLookupRequest input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var read = CheckedBankIdentifier.Read(input.Identifier);
        if (!read.IsSuccess)
        {
            return Result.Failure<BankIdentifierLookupResponse>(read.Errors);
        }

        var identifier = read.Value;
        var found = await owners.FindAsync([identifier.SearchKey], cancellationToken);
        return new BankIdentifierLookupResponse(
            (BankIdentifierKind)identifier.Kind,
            identifier.Value,
            !identifier.HasValidCheckDigits,
            [.. found[identifier.SearchKey]]);
    }

    public Task<Result<IReadOnlyList<BankIdentifierItem>>> AddAsync(long partyId, AddBankIdentifierRequest input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return SaveAsync(
            partyId,
            input.Identifier,
            async (identifier, token) =>
            {
                var known = await db.PartyBankIdentifiers.SingleOrDefaultAsync(i => i.SearchKey == identifier.SearchKey, token);
                if (known is null)
                {
                    var added = PartyBankIdentifier.Of(partyId, identifier);
                    db.PartyBankIdentifiers.Add(added);
                    await db.SaveAsync(token);
                    Record("added", added, new { PartyId = partyId, To = Mask(added) });
                    return null;
                }

                if (known.PartyId == partyId)
                {
                    return new DomainError(PeopleErrors.Duplicate, CheckedBankIdentifier.Field);
                }

                if (!input.MoveHere)
                {
                    return new DomainError(PeopleErrors.IdentifierTaken);
                }

                Move(known, partyId);
                return null;
            },
            cancellationToken);
    }

    public Task<Result<IReadOnlyList<BankIdentifierItem>>> UpdateAsync(long partyId, long id, UpdateBankIdentifierRequest input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return SaveAsync(
            partyId,
            input.Identifier,
            async (identifier, token) =>
            {
                if (await FindAsync(partyId, id, token) is not { } changed)
                {
                    return PeopleResults.NotFound;
                }

                if (await db.PartyBankIdentifiers.AsNoTracking().SingleOrDefaultAsync(i => i.SearchKey == identifier.SearchKey && i.Id != id, token) is { } other)
                {
                    return other.PartyId == partyId
                        ? new DomainError(PeopleErrors.Duplicate, CheckedBankIdentifier.Field)
                        : new DomainError(PeopleErrors.IdentifierTaken);
                }

                if (changed.Value != identifier.Value)
                {
                    var before = Mask(changed);
                    changed.Change(identifier);
                    Record("changed", changed, new { PartyId = partyId, From = before, To = Mask(changed) });
                }

                return null;
            },
            cancellationToken);
    }

    /// <summary>Gives an identifier to another person (FR-4); answers what the first one keeps.</summary>
    public Task<Result<IReadOnlyList<BankIdentifierItem>>> MoveAsync(long partyId, long id, MoveBankIdentifierRequest input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ChangeAsync(
            partyId,
            async token =>
            {
                if (await FindAsync(partyId, id, token) is not { } moved)
                {
                    return PeopleResults.NotFound;
                }

                if (input.ToPartyId == partyId || !await db.Parties.AnyAsync(p => p.Id == input.ToPartyId, token))
                {
                    return new DomainError(PeopleErrors.UnknownReference, "toPartyId");
                }

                Move(moved, input.ToPartyId);
                return null;
            },
            cancellationToken);
    }

    public Task<Result<IReadOnlyList<BankIdentifierItem>>> DeleteAsync(long partyId, long id, CancellationToken cancellationToken) =>
        ChangeAsync(
            partyId,
            async token =>
            {
                if (await FindAsync(partyId, id, token) is not { } deleted)
                {
                    return PeopleResults.NotFound;
                }

                db.PartyBankIdentifiers.Remove(deleted);
                Record("deleted", deleted, new { PartyId = partyId, From = Mask(deleted) });
                return null;
            },
            cancellationToken);

    /// <summary>Reads the text, refuses what is the person's payment detail already, and saves.</summary>
    private async Task<Result<IReadOnlyList<BankIdentifierItem>>> SaveAsync(
        long partyId,
        string? text,
        Func<CheckedBankIdentifier, CancellationToken, Task<DomainError?>> save,
        CancellationToken cancellationToken)
    {
        var read = CheckedBankIdentifier.Read(text);
        if (!read.IsSuccess)
        {
            return Result.Failure<IReadOnlyList<BankIdentifierItem>>(read.Errors);
        }

        var identifier = read.Value;
        return await ChangeAsync(
            partyId,
            async token => await db.PaymentDetails.AnyAsync(d => d.PartyId == partyId && d.Value == identifier.SearchKey, token)
                ? new DomainError(PeopleErrors.Duplicate, CheckedBankIdentifier.Field)
                : await save(identifier, token),
            cancellationToken);
    }

    private async Task<Result<IReadOnlyList<BankIdentifierItem>>> ChangeAsync(
        long partyId,
        Func<CancellationToken, Task<DomainError?>> change,
        CancellationToken cancellationToken)
    {
        try
        {
            return await db.InTransactionAsync(
                async token =>
                {
                    if (!await db.Parties.AnyAsync(p => p.Id == partyId, token))
                    {
                        return PeopleResults.NotFound;
                    }

                    if (await change(token) is { } error)
                    {
                        return error;
                    }

                    await db.SaveAsync(token);
                    return Result.Success(await DescribeAsync(partyId, token));
                },
                cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new DomainError(ErrorCodes.Conflict);
        }
        catch (DbUpdateException e) when (db.IsUniqueViolation(e, SearchKeyIndex))
        {
            // Someone else saved it at the same moment.
            return new DomainError(PeopleErrors.IdentifierTaken);
        }
    }

    private Task<PartyBankIdentifier?> FindAsync(long partyId, long id, CancellationToken cancellationToken) =>
        db.PartyBankIdentifiers.SingleOrDefaultAsync(i => i.Id == id && i.PartyId == partyId, cancellationToken);

    private void Move(PartyBankIdentifier identifier, long toPartyId)
    {
        var from = identifier.PartyId;
        identifier.MoveToParty(toPartyId);
        Record("moved", identifier, new { FromPartyId = from, PartyId = toPartyId, To = Mask(identifier) });
    }

    private async Task<IReadOnlyList<BankIdentifierItem>> DescribeAsync(long partyId, CancellationToken cancellationToken)
    {
        var whole = payments.SeesNumbers;
        var identifiers = await db.PartyBankIdentifiers.AsNoTracking().Where(i => i.PartyId == partyId).OrderBy(i => i.Id).ToListAsync(cancellationToken);
        var known = identifiers.Select(i => i.SearchKey).ToHashSet(StringComparer.Ordinal);
        var details = await db.PaymentDetails.AsNoTracking().Where(d => d.PartyId == partyId).OrderBy(d => d.Id).ToListAsync(cancellationToken);
        var last = await LastTransactionsAsync([.. known.Union(details.Select(d => d.Value))], cancellationToken);
        return
        [
            .. identifiers.Select(i => new BankIdentifierItem(
                i.Id,
                BankIdentifierSource.Identifier,
                (BankIdentifierKind)i.Kind,
                whole ? i.Value : null,
                i.Last4,
                whole && !new CheckedBankIdentifier(i.Kind, i.Value, i.SearchKey).HasValidCheckDigits,
                last.TryGetValue(i.SearchKey, out var on) ? on : null)),
            .. details.Where(d => !known.Contains(d.Value)).Select(d => new BankIdentifierItem(
                null,
                BankIdentifierSource.PaymentDetail,
                Enum.Parse<BankIdentifierKind>(d.Kind.ToString()),
                whole ? d.Value : null,
                d.Last4,
                whole && !BankNumbers.HasValidCheckDigits(d.Kind, d.Value),
                last.TryGetValue(d.Value, out var on) ? on : null)),
        ];
    }

    /// <summary>The day of the last bank transaction of each number or name. Only the active manager gets it: transactions that are
    /// not reviewed are shown to nobody else (R-0029 FR-9).</summary>
    private async Task<Dictionary<string, DateOnly>> LastTransactionsAsync(List<string> keys, CancellationToken cancellationToken) =>
        request.Roles.Contains(Role.Manager)
            ? await db.BankTransactions.AsNoTracking()
                .Where(t => t.CounterpartyKey != null && keys.Contains(t.CounterpartyKey))
                .GroupBy(t => t.CounterpartyKey!)
                .Select(g => new { g.Key, On = g.Max(t => t.Date) })
                .ToDictionaryAsync(g => g.Key, g => g.On, StringComparer.Ordinal, cancellationToken)
            : [];

    private void Record(string action, PartyBankIdentifier identifier, object changes) =>
        audit.Record("bank_identifiers." + action, nameof(PartyBankIdentifier), identifier.Id, changes);

    private static object Mask(PartyBankIdentifier identifier) => new { Kind = identifier.Kind.ToString(), identifier.Last4 };
}
