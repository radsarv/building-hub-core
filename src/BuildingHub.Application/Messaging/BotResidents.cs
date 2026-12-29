using System.Globalization;
using BuildingHub.Application.Payments;
using BuildingHub.Application.Rules;
using BuildingHub.Application.Tenancy;
using BuildingHub.Application.Treasury;
using BuildingHub.Contracts.Payments;
using BuildingHub.Contracts.Rules;

namespace BuildingHub.Application.Messaging;

/// <summary>
/// What owners and residents read in the bot (R-0021 FR-8): their apartments with balance and open debts, their claims, and of
/// each of their buildings the rules in force and the totals. Read through the use cases of the site (NFR-1). A button names the
/// building and the record; both are checked every time, because button data can be old and is not proof of anything.
/// </summary>
public sealed class BotResidents(
    BotApartments apartments, BotBuildings buildings, OwnPayments payments, BuildingRules rules, MoneyOverviews money, TenantScope tenant, ISiteLinks site)
{
    /// <summary>The apartments of the person; followed by building and tenure, one of them.</summary>
    public const string ApartmentsData = "h";

    /// <summary>The buildings of the person; followed by a building, that one.</summary>
    public const string BuildingsData = "b";

    private const string ApartmentPrefix = "h:";
    private const string ClaimsPrefix = "l:";
    private const string BuildingPrefix = "b:";
    private const string RulesPrefix = "u:";
    private const string RulePrefix = "x:";
    private const string TotalsPrefix = "o:";

    private const int ClaimsPerPage = 5;
    private const int RulesPerPage = 8;

    /// <summary>More debts than this are on the site: a message holds 4096 characters.</summary>
    private const int DebtsShown = 15;

    /// <summary>Handles a button of these screens; false for any other.</summary>
    internal async Task<bool> HandleAsync(BotChat chat, long userId, string choice, CancellationToken cancellationToken)
    {
        if (choice == BuildingsData)
        {
            await ShowBuildingsAsync(chat, userId, cancellationToken);
        }
        else if (BotData.TryRead(choice, ApartmentPrefix, out var ids, 2))
        {
            await InBuildingAsync(chat, userId, ids[0], building => ShowApartmentAsync(chat, building, ids[1], cancellationToken), cancellationToken);
        }
        else if (BotData.TryRead(choice, ClaimsPrefix, out ids, 3))
        {
            await InBuildingAsync(chat, userId, ids[0], building => ShowClaimsAsync(chat, building, ids[1], ids[2], cancellationToken), cancellationToken);
        }
        else if (BotData.TryRead(choice, BuildingPrefix, out ids, 1))
        {
            await InBuildingAsync(chat, userId, ids[0], building => ShowBuildingAsync(chat, building, cancellationToken), cancellationToken);
        }
        else if (BotData.TryRead(choice, RulesPrefix, out ids, 2))
        {
            await InBuildingAsync(chat, userId, ids[0], building => ShowRulesAsync(chat, building, ids[1], cancellationToken), cancellationToken);
        }
        else if (BotData.TryRead(choice, RulePrefix, out ids, 3))
        {
            await InBuildingAsync(chat, userId, ids[0], building => ShowRuleAsync(chat, building, ids[1], ids[2], cancellationToken), cancellationToken);
        }
        else if (BotData.TryRead(choice, TotalsPrefix, out ids, 1))
        {
            await InBuildingAsync(chat, userId, ids[0], building => ShowTotalsAsync(chat, building, cancellationToken), cancellationToken);
        }
        else
        {
            return false;
        }

        return true;
    }

    internal static string ApartmentOf(long tenantId, long tenureId) => BotData.Of(ApartmentPrefix, tenantId, tenureId);

    internal static string ClaimsOf(long tenantId, long tenureId) => BotData.Of(ClaimsPrefix, tenantId, tenureId, 1);

    /// <summary>The apartments with a button for each. <paramref name="sayNone"/> says so when there is none.</summary>
    internal async Task ShowApartmentsAsync(BotChat chat, long userId, bool sayNone, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var own = await apartments.ListAsync(userId, cancellationToken);
        if (own.Count > 0)
        {
            var lines = own.Select(a => a.LeftOn is { } left
                ? text.Format("ApartmentLeftLine", a.Building, a.Apartment, RoleOf(text, a), BotText.Day(left))
                : text.Format("ApartmentLine", a.Building, a.Apartment, RoleOf(text, a)));
            await chat.SendAsync(
                text["MyApartments"] + "\n" + string.Join('\n', lines),
                new ChoiceKeyboard([.. own.Select(a => (IReadOnlyList<Choice>)[new Choice(
                    text.Format("ApartmentButton", a.Apartment, RoleOf(text, a), a.Building), ApartmentOf(a.TenantId, a.TenureId))])]),
                cancellationToken);
        }
        else if (sayNone)
        {
            await chat.SendAsync(text["NoApartments"], null, cancellationToken);
        }
    }

    private static string RoleOf(BotText text, OwnApartment apartment) => text["Role." + (apartment.Kind == Domain.People.TenureKind.Ownership ? "Owner" : "Resident")];

    private async Task InBuildingAsync(BotChat chat, long userId, long tenantId, Func<BotBuilding, Task> show, CancellationToken cancellationToken)
    {
        if (await buildings.FindAsync(userId, tenantId, cancellationToken) is not { } building)
        {
            await chat.ShowAsync(chat.Text["NotAvailable"], null, cancellationToken);
            return;
        }

        using (tenant.Visit(building.TenantId))
        {
            await show(building);
        }
    }

    private async Task ShowApartmentAsync(BotChat chat, BotBuilding building, long tenureId, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        if ((await payments.AccountsAsync(cancellationToken)).FirstOrDefault(a => a.Balance.Payer.TenureId == tenureId) is not { } account)
        {
            await chat.ShowAsync(text["NotAvailable"], null, cancellationToken);
            return;
        }

        var balance = account.Balance;
        List<string> lines = [text.Format("ApartmentTitle", building.Name, balance.Payer.Apartment), text.Format("Owed", text.Rials(balance.Owed))];
        if (balance.Overdue > 0)
        {
            lines.Add(text.Format("Overdue", text.Rials(balance.Overdue)));
        }

        if (balance.Credit > 0)
        {
            lines.Add(text.Format("Credit", text.Rials(balance.Credit)));
        }

        var open = account.Debts.Where(d => d.Deactivation is null).Select(d => (Debt: d, Left: d.Amount - d.Paid - d.WrittenOff - d.Moved)).Where(d => d.Left > 0).ToList();
        if (open.Count > 0)
        {
            lines.Add("\n" + text["OpenDebts"]);
            lines.AddRange(open.Take(DebtsShown).Select(d => text.Format(
                d.Debt.IsOverdue ? "DebtLineOverdue" : "DebtLine", DebtName(text, d.Debt.Debt), text.Rials(d.Left), BotText.Day(d.Debt.DueDate))));
            if (open.Count > DebtsShown)
            {
                lines.Add(text.Format("MoreDebts", open.Count - DebtsShown));
            }
        }

        var rows = new List<IReadOnlyList<Choice>>();
        if (building.Use == BuildingUse.Full)
        {
            rows.Add([new Choice(text["TellPayment"], BotClaims.StartOf(building.TenantId, tenureId))]);
        }

        rows.Add([new Choice(text["MyClaims"], ClaimsOf(building.TenantId, tenureId))]);
        AddPage(rows, building, "my-home", text["OpenOnSite"]);
        if (building.Use == BuildingUse.Full)
        {
            // Bank numbers are never sent to a chat (docs/security).
            AddPage(rows, building, "my-home/pay", text["WhereToPay"]);
        }

        await chat.ShowAsync(string.Join('\n', lines), new ChoiceKeyboard(rows), cancellationToken);
    }

    private static string DebtName(BotText text, DebtReference debt)
    {
        var name = debt.Name ?? text["OpeningDebt"];
        return debt.MoveId is null ? name : text.Format("MovedDebt", name);
    }

    private async Task ShowClaimsAsync(BotChat chat, BotBuilding building, long tenureId, long page, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var listed = await payments.ListClaimsAsync(tenureId, (int)Math.Clamp(page, 1, 10_000), ClaimsPerPage, cancellationToken);
        var back = new Choice(text["Back"], ApartmentOf(building.TenantId, tenureId));
        if (!listed.IsSuccess || listed.Value.Items.Count == 0)
        {
            await chat.ShowAsync(text["NoClaims"], new ChoiceKeyboard([[back]]), cancellationToken);
            return;
        }

        var claims = listed.Value;
        var rows = new List<IReadOnlyList<Choice>>();
        AddPages(rows, text, claims.Page, claims.Total, ClaimsPerPage, p => BotData.Of(ClaimsPrefix, building.TenantId, tenureId, p));
        rows.Add([back]);
        await chat.ShowAsync(text["ClaimsTitle"] + "\n\n" + string.Join("\n\n", claims.Items.Select(c => Describe(text, c))), new ChoiceKeyboard(rows), cancellationToken);
    }

    /// <summary>A claim with what became of it. The manager's reason is the payer's to read (R-0010 FR-5).</summary>
    internal static string Describe(BotText text, OwnClaim claim)
    {
        var line = text.Format("ClaimLine", text.Rials(claim.Amount), BotText.Day(claim.PaidOn), text["PaymentMethod." + claim.Method]);
        var ended = claim.History.LastOrDefault(e => e.Kind is ClaimEventKind.Approved or ClaimEventKind.Rejected);
        var state = claim.Payment?.ReversedOn is not null ? text["ClaimState.Reversed"]
            : claim.Status == ClaimStatus.Approved && ended?.Amount is { } approved && approved != claim.Amount ? text.Format("ClaimState.Corrected", text.Rials(approved))
            : text["ClaimState." + claim.Status];
        var reason = claim.Payment?.ReversalReason ?? ended?.Reason;
        return line + "\n" + state + (string.IsNullOrEmpty(reason) ? "" : "\n" + text.Format("Reason", reason));
    }

    private async Task ShowBuildingsAsync(BotChat chat, long userId, CancellationToken cancellationToken)
    {
        var own = await buildings.ListAsync(userId, cancellationToken);
        if (own.Count == 0)
        {
            await chat.SendAsync(chat.Text["NoBuildings"], null, cancellationToken);
            return;
        }

        await chat.SendAsync(
            chat.Text["ChooseBuilding"],
            new ChoiceKeyboard([.. own.Select(b => (IReadOnlyList<Choice>)[new Choice(b.Name, BotData.Of(BuildingPrefix, b.TenantId))])]),
            cancellationToken);
    }

    private static Task<ChannelResult<bool>> ShowBuildingAsync(BotChat chat, BotBuilding building, CancellationToken cancellationToken) => chat.ShowAsync(
        building.Name,
        new ChoiceKeyboard(
        [
            [new Choice(chat.Text["RulesButton"], BotData.Of(RulesPrefix, building.TenantId, 1))],
            [new Choice(chat.Text["TotalsButton"], BotData.Of(TotalsPrefix, building.TenantId))],
        ]),
        cancellationToken);

    private async Task ShowRulesAsync(BotChat chat, BotBuilding building, long page, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var inForce = (await rules.InForceAsync(cancellationToken)).InForce;
        var back = new Choice(text["Back"], BotData.Of(BuildingPrefix, building.TenantId));
        if (inForce.Count == 0)
        {
            await chat.ShowAsync(text["NoRules"], new ChoiceKeyboard([[back]]), cancellationToken);
            return;
        }

        var shown = (int)Math.Clamp(page, 1, (inForce.Count + RulesPerPage - 1) / RulesPerPage);
        var rows = inForce.Skip((shown - 1) * RulesPerPage).Take(RulesPerPage)
            .Select(r => (IReadOnlyList<Choice>)[new Choice(NameOf(text, r), BotData.Of(RulePrefix, building.TenantId, r.Id, shown))])
            .ToList();
        AddPages(rows, text, shown, inForce.Count, RulesPerPage, p => BotData.Of(RulesPrefix, building.TenantId, p));
        rows.Add([back]);
        await chat.ShowAsync(text.Format("RulesTitle", building.Name), new ChoiceKeyboard(rows), cancellationToken);
    }

    private async Task ShowRuleAsync(BotChat chat, BotBuilding building, long ruleId, long page, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var back = new ChoiceKeyboard([[new Choice(text["Back"], BotData.Of(RulesPrefix, building.TenantId, Math.Max(1, page)))]]);
        var rule = (await rules.InForceAsync(cancellationToken)).InForce.FirstOrDefault(r => r.Id == ruleId);
        await chat.ShowAsync(
            rule?.Current is { } version
                ? text.Format("RuleText", NameOf(text, rule), text.Pick(version.TextFa, version.TextEn), BotText.Day(version.EffectiveFrom))
                : text["NotAvailable"],
            back,
            cancellationToken);
    }

    private static string NameOf(BotText text, MemberRule rule)
    {
        var name = text.Pick(rule.NameFa, rule.NameEn);
        return rule.Block is { } block ? $"{name} ({block.Name})" : name;
    }

    /// <summary>What the funds hold and what was spent per cost category, for the whole building: nothing of one block alone
    /// (R-0028 FR-10), of a person, or of who has not paid (R-0014 FR-6).</summary>
    private async Task ShowTotalsAsync(BotChat chat, BotBuilding building, CancellationToken cancellationToken)
    {
        var text = chat.Text;
        var totals = await money.ForMembersAsync(cancellationToken);
        var back = new ChoiceKeyboard([[new Choice(text["Back"], BotData.Of(BuildingPrefix, building.TenantId))]]);
        if (totals is null)
        {
            await chat.ShowAsync(text["BooksNotStarted"], back, cancellationToken);
            return;
        }

        List<string> lines = [text.Format("TotalsTitle", building.Name)];
        lines.AddRange(totals.Funds.Select(f => text.Format("TotalLine", text["Fund." + f.Fund], text.Rials(f.Amount))));
        lines.Add(text.Format("TotalLine", text["AllFunds"], text.Rials(totals.Funds.Sum(f => f.Amount))));
        lines.Add("\n" + text.Format("SpentTitle", totals.FiscalYear));
        lines.AddRange(totals.Spent.Count == 0 ? [text["NothingSpent"]]
            : totals.Spent.Select(s => text.Format("TotalLine", text.Pick(s.NameFa, s.NameEn), text.Rials(s.Amount))));
        await chat.ShowAsync(string.Join('\n', lines), back, cancellationToken);
    }

    private void AddPage(List<IReadOnlyList<Choice>> rows, BotBuilding building, string path, string label)
    {
        if (site.PublicBaseUrl is { } baseUrl && building.Route is { } route)
        {
            rows.Add([new Choice(label, Url: new Uri(baseUrl, $"{route}/{path}"))]);
        }
    }

    private static void AddPages(List<IReadOnlyList<Choice>> rows, BotText text, int page, int total, int size, Func<int, string> data)
    {
        var row = new List<Choice>();
        if (page > 1)
        {
            row.Add(new Choice(text["PreviousPage"], data(page - 1)));
        }

        if (page * size < total)
        {
            row.Add(new Choice(text["NextPage"], data(page + 1)));
        }

        if (row.Count > 0)
        {
            rows.Add(row);
        }
    }
}

/// <summary>Button data of a prefix and numbers: <c>h:12:345</c>.</summary>
internal static class BotData
{
    public static string Of(string prefix, params ReadOnlySpan<long> ids)
    {
        var parts = new string[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            parts[i] = ids[i].ToString(CultureInfo.InvariantCulture);
        }

        return prefix + string.Join(':', parts);
    }

    public static bool TryRead(string data, string prefix, out long[] ids, int count)
    {
        ids = [];
        if (!data.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = data[prefix.Length..].Split(':');
        var read = new long[count];
        for (var i = 0; i < count; i++)
        {
            if (parts.Length != count || !long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out read[i]))
            {
                return false;
            }
        }

        ids = read;
        return true;
    }
}
