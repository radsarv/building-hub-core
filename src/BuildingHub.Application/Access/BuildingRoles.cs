using BuildingHub.Domain.Access;

namespace BuildingHub.Application.Access;

/// <summary>Who may do what in a building (docs/security/README.md), for the policies of the site and for the bot (R-0021 NFR-1).
/// The first role that fits is the acting role of audit events.</summary>
public static class BuildingRoles
{
    /// <summary>The active manager's day-to-day work.</summary>
    public static IReadOnlyList<Role> Management { get; } = [Role.Manager];

    /// <summary>Reading what the active manager manages.</summary>
    public static IReadOnlyList<Role> ManagementRead { get; } = [Role.Manager, Role.Auditor, Role.Administrator];

    /// <summary>The ledger and the managers' accounts; a past manager sees what is of their terms.</summary>
    public static IReadOnlyList<Role> LedgerRead { get; } = [Role.Manager, Role.Auditor, Role.PastManager, Role.Administrator];

    /// <summary>The bank data. Not the administrator: the account holder's own money is in it (R-0029).</summary>
    public static IReadOnlyList<Role> BankRead { get; } = [Role.Manager, Role.Auditor];

    /// <summary>What owners and residents see and send of their own tenures.</summary>
    public static IReadOnlyList<Role> OwnTenures { get; } = [Role.Owner, Role.Resident];
}
