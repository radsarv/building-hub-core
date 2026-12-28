using BuildingHub.Application.Messaging;
using BuildingHub.Infrastructure.Messaging;

namespace BuildingHub.Infrastructure.Tests.Messaging;

/// <summary>
/// The Bot API mapping on synthetic updates in the shapes the M1T step T.3b spike recorded from Bale
/// (docs/plan/spikes/m1t-3b-bale-bot.md): IDs, names and numbers are made up.
/// </summary>
public sealed class BotApiUpdatesTests
{
    private const string OwnContact = """
        {"update_id":2,"message":{"message_id":4,"from":{"id":5550001,"is_bot":false,"first_name":"Sample","last_name":"Person"},
        "date":1797607768,"chat":{"id":5550001,"type":"private","first_name":"Sample"},
        "contact":{"phone_number":"989120000501","first_name":"Sample","user_id":5550001}}}
        """;

    private const string Start = """
        {"update_id":5,"message":{"message_id":12,"from":{"id":5550001,"is_bot":false,"first_name":"Sample"},"date":1797607999,
        "chat":{"id":5550001,"type":"private","first_name":"Sample"},"text":"/start a.b~c/d","entities":[{"type":"bot_command","offset":0,"length":6}]}}
        """;

    private const string Callback = """
        {"update_id":7,"callback_query":{"id":"5165424887000000001","from":{"id":5550001,"is_bot":false,"first_name":"Sample"},
        "message":{"message_id":17,"from":{"id":5550999,"is_bot":true,"first_name":"sample_bot"},"date":1797608019,
        "chat":{"id":5550001,"type":"private","first_name":"Sample"},"text":"Menu",
        "reply_markup":{"inline_keyboard":[[{"text":"Yes","callback_data":"yes"}]]}},"chat_instance":"5550001","data":"yes"}}
        """;

    private const string Photo = """
        {"update_id":14,"message":{"message_id":32,"from":{"id":5550001,"is_bot":false,"first_name":"Sample"},"date":1797608247,
        "chat":{"id":5550001,"type":"private","first_name":"Sample"},
        "document":{"file_id":"5550001:1:0:abc","file_unique_id":"","file_name":"receipt.jpeg","mime_type":"image/jpeg","file_size":85496},
        "photo":[{"file_id":"5550001:1:0:abc","file_unique_id":"","width":633,"height":245,"file_size":85496}]}}
        """;

    [Fact]
    public void An_own_contact_keeps_the_card_user_and_the_number_as_sent()
    {
        var update = BotApiUpdates.Parse(OwnContact)!;

        Assert.Equal((2L, 5550001L, 5550001L, true, false), (update.UpdateId, update.ChatId, update.SenderId, update.PrivateChat, update.Forwarded));
        Assert.Equal(new SharedContact("989120000501", 5550001, "Sample", null), update.Contact);
        Assert.Equal("+989120000501", PlatformBot.NormalizeShared(update.Contact!.PhoneNumber));
    }

    [Fact]
    public void A_start_command_keeps_its_decoded_parameter_in_the_text()
    {
        var update = BotApiUpdates.Parse(Start)!;

        Assert.Equal("/start a.b~c/d", update.Text);
        // The message's ID, so the bot can delete a TOTP code from the chat (step T.3c).
        Assert.Equal(12L, update.MessageId);
        Assert.Null(update.Contact);
    }

    [Fact]
    public void A_callback_carries_its_data_the_presser_and_the_chat()
    {
        var update = BotApiUpdates.Parse(Callback)!;

        Assert.Equal(("5165424887000000001", "yes", 5550001L, 5550001L, true), (update.CallbackId, update.CallbackData, update.SenderId, update.ChatId, update.PrivateChat));
    }

    [Fact]
    public void A_callback_names_the_message_with_the_button_so_that_it_can_be_edited() =>
        Assert.Equal(17L, BotApiUpdates.Parse(Callback)!.MessageId);

    [Fact]
    public void A_photo_is_one_file_with_its_caption_and_group()
    {
        var update = BotApiUpdates.Parse(Photo.Replace("\"photo\":", "\"caption\":\"rent\",\"media_group_id\":\"77\",\"photo\":", StringComparison.Ordinal))!;

        Assert.Null(update.Text);
        Assert.Null(update.Contact);
        Assert.Equal(new IncomingFile("5550001:1:0:abc", 85496, "receipt.jpeg", true), update.File);
        Assert.Equal(("rent", "77"), (update.Caption, update.MediaGroupId));
    }

    [Fact]
    public void Of_several_photo_sizes_the_largest_is_taken()
    {
        var update = BotApiUpdates.Parse("""
            {"update_id":15,"message":{"message_id":33,"from":{"id":5550001},"chat":{"id":5550001,"type":"private"},
            "photo":[{"file_id":"small","file_size":900},{"file_id":"large","file_size":90000},{"file_id":"middle","file_size":9000}]}}
            """)!;

        Assert.Equal(new IncomingFile("large", 90000, null, true), update.File);
    }

