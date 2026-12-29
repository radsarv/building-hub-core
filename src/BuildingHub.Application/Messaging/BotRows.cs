namespace BuildingHub.Application.Messaging;

/// <summary>Rows of buttons that several screens of the bot have.</summary>
internal static class BotRows
{
    /// <summary>Longer labels are cut by the messengers, each in its own way.</summary>
    private const int LabelMaxLength = 60;

    public static string Label(string text) => text.Length <= LabelMaxLength ? text : text[..(LabelMaxLength - 1)] + "…";

    /// <summary>A link to a page of the building on the site, once the site's address is set.</summary>
    public static void AddPage(this List<IReadOnlyList<Choice>> rows, ISiteLinks site, BotBuilding building, string path, string label)
    {
        if (site.PublicBaseUrl is { } baseUrl && building.Route is { } route)
        {
            rows.Add([new Choice(label, Url: new Uri(baseUrl, $"{route}/{path}"))]);
        }
    }

    /// <summary>The previous and the next page of a list.</summary>
    public static void AddPages(this List<IReadOnlyList<Choice>> rows, BotText text, int page, int total, int size, Func<int, string> data)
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

    /// <summary>The page to show for the one a button asks for: the list may be shorter now.</summary>
    public static int Page(long asked, int total, int size) => (int)Math.Clamp(asked, 1, Math.Max(1, (total + size - 1) / size));
}
