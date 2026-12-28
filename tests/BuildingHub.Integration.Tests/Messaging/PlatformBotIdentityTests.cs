using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using BuildingHub.Application.Messaging;
using BuildingHub.Contracts.Common;
using BuildingHub.Contracts.Messaging;
using BuildingHub.Contracts.People;
using BuildingHub.Contracts.Tenancy;
using BuildingHub.Domain.Audit;
using BuildingHub.Domain.Messaging;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DomainPurpose = BuildingHub.Domain.Access.AccessCodePurpose;

namespace BuildingHub.Integration.Tests.Messaging;

/// <summary>
/// Identity in the bot (R-0021, M4B step B.3): the apartments shown after linking (AC-1), links suspended by a new number
/// (AC-4), codes from the site where the messenger shares no contacts (AC-7), the TOTP step-up period (AC-8, AC-9), one's
/// own links and name on the site (FR-7, FR-14), and the manager's view of a linked person (FR-6).
/// </summary>
public sealed partial class PlatformBotTests
{
    private const string SampleParties = "buildings/sample-tower/people/parties";

    private static BotText Say => BotText.For(null);

    [Fact]
    [Trait("AC", "R-0021.AC-1")]
    public async Task Linking_shows_ones_own_apartments_and_nobody_elses()
    {
        const long sender = 7_000_501;
        var party = await ResidentAsync("Sample Dweller", "+989120000501");
        var own = _apartments.ToString(CultureInfo.InvariantCulture);
        await ResidentAsync("Sample Neighbour", "+989120000502");
        var other = _apartments.ToString(CultureInfo.InvariantCulture);
        await VerifyAsync(sender, "989120000501", "Sample", "Dweller");

        // Nothing of the building shows before the invitation is accepted.
        await SendAsync(_bale.Text(sender, "/apartments"));
        Assert.Equal(Say["NoApartments"], Assert.Single(_bale.TakeFor(sender)).Text);

        await SendAsync(_bale.Callback(sender, $"a:{party}"));
        _bale.TakeFor(sender);
        await SendAsync(_bale.Callback(sender, "h"));
        var listed = Assert.Single(_bale.TakeFor(sender)).Text;
        Assert.Contains(Say.Format("ApartmentLine", "Sample Tower", own, Say["Role.Resident"]), listed, StringComparison.Ordinal);
        Assert.DoesNotContain(other, listed, StringComparison.Ordinal);

        // A chat that is linked again shows them at once.
        using var site = await SignInWithBotAsync(sender);
        var link = Assert.Single((await site.GetOkAsync<AccountMessengersResponse>("access/account/messengers")).Messengers);
        await site.PostOkAsync<AccountMessengersResponse>($"access/account/messengers/{link.Id}/disconnect", null);
        await SendAsync(_bale.Contact(sender, "989120000501", sender));
        Assert.Contains(_bale.TakeFor(sender), m => m.Text == listed);
    }

    [Fact]
    [Trait("AC", "R-0021.AC-4")]
    public async Task A_link_verified_with_an_older_number_shows_nothing_until_the_new_number_is_shared()
    {
        const long sender = 7_000_503;
        var userId = await VerifyAsync(sender, "989120000503", "Sample", "Changer");
        await SetMobileAsync(userId, "+989120000504");
        var stamp = await _host.WithDbAsync(db => db.MessengerAccounts.Where(a => a.ProviderUserId == sender).Select(a => a.Id).SingleAsync());

        foreach (var update in new[] { _bale.Callback(sender, "s"), _bale.Callback(sender, "h"), _bale.Text(sender, "/start") })
        {
            await SendAsync(update);
            var answer = Assert.Single(_bale.TakeFor(sender));
            Assert.Equal(Say["ShareNewNumber"], answer.Text);
            Assert.IsType<ContactRequestKeyboard>(answer.Keyboard);
        }

        // The old number, or any other, does not open the chat, and moves nothing.
        await SendAsync(_bale.Contact(sender, "989120000503", sender));
        Assert.Equal(Say["NotTheNewNumber"], Assert.Single(_bale.TakeFor(sender)).Text);
        Assert.Equal("+989120000504", await _host.WithDbAsync(db => db.VerifiedPersons.Where(p => p.UserAccountId == userId).Select(p => p.Mobile).SingleAsync()));
        Assert.False(await _host.WithDbAsync(db => db.VerifiedPersons.AnyAsync(p => p.Mobile == "+989120000503")));

        await SendAsync(_bale.Contact(sender, "989120000504", sender));
        Assert.Contains(_bale.TakeFor(sender), m => m.Keyboard is ChoiceKeyboard);
        var links = await _host.WithDbAsync(db => db.MessengerAccounts.AsNoTracking().Where(a => a.ProviderUserId == sender).OrderBy(a => a.Id).ToListAsync());
        Assert.Equal([(stamp, false, "+989120000503"), (links[1].Id, true, "+989120000504")], links.Select(l => (l.Id, l.IsOpen, l.VerifiedMobile)));
        using var site = await SignInWithBotAsync(sender);
        Assert.True((await site.GetSessionAsync()).IsAuthenticated);
    }