    [Fact]
    public void A_document_is_a_file_and_text_has_none()
    {
        var pdf = BotApiUpdates.Parse("""
            {"update_id":16,"message":{"message_id":34,"from":{"id":5550001},"chat":{"id":5550001,"type":"private"},
            "document":{"file_id":"5550001:2:0:def","file_unique_id":"","file_name":"receipt.pdf","mime_type":"?/?","file_size":1200}}}
            """)!;

        Assert.Equal(new IncomingFile("5550001:2:0:def", 1200, "receipt.pdf", false), pdf.File);
        Assert.Null(BotApiUpdates.Parse(Start)!.File);
    }

    [Fact]
    public void Button_data_may_fill_64_bytes_and_no_more()
    {
        static ChoiceKeyboard Button(string data) => new([[new Choice("Yes", data)]]);

        Assert.NotNull(BotApiUpdates.Markup(Button(new string('a', 64))));
        // Two bytes each in UTF-8.
        Assert.NotNull(BotApiUpdates.Markup(Button(new string('ب', 32))));
        Assert.Throws<InvalidOperationException>(() => BotApiUpdates.Markup(Button(new string('ب', 32) + "a")));
    }

    [Fact]
    public void Text_is_cut_to_what_one_message_holds()
    {
        var full = new string('a', 4096);

        Assert.Equal(full, BotApiUpdates.Fit(full));
        Assert.Equal(new string('a', 4095) + "…", BotApiUpdates.Fit(full + "a"));
        // A character of two units is not cut in half.
        Assert.Equal(new string('a', 4094) + "…", BotApiUpdates.Fit(new string('a', 4094) + "😀bc"));
    }

    [Theory]
    [InlineData("""{"update_id":3,"edited_message":{"message_id":4,"from":{"id":1},"chat":{"id":1,"type":"private"},"contact":{"phone_number":"989120000501","user_id":1}}}""")]
    [InlineData("""{"update_id":3,"pre_checkout_query":{"id":"1"}}""")]
    [InlineData("""{"message":{"text":"no update id"}}""")]
    [InlineData("{not json")]
    [InlineData("[]")]
    public void Other_kinds_and_bad_input_are_ignored(string json) =>
        Assert.Null(BotApiUpdates.Parse(json));

    [Fact]
    public void Forwarded_messages_and_group_chats_are_marked()
    {
        var forwarded = BotApiUpdates.Parse(OwnContact.Replace("\"date\":1797607768", "\"date\":1797607768,\"forward_date\":1797600000", StringComparison.Ordinal))!;
        var group = BotApiUpdates.Parse(Start.Replace("\"type\":\"private\"", "\"type\":\"group\"", StringComparison.Ordinal))!;

        Assert.True(forwarded.Forwarded);
        Assert.False(group.PrivateChat);
    }

    [Theory]
    [InlineData("[site](https://x.example)", "[site]\u200B(https://x.example)")]
    [InlineData("```[x]y```", "`\u200B``[x]y`\u200B``")]
    [InlineData("a_b_c *x* 1*2*3", "a_b_c *x* 1*2*3")]
    public void Link_and_instant_view_syntax_is_broken_but_text_stays(string text, string sent) =>
        Assert.Equal(sent, BotApiUpdates.Neutralise(text));

    [Fact]
    public void Keyboards_take_the_bot_api_shapes()
    {
        Assert.Equal("""{"keyboard":[[{"text":"Share","request_contact":true}]]}""", BotApiUpdates.Markup(new ContactRequestKeyboard("Share"))!.ToJsonString());
        Assert.Equal("""{"remove_keyboard":true}""", BotApiUpdates.Markup(new RemoveKeyboard())!.ToJsonString());
        Assert.Equal(
            """{"inline_keyboard":[[{"text":"Yes","callback_data":"a:1"},{"text":"Open","url":"https://hub.example/link"}]]}""",
            BotApiUpdates.Markup(new ChoiceKeyboard([[new Choice("Yes", "a:1"), new Choice("Open", Url: new Uri("https://hub.example/link"))]]))!.ToJsonString());
        Assert.Null(BotApiUpdates.Markup(null));
    }

    [Theory]
    [InlineData("989120000501", "+989120000501")]
    [InlineData("+989120000501", "+989120000501")]
    [InlineData("09120000501", "+989120000501")]
    [InlineData("12345", null)]
    [InlineData("", null)]
    public void Shared_numbers_are_read_in_the_accounts_form(string shared, string? normalized) =>
        Assert.Equal(normalized, PlatformBot.NormalizeShared(shared));

    [Fact]
    public void The_senders_user_name_is_read_when_there_is_one()
    {
        const string from = "\"from\":{\"id\":5550001,";
        const string named = "\"from\":{\"username\":\"sample_person\",\"id\":5550001,";

        Assert.Null(BotApiUpdates.Parse(Start)!.SenderHandle);
        Assert.Equal("sample_person", BotApiUpdates.Parse(Start.Replace(from, named, StringComparison.Ordinal))!.SenderHandle);
        Assert.Equal("sample_person", BotApiUpdates.Parse(Callback.Replace(from, named, StringComparison.Ordinal))!.SenderHandle);
    }
}
