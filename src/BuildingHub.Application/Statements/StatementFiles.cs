using System.Globalization;
using System.Text;
using BuildingHub.Application.Access;
using BuildingHub.Application.Common;
using BuildingHub.Contracts.Reports;
using BuildingHub.Domain.Access;
using BuildingHub.Domain.Buildings;
using BuildingHub.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Statements;

/// <summary>A statement as a file. The name has no apartment or person in it, because it stays in downloads and
/// messengers.</summary>
public sealed record StatementFile(byte[] Content, string ContentType, string Name);

/// <summary>Statements as a picture, A4 pages, plain text and CSV (R-0014 FR-2), drawn when they are asked for and not
/// stored.</summary>
public sealed class StatementFiles(IAppDb db, TenureStatements statements, IUserAccounts users, IRequestContext request, IStatementRenderer renderer)
{
    /// <summary>The statement for the signed-in user: in <paramref name="language"/> or else theirs, with their currency unit,
    /// digits and calendar, and what the building shows where they chose none (R-0003 FR-6).</summary>
    public async Task<Result<StatementFile>> GetAsync(long tenureId, StatementFormat format, string? language, CancellationToken cancellationToken)
    {
        if (language is not (null or "fa" or "en"))
        {
            return new DomainError(TextRules.InvalidFormat, "language");
        }

        if (!Enum.IsDefined(format))
        {
            return new DomainError(TextRules.InvalidFormat, "format");
        }

        var statement = await statements.GetAsync(tenureId, cancellationToken);
        if (!statement.IsSuccess)
        {
            return Result.Failure<StatementFile>(statement.Errors);
        }

        var building = await db.Buildings.AsNoTracking().SingleAsync(cancellationToken);
        var account = request.UserId is { } userId ? await users.FindAsync(userId, cancellationToken) : null;
        var style = new StatementStyle(
            (language ?? account?.Language) != "en",
            (account?.CurrencyUnit ?? building.DefaultCurrencyUnit) == CurrencyUnit.Irt,
            (account?.Digits ?? building.DefaultDigits) == DigitStyle.Persian,
            account?.Calendar == CalendarSystem.Gregorian);
        return Create(statement.Value, building.Name, style, format);
    }

    private StatementFile Create(TenureStatement statement, string building, StatementStyle style, StatementFormat format)
    {
        var writer = new StatementWriter(statement, building, style);
        var (content, type, extension) = format switch
        {
            StatementFormat.Png => (renderer.RenderPng(writer.Picture()), "image/png", "png"),
            StatementFormat.Pdf => (renderer.RenderPdf(writer.Document()), "application/pdf", "pdf"),
            StatementFormat.Csv => (Utf8WithMark(writer.Csv()), "text/csv; charset=utf-8", "csv"),
            _ => (Encoding.UTF8.GetBytes(writer.Text()), "text/plain; charset=utf-8", "txt"),
        };
        return new StatementFile(
            content, type, string.Create(CultureInfo.InvariantCulture, $"statement-{statement.Payer.TenureId}-{statement.AsOf:yyyyMMdd}.{extension}"));
    }

    /// <summary>Excel reads a CSV as UTF-8 only when it begins with the byte order mark.</summary>
    private static byte[] Utf8WithMark(string text) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)];
}
