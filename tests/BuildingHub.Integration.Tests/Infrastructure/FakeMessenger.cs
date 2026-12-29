using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using BuildingHub.Application.Messaging;
using BuildingHub.Domain.Platform;
using BuildingHub.Infrastructure.Messaging;

namespace BuildingHub.Integration.Tests.Infrastructure;

/// <summary>
/// A Bale channel that sends nothing: it parses updates with the real Bot API mapping and records what the bot sends,
/// so flows are tested against the real webhook, use cases and database (R-0021, step T.3b). Updates are built in the
/// shapes the spike recorded (docs/plan/spikes/m1t-3b-bale-bot.md), with synthetic IDs, names and numbers.
/// </summary>
public sealed class FakeMessenger : IMessengerChannel
{
    private long _updateId;

    public Messenger Messenger => Messenger.Bale;

    public ChannelCapabilities Capabilities { get; set; } = new(ContactSharing: true, Buttons: true, Editing: true);

    public ConcurrentQueue<OutgoingMessage> Sent { get; } = new();

    /// <summary>What the next sends answer; success by default.</summary>
    public Func<OutgoingMessage, ChannelResult<bool>> SendResult { get; set; } = _ => ChannelResult.Success(true);

    public IncomingUpdate? Parse(string json) => BotApiUpdates.Parse(json);

    public Task<ChannelResult<string>> GetBotUserNameAsync(CancellationToken cancellationToken) => Task.FromResult(ChannelResult.Success("sample_hub_bot"));

    public Task<ChannelResult<bool>> SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        // The real mapping refuses button data that is too long.
        BotApiUpdates.Markup(message.Keyboard);
        var result = SendResult(message);
        if (result.Ok)
        {
            Sent.Enqueue(message);
        }

        return Task.FromResult(result);
    }

    /// <summary>The messages the bot edited, with their IDs.</summary>
    public ConcurrentQueue<(long MessageId, OutgoingMessage Message)> Edited { get; } = new();

    public Task<ChannelResult<bool>> EditAsync(long messageId, OutgoingMessage message, CancellationToken cancellationToken)
    {
        BotApiUpdates.Markup(message.Keyboard);
        Edited.Enqueue((messageId, message));
        return Task.FromResult(ChannelResult.Success(true));
    }

    /// <summary>The content of files people sent, by file ID.</summary>
    public ConcurrentDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

    public Task<ChannelResult<byte[]>> DownloadFileAsync(IncomingFile file, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Task.FromResult(!Files.TryGetValue(file.FileId, out var content) ? ChannelResult.Failure<byte[]>("getFile: 400", permanent: true)
            : content.Length > maxBytes ? ChannelResult.Failure<byte[]>(ChannelResult.FileTooLarge, permanent: true)
            : ChannelResult.Success(content));
    }

    public Task AnswerCallbackAsync(string callbackId, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>The messages the bot deleted, as (chat, message).</summary>
    public ConcurrentQueue<(long ChatId, long MessageId)> Deleted { get; } = new();

    public Task DeleteMessageAsync(long chatId, long messageId, CancellationToken cancellationToken)
    {
        Deleted.Enqueue((chatId, messageId));
        return Task.CompletedTask;
    }

    public Task<ChannelResult<bool>> SetWebhookAsync(Uri url, CancellationToken cancellationToken) => Task.FromResult(ChannelResult.Success(true));

    public Task<ChannelResult<bool>> DeleteWebhookAsync(CancellationToken cancellationToken) => Task.FromResult(ChannelResult.Success(true));

    public Task<ChannelResult<IReadOnlyList<RawUpdate>>> GetUpdatesAsync(long offset, TimeSpan timeout, CancellationToken cancellationToken) =>
        Task.FromResult(ChannelResult.Success<IReadOnlyList<RawUpdate>>([]));

    /// <summary>The messages sent to <paramref name="chatId"/> so far, and forgets them.</summary>
    public List<OutgoingMessage> TakeFor(long chatId)
    {
        var all = new List<OutgoingMessage>();
        while (Sent.TryDequeue(out var message))
        {
            all.Add(message);
        }

        foreach (var other in all.Where(m => m.ChatId != chatId))
        {
            Sent.Enqueue(other);
        }

        return [.. all.Where(m => m.ChatId == chatId)];
    }

    public long NextUpdateId() => Interlocked.Increment(ref _updateId);

    /// <summary>A text message in the sender's private chat (chat ID equals user ID, as recorded).</summary>
    public string Text(long sender, string text, long? updateId = null, string chatType = "private") =>
        Message(sender, updateId, chatType, m => m["text"] = text);

    /// <summary>A contact card. Bale sends the number as <c>98…</c> without <c>+</c> (spike).</summary>
    public string Contact(long sender, string phone, long? cardUserId, bool forwarded = false) =>
        Message(sender, null, "private", m =>
        {
            var card = new JsonObject { ["phone_number"] = phone, ["first_name"] = "Sample" };
            if (cardUserId is { } id)
            {
                card["user_id"] = id;
            }

            m["contact"] = card;
            if (forwarded)
            {
                m["forward_date"] = 1797600000;
            }
        });

    /// <summary>A photo, in the sizes the messenger offers; the content is what the largest has in <see cref="Files"/>.</summary>
    public string Photo(long sender, string fileId, string? caption = null, string? album = null) => Message(sender, null, "private", m =>
    {
        m["photo"] = new JsonArray(new JsonObject { ["file_id"] = fileId + "-small", ["file_size"] = 900 }, new JsonObject { ["file_id"] = fileId, ["file_size"] = 90_000 });
        m["caption"] = caption;
        m["media_group_id"] = album;
    });

    /// <summary>A file. Bale says <c>?/?</c> for its type (spike of M4B step B.1).</summary>
    public string Document(long sender, string fileId, string name) =>
        Message(sender, null, "private", m => m["document"] = new JsonObject { ["file_id"] = fileId, ["file_name"] = name, ["mime_type"] = "?/?" });

    public string Callback(long sender, string data) => new JsonObject
    {
        ["update_id"] = NextUpdateId(),
        ["callback_query"] = new JsonObject
        {
            ["id"] = NextUpdateId().ToString(CultureInfo.InvariantCulture),
            ["from"] = new JsonObject { ["id"] = sender, ["is_bot"] = false, ["first_name"] = "Sample" },
            ["message"] = new JsonObject
            {
                ["message_id"] = 17,
                ["chat"] = new JsonObject { ["id"] = sender, ["type"] = "private" },
                ["text"] = "menu",
            },
            ["chat_instance"] = sender.ToString(CultureInfo.InvariantCulture),
            ["data"] = data,
        },
    }.ToJsonString();

    private string Message(long sender, long? updateId, string chatType, Action<JsonObject> fill)
    {
        var id = updateId ?? NextUpdateId();
        var message = new JsonObject
        {
            ["message_id"] = id + 1_000_000,
            ["from"] = new JsonObject { ["id"] = sender, ["is_bot"] = false, ["first_name"] = "Sample" },
            ["date"] = 1797607755,
            ["chat"] = new JsonObject { ["id"] = chatType == "private" ? sender : -1000 - sender, ["type"] = chatType },
        };
        fill(message);
        return new JsonObject { ["update_id"] = id, ["message"] = message }.ToJsonString();
    }
}