    [Fact]
    [Trait("AC", "R-0021.AC-4")]
    public async Task A_suspended_chat_gets_no_notices_and_a_privileged_one_needs_its_code_again()
    {
        const long sender = 7_000_505;
        await LinkManagerAsync(sender);
        var managerId = await UserIdAsync("manager");
        await SetMobileAsync(managerId, "+989120000506");

        await using (var scope = _host.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Application.Common.IAppDb>();
            Assert.False(await db.ActiveLinks().AnyAsync(a => a.ProviderUserId == sender, TestContext.Current.CancellationToken));
        }

        await SendAsync(_bale.Contact(sender, "989120000506", sender));
        Assert.Equal(Say["AskTotp"], Assert.Single(_bale.TakeFor(sender)).Text);
        await SendAsync(_bale.Text(sender, StaffAccounts.TotpCode(_host, "manager")));
        Assert.Contains(_bale.TakeFor(sender), m => m.Keyboard is ChoiceKeyboard);
        Assert.Equal("+989120000506", await _host.WithDbAsync(db => db.MessengerAccounts.Where(a => a.ProviderUserId == sender && a.EndedAt == null).Select(a => a.VerifiedMobile).SingleAsync()));
    }

    [Fact]
    [Trait("AC", "R-0021.AC-7")]
    public async Task A_link_code_works_once_and_for_15_minutes_where_contacts_are_not_shared()
    {
        const long first = 7_000_507;
        const long second = 7_000_508;
        var userId = await VerifyAsync(first, "989120000507", "Sample", "Coder");
        using var site = await SignInWithBotAsync(first);
        // Bale shares contacts, so there is no code to get.
        Assert.False((await site.GetOkAsync<AccountMessengersResponse>("access/account/messengers")).LinkCodes);
        await ApiClient.AssertProblemAsync(await site.PostAsync("access/account/link-code", null), HttpStatusCode.Conflict, "messaging.link_code_not_needed");

        _bale.Capabilities = new ChannelCapabilities(ContactSharing: false, Buttons: true, Editing: true);
        Assert.True((await site.GetOkAsync<AccountMessengersResponse>("access/account/messengers")).LinkCodes);
        var late = await site.PostOkAsync<LinkCodeResponse>("access/account/link-code", null);
        Assert.Equal(_host.Clock.GetUtcNow().AddMinutes(15), late.ExpiresAt);
        await SendAsync(_bale.Text(second, "/start"));
        Assert.Equal((Say["AskLinkCode"], null), (_bale.TakeFor(second).Single() is var asked ? asked.Text : "", asked.Keyboard));

        _host.Clock.Advance(TimeSpan.FromMinutes(16));
        await SendAsync(_bale.Text(second, late.Code));
        Assert.Equal(Say["LinkCodeExpired"], Assert.Single(_bale.TakeFor(second)).Text);
        await SendAsync(_bale.Text(second, "ABCD-EFGH-JKMN"));
        _bale.TakeFor(second);

        var replaced = await site.PostOkAsync<LinkCodeResponse>("access/account/link-code", null);
        var code = await site.PostOkAsync<LinkCodeResponse>("access/account/link-code", null);
        await SendAsync(_bale.Text(second, replaced.Code));
        Assert.Equal(Say["LinkCodeInvalid"], Assert.Single(_bale.TakeFor(second)).Text);
        // A link code sets no password.
        using (var redeem = await _host.CreateClient().PostAsync("access/password/redeem", new Contracts.Access.RedeemCodeRequest("09120000507", code.Code, "stolen-pass-7731-k")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, redeem.StatusCode);
        }

        await SendAsync(_bale.Text(second, code.Code.ToLowerInvariant()));
        Assert.Contains(_bale.TakeFor(second), m => m.Keyboard is ChoiceKeyboard);
        // The code replaced the person's older chat on this messenger.
        var open = await _host.WithDbAsync(db => db.MessengerAccounts.Where(a => a.EndedAt == null && db.VerifiedPersons.Any(p => p.Id == a.PersonId && p.UserAccountId == userId))
            .Select(a => a.ProviderUserId).ToListAsync());
        Assert.Equal([second], open);

        await SendAsync(_bale.Text(7_000_509, code.Code));
        Assert.Equal(Say["LinkCodeInvalid"], Assert.Single(_bale.TakeFor(7_000_509)).Text);
        Assert.True(await AuditedAsync("messaging.link_code_issued"));
        Assert.True(await AuditedAsync("messaging.link_code_refused"));
        Assert.True(await AuditedAsync("messaging.link_code_used"));
        Assert.Empty(await _host.WithDbAsync(db => db.AccessCodes.Where(c => c.UserId == userId && c.Purpose == DomainPurpose.MessengerLink && c.UsedAt == null && c.RevokedAt == null).ToListAsync()));
    }

