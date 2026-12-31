using System.Globalization;
using BuildingHub.Application.Access;
using BuildingHub.Application.Charges;
using BuildingHub.Application.Common;
using BuildingHub.Application.Messaging;
using BuildingHub.Application.Payments;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Charges;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Statements;

/// <summary>The statement of a tenure (R-0014 FR-1): what it owes today and why, its credit and its latest payments. It is
/// worked out when it is asked for and not stored.</summary>
public sealed class TenureStatements(
    IAppDb db, DataScopes scopes, TenureDebts debts, ChargeLines charges, TreasuryPosting treasury, ITenantContext tenant, ISiteLinks site)
{
    public const int PaymentsShown = 5;

    /// <summary>The statement of any tenure for whoever reads everything, and of their own ones, ended ones included, for owners
    /// and residents (FR-5). It is about today, so a past manager gets none; what does not exist and what is not theirs look the
    /// same.</summary>
    public async Task<Result<TenureStatement>> GetAsync(long tenureId, CancellationToken cancellationToken) =>
        (await scopes.GetAsync(cancellationToken)).All || (await scopes.OwnTenuresAsync(cancellationToken)).Any(t => t.TenureId == tenureId)
            ? await ReadAsync(tenureId, cancellationToken)
            : new DomainError(ErrorCodes.NotFound);

    /// <summary>The statement of any tenure of the building, for a caller that has checked who asks.</summary>
    internal async Task<Result<TenureStatement>> ReadAsync(long tenureId, CancellationToken cancellationToken)
    {
        if ((await debts.PayersAsync([tenureId], cancellationToken)).SingleOrDefault() is not { } payer)
        {
            return new DomainError(ErrorCodes.NotFound);
        }

        var today = await treasury.TodayAsync(cancellationToken);
        var open = await OpenDebtsAsync(tenureId, cancellationToken);
        var (due, upcoming) = (open.Where(d => d.DueDate <= today).ToList(), open.Where(d => d.DueDate > today).ToList());
        var credits = await debts.CreditsAsync([tenureId], cancellationToken);
        return new TenureStatement(
            payer.Reference,
            today,
            due.Sum(d => d.Left),
            due.Count == 0 ? null : due.Min(d => d.DueDate),
            upcoming.Sum(d => d.Left),
            upcoming.Count == 0 ? null : upcoming.Min(d => d.DueDate),
            credits.TryGetValue(tenureId, out var credit) ? credit.Values.Sum(c => c.Rials) : 0,
            due,
            upcoming,
            await PaymentsAsync(tenureId, cancellationToken),
            LinkTo(tenureId));
    }

    /// <summary>The page of the statement. It holds no secret: the page asks for a sign-in and checks who may see it
    /// (AC-4).</summary>
    private string? LinkTo(long tenureId) => site.PublicBaseUrl is { } address && tenant.Route is { } route
        ? new Uri(address, string.Create(CultureInfo.InvariantCulture, $"{route}/statements/{tenureId}")).AbsoluteUri
        : null;

    private async Task<IReadOnlyList<StatementDebt>> OpenDebtsAsync(long tenureId, CancellationToken cancellationToken)
    {
        // A debt with something open is shown with all of its lines, the paid ones too.
        var rows = (await debts.RowsAsync(
                db.Obligations.AsNoTracking().Where(o => o.TenureId == tenureId && !o.IsCancelled && !o.IsDeactivated), cancellationToken))
            .GroupBy(r => r.Reference).Where(g => g.Any(r => r.Debt.Debt.Open.IsPositive)).SelectMany(g => g).ToList();
        var place = await debts.LinesAsync(rows, cancellationToken);
        var origins = await debts.OriginsAsync(rows, cancellationToken);
        var reasons = await ReasonsAsync(tenureId, rows, cancellationToken);
        return [.. rows.GroupBy(r => r.Reference).Select(g =>
        {
            var lines = g.Select(row =>
            {
                var (debt, (category, block)) = (row.Debt.Debt, place(row));
                var (rule, share, note) = reasons(row);
                return new StatementLine(
                    (DebtKind)(int)debt.Kind, category, (Contracts.Ledger.FundCode)(int)debt.Fund, block,
                    debt.AmountRials, debt.PaidRials, debt.WrittenOffRials, debt.MovedRials, debt.Open.Rials, rule, share, note);
            }).ToList();
            var first = g.First();
            return new StatementDebt(
                g.Key,
                first.From,
                first.To,
                first.Debt.Debt.DueDate,
                lines.Sum(l => l.Amount),
                lines.Sum(l => l.Paid),
                lines.Sum(l => l.WrittenOff),
                lines.Sum(l => l.Moved),
                lines.Sum(l => l.Left),
                origins([.. g]),
                lines);
        })];
    }

    /// <summary>Why each debt is owed: the rule version, the share as it was stored when the charge was issued, and the
    /// note.</summary>
    private async Task<Func<DebtRow, (ChargeRuleReference? Rule, StatementShare? Share, string? Note)>> ReasonsAsync(
        long tenureId, IReadOnlyList<DebtRow> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(r => r.Debt.Debt.ChargeLineId).OfType<long>().Distinct().ToList();
        var lines = await db.ChargeLines.AsNoTracking().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
        var rules = await charges.RulesAsync(lines.Values.Select(l => (l.RuleId, l.RuleVersionId)), cancellationToken);
        var weights = await db.ChargeLineShares.AsNoTracking().Where(s => ids.Contains(s.ChargeLineId))
            .GroupBy(s => s.ChargeLineId).Select(g => new { g.Key, Total = g.Sum(s => s.Weight) }).ToDictionaryAsync(g => g.Key, g => g.Total, cancellationToken);
        var shares = await db.ChargeLineShares.AsNoTracking().Where(s => ids.Contains(s.ChargeLineId) && s.TenureId == tenureId)
            .ToDictionaryAsync(s => s.ChargeLineId, cancellationToken);
        return row =>
        {
            if (row.Debt.Debt.ChargeLineId is not { } id)
            {
                return (null, null, null);
            }

            var line = lines[id];
            var share = row.Debt.Debt.MoveId is null ? shares.GetValueOrDefault(id) : null;
            return (
                rules(line.RuleId, line.RuleVersionId),
                share is null ? null : new StatementShare(
                    ChargeLines.Settings(line.Settings)!,
                    line.Amount?.Rials,
                    share.Weight,
                    weights[id],
                    [.. share.Basis.Select(b => new ShareDays(b.Days.Start, b.Days.End, b.Value, b.IsVacant))],
                    share.Rounding.Rials),
                line.Note);
        };
    }

    private async Task<IReadOnlyList<StatementPayment>> PaymentsAsync(long tenureId, CancellationToken cancellationToken)
    {
        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.TenureId == tenureId && !db.JournalEntries.Any(r => r.ReversesEntryId == p.JournalEntryId))
            .OrderByDescending(p => p.PaidOn).ThenByDescending(p => p.Id).Take(PaymentsShown).Include(p => p.Allocations).ToListAsync(cancellationToken);
        var ids = payments.ConvertAll(p => p.Id);
        var settled = await debts.RowsAsync(
            db.Obligations.AsNoTracking().Where(o => db.PaymentAllocations.Any(a => ids.Contains(a.PaymentId) && a.ObligationId == o.Id)), cancellationToken);
        return payments.ConvertAll(p =>
        {
            var paid = p.Allocations.Select(a => a.ObligationId).ToHashSet();
            return new StatementPayment(
                p.Id,
                p.PaidOn,
                (PaymentMethod)(int)p.Method,
                p.AmountRials,
                p.CreditRials,
                [.. settled.Where(d => paid.Contains(d.Debt.Debt.Id)).Select(d => d.Reference).Distinct()]);
        });
    }
}
