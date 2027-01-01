using BuildingHub.Application.Access;
using BuildingHub.Application.Common;
using BuildingHub.Contracts.People;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.People;

/// <summary>Finds whose bank numbers and names are (R-0020 FR-5), over people's bank identifiers and the payment details
/// of providers and managers (R-0027). It looks up many at once, for the rows of a statement (NFR-3). It answers with
/// names and never checks who asks: callers do.</summary>
public sealed class BankIdentifierOwners(IAppDb db, IUserAccounts users)
{
    /// <summary>Few enough for the parameters of one query on SQL Server.</summary>
    private const int BatchSize = 1000;

    /// <summary>The owners by <see cref="Domain.People.CheckedBankIdentifier.SearchKey"/>: the person it is an identifier of
    /// first, then whom the building pays there. Nobody is named twice for a key.</summary>
    public async Task<ILookup<string, BankIdentifierOwner>> FindAsync(IEnumerable<string> searchKeys, CancellationToken cancellationToken)
    {
        var found = new List<(string Key, BankIdentifierOwner Owner)>();
        foreach (var keys in searchKeys.Distinct(StringComparer.Ordinal).Chunk(BatchSize))
        {
            var identifiers = await db.PartyBankIdentifiers.AsNoTracking()
                .Where(i => keys.Contains(i.SearchKey))
                .Join(db.Parties, i => i.PartyId, p => p.Id, (i, p) => new { i.SearchKey, p.Id, p.DisplayName })
                .ToListAsync(cancellationToken);
            found.AddRange(identifiers.Select(i => (i.SearchKey, new BankIdentifierOwner(BankIdentifierSource.Identifier, i.Id, i.DisplayName))));

            var providers = await db.PaymentDetails.AsNoTracking()
                .Where(d => d.PartyId != null && keys.Contains(d.Value))
                .Join(db.Parties, d => d.PartyId, p => p.Id, (d, p) => new { d.Value, p.Id, p.DisplayName })
                .OrderBy(d => d.Id)
                .ToListAsync(cancellationToken);
            found.AddRange(providers.Select(d => (d.Value, new BankIdentifierOwner(BankIdentifierSource.PaymentDetail, d.Id, d.DisplayName))));

            var managers = await db.PaymentDetails.AsNoTracking()
                .Where(d => d.ManagementTermId != null && keys.Contains(d.Value))
                .Join(db.ManagementTerms, d => d.ManagementTermId, t => t.Id, (d, t) => new { d.Value, t.UserId })
                .Distinct()
                .ToListAsync(cancellationToken);
            if (managers.Count > 0)
            {
                var names = await users.FindManyAsync([.. managers.Select(m => m.UserId).Distinct()], cancellationToken);
                found.AddRange(managers.OrderBy(m => m.UserId).Select(m =>
                    (m.Value, new BankIdentifierOwner(BankIdentifierSource.ManagerPaymentDetail, null, names.GetValueOrDefault(m.UserId)?.DisplayName))));
            }
        }

        return found
            .DistinctBy(f => (f.Key, f.Owner.PartyId, f.Owner.PartyId is null ? f.Owner.DisplayName : null))
            .ToLookup(f => f.Key, f => f.Owner, StringComparer.Ordinal);
    }
}