    [Fact]
    [Trait("AC", "R-0021.AC-7")]
    public async Task A_link_code_of_an_account_with_totp_needs_its_code_too()
    {
        const long sender = 7_000_510;
        _bale.Capabilities = new ChannelCapabilities(ContactSharing: false, Buttons: true, Editing: true);
        var code = await _manager.PostOkAsync<LinkCodeResponse>("access/account/link-code", null);

        await SendAsync(_bale.Text(sender, code.Code));
        Assert.Equal(Say["AskTotp"], Assert.Single(_bale.TakeFor(sender)).Text);
        Assert.False(await _host.WithDbAsync(db => db.MessengerAccounts.AnyAsync(a => a.ProviderUserId == sender)));
        await SendAsync(_bale.Text(sender, StaffAccounts.TotpCode(_host, "manager")));

        Assert.Contains(_bale.TakeFor(sender), m => m.Keyboard is ChoiceKeyboard);
        Assert.True(await _host.WithDbAsync(db => db.MessengerAccounts.AnyAsync(a => a.ProviderUserId == sender && a.EndedAt == null)));
    }

    [Fact]
    [Trait("AC", "R-0021.AC-8")]
    [Trait("AC", "R-0021.AC-9")]
    public async Task The_administrator_sets_how_long_a_totp_code_covers_financial_actions()
    {
        const long sender = 7_000_511;
        await LinkManagerAsync(sender);
        Assert.Equal(15, (await _admin.GetOkAsync<PlatformSettingsResponse>("platform/settings")).StepUpMinutes);
        // The code typed to link the chat covers the next 15 minutes.
        Assert.True(await AllowsAsync(sender));
        _host.Clock.Advance(TimeSpan.FromMinutes(16));
        Assert.False(await AllowsAsync(sender));

        // A wrong code goes on with nothing; the right one goes on with what waited.
        await SendAsync(_bale.Text(sender, "000000"));
        Assert.Equal(Say["TotpWrong"], Assert.Single(_bale.TakeFor(sender)).Text);
        await SendAsync(_bale.Text(sender, StaffAccounts.TotpCode(_host, "manager")));
        Assert.Equal(Say["NoApartments"], Assert.Single(_bale.TakeFor(sender)).Text);
        Assert.True(_bale.Deleted.Count(d => d.ChatId == sender) >= 2);
        Assert.True(await AllowsAsync(sender));

        using var admin = await StaffAccounts.SignInAsync(_host, "admin", Access.SetupData.AdminPassword);
        await ApiClient.AssertProblemAsync(await admin.PostAsync("platform/settings", await SettingsAsync(admin, 61)), HttpStatusCode.BadRequest, "validation.invalid_request");
        using (var refused = await admin.PostAsync("platform/settings", await SettingsAsync(admin, -1)))
        {
            Assert.Contains("messaging.step_up_period_out_of_range", await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        }

        Assert.Equal(0, (await admin.PostOkAsync<PlatformSettingsResponse>("platform/settings", await SettingsAsync(admin, 0))).StepUpMinutes);
        // Every action asks, even right after a code.
        Assert.False(await AllowsAsync(sender));
        await SendAsync(_bale.Text(sender, StaffAccounts.TotpCode(_host, "manager")));
        _bale.TakeFor(sender);
        Assert.False(await AllowsAsync(sender));
        var audited = await _host.WithDbAsync(db => db.AuditEvents.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.Action == "platform.settings_changed").OrderByDescending(e => e.Id).Select(e => e.Changes).FirstAsync());
        Assert.Contains("\"stepUpMinutes\":0", audited, StringComparison.OrdinalIgnoreCase);
        // A request that leaves the period out keeps it.
        Assert.Equal(0, (await admin.PostOkAsync<PlatformSettingsResponse>("platform/settings", await SettingsAsync(admin, null))).StepUpMinutes);
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-7")]
    public async Task A_disconnected_chat_is_told_and_only_the_same_messenger_account_links_again()
    {
        const long sender = 7_000_512;
        const long stranger = 7_000_513;
        var userId = await VerifyAsync(sender, "989120000512", "Sample", "Leaver");
        await SendAsync(_bale.Callback(sender, "r"));
        var reset = TokenOf(Assert.Single(_bale.TakeFor(sender)));
        using var site = await SignInWithBotAsync(sender);
        await SendAsync(WithUserName(_bale.Text(sender, "/start"), "sample_leaver"));
        _bale.TakeFor(sender);
        var link = Assert.Single((await site.GetOkAsync<AccountMessengersResponse>("access/account/messengers")).Messengers);
        Assert.Equal((Messenger.Bale, "sample_leaver", false), (link.Messenger, link.Handle, link.Suspended));
        // Nobody else ends it.
        await ApiClient.AssertProblemAsync(await _manager.PostAsync($"access/account/messengers/{link.Id}/disconnect", null), HttpStatusCode.NotFound, "http.not_found");

        Assert.Empty((await site.PostOkAsync<AccountMessengersResponse>($"access/account/messengers/{link.Id}/disconnect", null)).Messengers);

        Assert.Equal(Say["LinkEnded"], await _host.WithDbAsync(db => db.OutboundMessages.Where(m => m.ChatId == sender).Select(m => m.Text).SingleAsync()));
        Assert.True(await AuditedAsync("messaging.unlinked"));
        using (var old = await _host.CreateClient().PostAsync("access/links/reset", new ResetLinkRequest(reset, "leaver-pass-5512-t")))
        {
            await ApiClient.AssertProblemAsync(old, HttpStatusCode.BadRequest, "access.link_invalid");
        }

        await SendAsync(_bale.Callback(sender, "s"));
        Assert.IsType<ContactRequestKeyboard>(Assert.Single(_bale.TakeFor(sender)).Keyboard);
        await SendAsync(_bale.Contact(sender, "989120000512", sender));
        _bale.TakeFor(sender);
        Assert.Equal(userId, await LinkedUserAsync(sender));

        // Disconnected again, the number goes to someone else: it moves, and opens nothing of the first person's.
        var again = Assert.Single((await site.GetOkAsync<AccountMessengersResponse>("access/account/messengers")).Messengers);
        await site.PostOkAsync<AccountMessengersResponse>($"access/account/messengers/{again.Id}/disconnect", null);
        Assert.NotEqual(userId, await VerifyAsync(stranger, "989120000512", "Sample", "Stranger"));
        Assert.Null(await _host.WithDbAsync(db => db.VerifiedPersons.Where(p => p.UserAccountId == userId).Select(p => p.Mobile).SingleAsync()));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-14")]
    public async Task A_person_changes_their_name_in_the_bot_and_the_building_sees_it_for_30_days()
    {
        const long sender = 7_000_514;
        var party = await ResidentAsync("Sample Oldname", "+989120000514");
        var userId = await VerifyAsync(sender, "989120000514", "Sample", "Oldname");
        await SendAsync(_bale.Callback(sender, $"a:{party}"));
        _bale.TakeFor(sender);

        await SendAsync(_bale.Text(sender, "/name"));
        Assert.Equal(["Sample"], Assert.IsType<SuggestionKeyboard>(Assert.Single(_bale.TakeFor(sender)).Keyboard).Suggestions);
        await SendAsync(_bale.Text(sender, "Sample"));
        await SendAsync(_bale.Text(sender, new string('x', 101)));
        await SendAsync(_bale.Text(sender, "Newname"));
        var asked = _bale.TakeFor(sender)[^1];
        Assert.Equal(Say.Format("ConfirmName", "Sample Oldname", "Sample Newname"), asked.Text);
        Assert.Equal("Sample Oldname", await NameOfAsync(party));
        await SendAsync(_bale.Callback(sender, "n:y"));
        Assert.Equal(Say.Format("NameChanged", "Sample Newname"), Assert.Single(_bale.TakeFor(sender)).Text);

        var seen = await _manager.GetOkAsync<PartySummary>($"{SampleParties}/{party}");
        Assert.Equal(("Sample Newname", "Newname", "Sample Oldname"), (seen.DisplayName, seen.LastName, seen.PreviousName));
        // PostgreSQL stores microseconds.
        Assert.Equal(_host.Clock.GetUtcNow(), seen.NameChangedAt!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal("Sample Newname", await _host.WithDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.DisplayName).SingleAsync()));
        // Found by the new name.
        Assert.Contains((await _manager.GetOkAsync<PagedList<PartySummary>>(SampleParties + "?search=Newname")).Items, p => p.Id == party);
        var events = await _host.WithDbAsync(db => db.AuditEvents.IgnoreQueryFilters().AsNoTracking().Where(e => e.Action == "identity.name_changed").ToListAsync());
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal((AuditChannel.Bale, userId), (e.Channel, e.UserId)));
        Assert.All(events, e => Assert.DoesNotContain("Newname", e.Changes, StringComparison.Ordinal));

        // An old button changes nothing, and a refusal keeps the name.
        await SendAsync(_bale.Callback(sender, "n:y"));
        Assert.Equal("Sample Newname", await NameOfAsync(party));

        _host.Clock.Advance(TimeSpan.FromDays(30));
        using var manager = await StaffAccounts.SignInAsync(_host, "manager", Access.SetupData.ManagerPassword);
        var later = await manager.GetOkAsync<PartySummary>($"{SampleParties}/{party}");
        Assert.Equal((null, null), (later.PreviousName, later.NameChangedAt));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-14")]
    public async Task A_name_is_changed_on_the_site_and_only_by_the_person()
    {
        const long sender = 7_000_515;
        await VerifyAsync(sender, "989120000515", "Sample", "Siteuser");
        using var site = await SignInWithBotAsync(sender);

        var changed = await site.PostOkAsync<AccountMessengersResponse>("access/account/name", new ChangeNameRequest(" Sample ", "Renamed"));
        Assert.Equal(("Sample", "Renamed"), (changed.FirstName, changed.LastName));
        // The session goes on, with the new name.
        Assert.Equal("Sample Renamed", (await site.GetSessionAsync()).DisplayName);
        await ApiClient.AssertProblemAsync(await site.PostAsync("access/account/name", new ChangeNameRequest(" ", "Renamed")), HttpStatusCode.BadRequest, "validation.invalid_request");
        // An account that never verified has no person's name.
        await ApiClient.AssertProblemAsync(await _admin.PostAsync("access/account/name", new ChangeNameRequest("Sample", "Boss")), HttpStatusCode.Conflict, "identity.not_verified");
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-14")]
    [Trait("Requirement", "R-0021.FR-6")]
    public async Task The_manager_and_the_administrator_ask_for_a_correction_and_change_nothing()
    {
        const long sender = 7_000_516;
        var party = await ResidentAsync("Sample Asked", "+989120000516");
        await ApiClient.AssertProblemAsync(await _manager.PostAsync($"{SampleParties}/{party}/ask-name", null), HttpStatusCode.Conflict, "messaging.no_linked_chat");
        var userId = await VerifyAsync(sender, "989120000516", "Sample", "Asked");
        await SendAsync(_bale.Callback(sender, $"a:{party}"));
        _bale.TakeFor(sender);

        var asked = await _manager.PostOkAsync<PartyInvitationResponse>($"{SampleParties}/{party}/ask-name", null);
        Assert.Equal(_host.Clock.GetUtcNow(), asked.NameRequestedAt!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal(Messenger.Bale, Assert.Single(asked.Messengers!).Messenger);
        Assert.Equal(Say.Format("NameRequestedByBuilding", "Sample Tower", "Sample Asked"), await _host.WithDbAsync(db => db.OutboundMessages.Where(m => m.ChatId == sender).Select(m => m.Text).SingleAsync()));
        await ApiClient.AssertProblemAsync(await _manager.PostAsync($"{SampleParties}/{party}/ask-name", null), HttpStatusCode.Conflict, "parties.name_requested_recently");

        using (var fromPlatform = await _admin.PostAsync($"access/users/{userId}/ask-name", null))
        {
            Assert.Equal(HttpStatusCode.NoContent, fromPlatform.StatusCode);
        }

        await ApiClient.AssertProblemAsync(await _manager.PostAsync($"access/users/{userId}/ask-name", null), HttpStatusCode.Forbidden, "access.forbidden_role");
        await ApiClient.AssertProblemAsync(await _admin.PostAsync($"access/users/{await UserIdAsync("admin")}/ask-name", null), HttpStatusCode.Conflict, "messaging.no_linked_chat");
        Assert.Equal("Sample Asked", await NameOfAsync(party));
        Assert.True(await AuditedAsync("parties.name_requested"));
        Assert.True(await AuditedAsync("identity.name_requested"));
    }

    [Fact]
    [Trait("Requirement", "R-0021.FR-5")]
    public async Task A_financial_action_of_an_account_without_totp_is_sent_to_the_site_first()
    {
        const long sender = 7_000_517;
        await VerifyAsync(sender, "989120000517", "Sample", "Codeless");
        Assert.False(await AllowsAsync(sender));

        await SendAsync(_bale.Text(sender, "123456"));

        Assert.Equal(Say["EnrolTotpFirst"], Assert.Single(_bale.TakeFor(sender)).Text);
        Assert.Equal(ConversationStep.Idle, await _host.WithDbAsync(db => db.Conversations.Where(c => c.ChatId == sender).Select(c => c.Step).SingleAsync()));
    }

    private async Task LinkManagerAsync(long sender)
    {
        await SendAsync(_bale.Contact(sender, "989120000002", sender));
        await SendAsync(_bale.Text(sender, StaffAccounts.TotpCode(_host, "manager")));
        Assert.Contains(_bale.TakeFor(sender), m => m.Keyboard is ChoiceKeyboard);
    }

    /// <summary>What a financial flow of the bot asks before it acts; the pending data is the apartments' button.</summary>
    private async Task<bool> AllowsAsync(long sender)
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Application.Common.IAppDb>();
        var token = TestContext.Current.CancellationToken;
        var link = await db.MessengerAccounts.SingleAsync(a => a.ProviderUserId == sender && a.EndedAt == null, token);
        var conversation = await db.Conversations.SingleAsync(c => c.ChatId == sender, token);
        var allowed = await scope.ServiceProvider.GetRequiredService<BotStepUp>().AllowsAsync(link, conversation, "h", token);
        await db.SaveAsync(token);
        return allowed;
    }

    private static async Task<UpdatePlatformSettingsRequest> SettingsAsync(ApiClient admin, int? stepUp)
    {
        var now = await admin.GetOkAsync<PlatformSettingsResponse>("platform/settings");
        return new UpdatePlatformSettingsRequest(now.LookupLimitPerDay, now.BotMessenger, now.BotUserName, null, stepUp);
    }

    /// <summary>The person's mobile changes while their chat stays linked with the old one.</summary>
    private Task<int> SetMobileAsync(long userId, string mobile) =>
        _host.WithDbAsync(db => db.VerifiedPersons.Where(p => p.UserAccountId == userId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Mobile, mobile)));

    private Task<long> UserIdAsync(string userName) => _host.WithDbAsync(db => db.Users.Where(u => u.UserName == userName).Select(u => u.Id).SingleAsync());

    private Task<long?> LinkedUserAsync(long sender) => _host.WithDbAsync(db => db.MessengerAccounts.Where(a => a.ProviderUserId == sender && a.EndedAt == null)
        .Join(db.VerifiedPersons, a => a.PersonId, p => p.Id, (a, p) => p.UserAccountId).SingleAsync());

    private Task<string> NameOfAsync(long party) => _host.WithDbAsync(db => db.Parties.Where(p => p.Id == party).Select(p => p.DisplayName).SingleAsync());

    private Task<bool> AuditedAsync(string action) => _host.WithDbAsync(db => db.AuditEvents.IgnoreQueryFilters().AnyAsync(e => e.Action == action));

    private static string WithUserName(string update, string userName)
    {
        var json = JsonNode.Parse(update)!;
        json["message"]!["from"]!["username"] = userName;
        return json.ToJsonString();
    }
}
