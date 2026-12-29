using BuildingHub.Application.Access;
using BuildingHub.Domain.Messaging;

namespace BuildingHub.Application.Messaging;

/// <summary>The settings of the chat (R-0021 FR-8, FR-11): the language, which is the one of the account and so also of the site,
/// and whether the chat gets notices about charges and claims.</summary>
public sealed class BotPreferences(IUserAccounts users, MessengerLinks messengers)
{
    public const string MenuData = "t";

    private const string Persian = "t:fa";
    private const string English = "t:en";
    private const string NoticesOn = "t:on";
    private const string NoticesOff = "t:off";

    /// <summary>Handles a button of the settings; false for any other.</summary>
    internal async Task<bool> HandleAsync(BotChat chat, MessengerAccount link, long userId, string choice, CancellationToken cancellationToken)
    {
        var (linkId, wanted) = (link.Id, link.WantsNotices);
        switch (choice)
        {
            case MenuData:
                break;
            case Persian or English:
                var language = choice == English ? "en" : "fa";
                await users.SetLanguageAsync(userId, language, cancellationToken);
                chat = chat with { Text = BotText.For(language) };
                break;
            case NoticesOn or NoticesOff:
                wanted = choice == NoticesOn;
                await messengers.SetNoticesAsync(userId, linkId, wanted, cancellationToken);
                break;
            default:
                return false;
        }

        var text = chat.Text;
        await chat.ShowAsync(
            text[wanted ? "SettingsNoticesOn" : "SettingsNoticesOff"],
            new ChoiceKeyboard(
            [
                [wanted ? new Choice(text["TurnNoticesOff"], NoticesOff) : new Choice(text["TurnNoticesOn"], NoticesOn)],
                // Each language under its own name, for whoever does not read the present one.
                [text.IsPersian ? new Choice("English", English) : new Choice("فارسی", Persian)],
            ]),
            cancellationToken);
        return true;
    }
}
