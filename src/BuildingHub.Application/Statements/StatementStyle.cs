namespace BuildingHub.Application.Statements;

/// <summary>Whose language, currency unit, digits and calendar a statement is in.</summary>
public sealed record StatementStyle(bool Persian, bool Toman, bool PersianDigits, bool Gregorian);
