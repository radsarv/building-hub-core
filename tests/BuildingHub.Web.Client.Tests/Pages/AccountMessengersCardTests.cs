using System.Net;
using BuildingHub.Contracts.Errors;
using BuildingHub.Contracts.Messaging;
using BuildingHub.Contracts.Tenancy;
using BuildingHub.Web.Client.Features.Access;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.FluentUI.AspNetCore.Components;

namespace BuildingHub.Web.Client.Tests.Pages;

/// <summary>One's own name and messengers on the account page (R-0021 FR-4, FR-7, FR-14). Synthetic data only.</summary>
public sealed class AccountMessengersCardTests() : ClientTestContext("en")
{
    private const string Url = "access/account/messengers";

    private static readonly AccountMessengersResponse Account =
        new("Sample", "Person", [new AccountMessenger(5, Messenger.Bale, "sample_person", DateTimeOffset.UnixEpoch, false, true)], false);

    [Fact]
    public async Task A_messenger_is_disconnected_after_a_question()
    {
        await SignInAsync(3);
        Api.Json("GET " + Url, Account).Json($"POST {Url}/5/disconnect", Account with { Messengers = [] });
        var card = Render<AccountMessengersCard>();
        card.WaitForAssertion(() => Assert.Contains("@sample_person", card.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain("Get a code", card.Markup, StringComparison.Ordinal);

        await ClickAsync(card, "Disconnect");
        Assert.Contains("Disconnect this messenger?", card.Markup, StringComparison.Ordinal);
        Assert.Empty(Api.Posts($"{Url}/5/disconnect"));
        await ClickAsync(card, "Disconnect");

        Assert.Single(Api.Posts($"{Url}/5/disconnect"));
        card.WaitForAssertion(() => Assert.Contains("The messenger is disconnected.", card.Markup, StringComparison.Ordinal));
        Assert.Contains("No messenger is linked.", card.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_name_is_saved_and_an_empty_one_is_not_sent()
    {
        await SignInAsync(3);
        Api.Json("GET " + Url, Account).Json("POST access/account/name", Account with { LastName = "Renamed" });
        var card = Render<AccountMessengersCard>();
        card.WaitForAssertion(() => Assert.Contains("My name", card.Markup, StringComparison.Ordinal));

        await TypeAsync(card, "Last name", "");
        await card.Find("form").SubmitAsync();
        Assert.Empty(Api.Posts("access/account/name"));

        await TypeAsync(card, "Last name", "Renamed ");
        await card.Find("form").SubmitAsync();
        Assert.Contains("\"lastName\":\"Renamed\"", Api.Posts("access/account/name").Single().Body, StringComparison.Ordinal);
        var navigation = Services.GetRequiredService<NavigationManager>();
        card.WaitForAssertion(() => Assert.EndsWith("account?named=true", navigation.Uri, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_suspended_chat_is_explained_and_a_link_code_is_shown_where_needed()
    {
        await SignInAsync(3);
        Api.Json("GET " + Url, Account with { Messengers = [Account.Messengers[0] with { Suspended = true }], LinkCodes = true })
           .Json("POST access/account/link-code", new LinkCodeResponse("ABCD-EFGH-JKMN", DateTimeOffset.UnixEpoch));
        var card = Render<AccountMessengersCard>();
        card.WaitForAssertion(() => Assert.Contains("Waiting for your new number", card.Markup, StringComparison.Ordinal));

        await ClickAsync(card, "Get a code");
        card.WaitForAssertion(() => Assert.Equal("ABCD-EFGH-JKMN", card.Find("#link-code").TextContent));

        Api.Problem("POST access/account/link-code", HttpStatusCode.Conflict, ErrorCodes.LinkCodeNotNeeded);
        await ClickAsync(card, "Close");
        await ClickAsync(card, "Get a code");
        card.WaitForAssertion(() => Assert.Contains("no code is needed", card.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Notices_of_a_chat_are_turned_off_and_a_refusal_keeps_them()
    {
        await SignInAsync(3);
        Api.Json("GET " + Url, Account).Problem($"POST {Url}/5/notices", HttpStatusCode.NotFound, ErrorCodes.NotFound);
        var card = Render<AccountMessengersCard>();
        card.WaitForAssertion(() => Assert.True(card.FindComponent<FluentCheckbox>().Instance.Value));

        await card.InvokeAsync(() => card.FindComponent<FluentCheckbox>().Instance.ValueChanged.InvokeAsync(false));
        Assert.True(card.FindComponent<FluentCheckbox>().Instance.Value);

        Api.Json($"POST {Url}/5/notices", Account with { Messengers = [Account.Messengers[0] with { Notices = false }] });
        await card.InvokeAsync(() => card.FindComponent<FluentCheckbox>().Instance.ValueChanged.InvokeAsync(false));
        Assert.Contains("\"notices\":false", Api.Posts($"{Url}/5/notices").Last().Body, StringComparison.Ordinal);
        Assert.False(card.FindComponent<FluentCheckbox>().Instance.Value);
    }

    [Fact]
    public async Task An_account_without_a_verified_person_shows_nothing()
    {
        await SignInAsync(3);
        Api.Json("GET " + Url, new AccountMessengersResponse(null, null, [], false));

        var card = Render<AccountMessengersCard>();

        Assert.Empty(card.Markup.Trim());
    }
}
