using System.Globalization;
using System.Resources;
using BuildingHub.Application.Common;
using BuildingHub.Application.Statements;
using BuildingHub.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Billing;

/// <summary>The receipt of an accepted subscription period, an A4 PDF the manager downloads (R-0026 FR-9; owner's
/// decision at the start of step T.5). Dates are shown in the installation's month basis.</summary>
public sealed class SubscriptionReceipts(IAppDb db, BillingStatus billing, IStatementRenderer renderer)
{
    private static readonly ResourceManager Resources = new("BuildingHub.Application.Billing.BillingText", typeof(SubscriptionReceipts).Assembly);
    private static readonly CultureInfo Persian = CultureInfo.GetCultureInfo("fa");

    /// <summary>The receipt of the building's period <paramref name="periodId"/>, in Persian unless
    /// <paramref name="language"/> is <c>en</c>.</summary>
    public async Task<Result<byte[]>> RenderAsync(long periodId, string? language, CancellationToken cancellationToken)
    {
        if (language is not (null or "fa" or "en"))
        {
            return new DomainError(TextRules.InvalidFormat, "language");
        }

        var period = await db.SubscriptionPeriods.AsNoTracking().SingleOrDefaultAsync(p => p.Id == periodId, cancellationToken);
        if (period is null)
        {
            return new DomainError(Contracts.Errors.ErrorCodes.NotFound);
        }

        var claim = await db.SubscriptionClaims.AsNoTracking().SingleAsync(c => c.Id == period.ClaimId, cancellationToken);
        var building = await db.Buildings.AsNoTracking().Select(b => b.Name).SingleOrDefaultAsync(cancellationToken) ?? "";
        var basis = (await billing.SettingsAsync(cancellationToken)).MonthBasis;
        var fa = language != "en";
        string T(string name, params object[] values) => Text(fa, name, values);
        string Date(DateOnly date) => Subscriptions.FormatDate(basis, date);
        IReadOnlyList<StatementRow> Row(string name, string value) => [new StatementRow([T(name), value])];
        string Rials(Money money) => T("Rials", money.Rials.ToString("#,0", CultureInfo.InvariantCulture));

        var document = new StatementDocument(
            fa,
            building,
            T("ReceiptTitle", period.Id),
            T("ReceiptPeriod", Date(period.StartsOn), Date(period.EndsOn)),
            [
                new StatementTable(
                    null,
                    [new StatementColumn(T("ColumnItem"), 1.2f, false), new StatementColumn(T("ColumnValue"), 1.8f, false)],
                    [
                        Row("RowKind", T("Period" + period.Kind)),
                        Row("RowApartments", claim.ApartmentCount.ToString(CultureInfo.InvariantCulture)),
                        Row("RowPrice", Rials(claim.PricePerApartmentMonth)),
                        Row("RowFee", Rials(period.Fee)),
                        Row("RowPaidOn", Date(claim.PaidOn)),
                        Row("RowReference", claim.Reference),
                        Row("RowAccepted", Date(Access.UserRoles.PlatformDate(period.AcceptedAt))),
                    ],
                    [T("RowAmount"), Rials(period.Amount)]),
            ],
            T("ReceiptFooter"),
            "{0}/{1}");
        return renderer.RenderPdf(document);
    }

    private static string Text(bool persian, string name, params object[] values) =>
        string.Format(
            persian ? Persian : CultureInfo.InvariantCulture,
            Resources.GetString(name, persian ? Persian : CultureInfo.InvariantCulture) ?? throw new InvalidOperationException($"Billing text {name} is missing."),
            values);
}
