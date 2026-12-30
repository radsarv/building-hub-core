using BuildingHub.Domain.Common;
using BuildingHub.Domain.Ledger;
using BuildingHub.Domain.Treasury;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Integration.Tests.Ledger;

/// <summary>The journal of a large building over five years, for the timing tests.</summary>
internal static class LedgerVolume
{
    /// <summary>1401/01/01 of the official table.</summary>
    public static readonly DateOnly First1401 = new(2022, 3, 21);

    /// <summary>For each month of five years: two charges of every apartment, both paid because the seed makes no
    /// debts, and 20 expenses. The entries of the first month are copied to the others in the database, which checks every
    /// copy like any entry.</summary>
    public static Task<int> SeedAsync(AppHost host, int apartments, CancellationToken token) => host.WithDbAsync(async db =>
    {
        var accounts = await db.Accounts.AsNoTracking().ToDictionaryAsync(a => a.Code, a => a.Id, token);
        var funds = await db.Funds.AsNoTracking().ToDictionaryAsync(f => f.Code, f => f.Id, token);
        var money = await db.MoneyAccounts.AsNoTracking().ToDictionaryAsync(a => a.Kind.LedgerAccount(), a => a.Id, token);
        var years = await db.FiscalYears.AsNoTracking().OrderBy(y => y.StartDate).ToListAsync(token);
        var first = years[0].Id;
        var next = 2L; // Number 1 is the entry that opened the years.
        for (var apartment = 0; apartment < apartments; apartment++)
        {
            Add(JournalEntryKind.Charge, "1200", "4100", FundCode.ResidentOperating, 5_000_000);
            Add(JournalEntryKind.Charge, "1200", "4300", FundCode.Owner, 2_000_000);
            Add(JournalEntryKind.Payment, "1100", "1200", FundCode.ResidentOperating, 5_000_000);
            Add(JournalEntryKind.Payment, "1100", "1200", FundCode.Owner, 2_000_000);
        }

        for (var expense = 0; expense < 20; expense++)
        {
            Add(JournalEntryKind.Expense, "5200", "1100", FundCode.ResidentOperating, 1_000_000);
        }

        await db.SaveChangesAsync(token);
        var perMonth = next - 2;
        foreach (var year in years)
        {
            var isFirst = year.Id == first;
            for (var month = isFirst ? 1 : 0; month < 12; month++)
            {
                var date = year.StartDate.AddMonths(month);
                var shift = (month * perMonth) - (isFirst ? 0 : 1);
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "Ledger"."JournalEntry" ("TenantId", "FiscalYearId", "Number", "EntryDate", "Kind", "Description", "PostedAt")
                    SELECT "TenantId", {year.Id}, "Number" + {shift}, {date}, "Kind", "Description", "PostedAt"
                    FROM "Ledger"."JournalEntry" WHERE "FiscalYearId" = {first} AND "Number" BETWEEN 2 AND {perMonth + 1}
                    """, token);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO "Ledger"."JournalLine" ("TenantId", "JournalEntryId", "AccountId", "FundId", "Debit", "Credit", "MoneyAccountId")
                    SELECT l."TenantId", copy."Id", l."AccountId", l."FundId", l."Debit", l."Credit", l."MoneyAccountId"
                    FROM "Ledger"."JournalLine" l
                    JOIN "Ledger"."JournalEntry" source ON source."TenantId" = l."TenantId" AND source."Id" = l."JournalEntryId"
                    JOIN "Ledger"."JournalEntry" copy ON copy."TenantId" = l."TenantId" AND copy."FiscalYearId" = {year.Id} AND copy."Number" = source."Number" + {shift}
                    WHERE source."FiscalYearId" = {first} AND source."Number" BETWEEN 2 AND {perMonth + 1}
                    """, token);
                await transaction.CommitAsync(token);
            }

            var nextNumber = (12 * perMonth) + (isFirst ? 2 : 1);
            await db.Database.ExecuteSqlAsync($"""UPDATE "Ledger"."EntryNumberCounter" SET "NextNumber" = {nextNumber} WHERE "FiscalYearId" = {year.Id}""", token);
        }

        // PostgreSQL tidies up and gathers statistics in the background, which would fall in the middle of a measurement. SQL
        // Server gathers them when a query needs them.
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlAsync($"""VACUUM ANALYZE "Ledger"."JournalEntry", "Ledger"."JournalLine" """, token);
        }

        return await db.JournalLines.CountAsync(token);

        void Add(JournalEntryKind kind, string debit, string credit, FundCode fund, long rials) => db.JournalEntries.Add(JournalEntry.Post(
            new JournalEntryDraft(First1401, kind, "Seeded", [JournalLineDraft.Debit(debit, fund, Money.FromRials(rials)), JournalLineDraft.Credit(credit, fund, Money.FromRials(rials))]),
            first, next++, accounts, funds, money, host.Clock.GetUtcNow(), null, null));
    });
}
