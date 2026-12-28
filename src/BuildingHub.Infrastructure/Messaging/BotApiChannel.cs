using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildingHub.Application.Common;
using BuildingHub.Application.Messaging;
using BuildingHub.Domain.Platform;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Infrastructure.Messaging;

/// <summary>
/// The thin client over a Telegram-shaped Bot API (ADR 0018), with the differences the M1T step T.3b spike found for
/// Bale (docs/plan/spikes/m1t-3b-bale-bot.md): no secret header (the webhook's secret is a path segment), phone numbers
/// without <c>+</c>, no <c>parse_mode</c> and Markdown that a backslash cannot escape. The token and proxy come from the
/// platform settings, decrypted per scope; they never appear in errors or logs. Edits, downloads and limits follow the
/// M4B step B.1 spike (docs/plan/spikes/m4b-b1-bale-limits.md).
/// </summary>
public abstract class BotApiChannel(IAppDb db, IBotSecrets secrets, BotHttpClients clients) : IMessengerChannel
{
    /// <summary>The wait after a rate limit that does not say how long.</summary>
    private static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private (string Token, string? Proxy)? _connection;

    public abstract Messenger Messenger { get; }

    public ChannelCapabilities Capabilities { get; } = new(ContactSharing: true, Buttons: true, Editing: true);

    /// <summary>The API's address, without the <c>bot&lt;token&gt;</c> part.</summary>
    protected abstract Uri BaseUrl { get; }

    public IncomingUpdate? Parse(string json) => BotApiUpdates.Parse(json);

    public async Task<ChannelResult<string>> GetBotUserNameAsync(CancellationToken cancellationToken)
    {
        var result = await CallAsync("getMe", new { }, cancellationToken);
        return result.Ok ? ChannelResult.Success(result.Value?["username"]?.GetValue<string>() ?? "") : ChannelResult.Failure<string>(result.Error!);
    }

    public async Task<ChannelResult<bool>> SendAsync(OutgoingMessage message, CancellationToken cancellationToken) =>
        Done(await CallAsync("sendMessage", Body(message), cancellationToken));

    public async Task<ChannelResult<bool>> EditAsync(long messageId, OutgoingMessage message, CancellationToken cancellationToken)
    {
        var body = Body(message);
        body["message_id"] = messageId;
        return Done(await CallAsync("editMessageText", body, cancellationToken));
    }

    public async Task<ChannelResult<byte[]>> DownloadFileAsync(IncomingFile file, int maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Size > maxBytes)
        {
            return ChannelResult.Failure<byte[]>(ChannelResult.FileTooLarge, permanent: true);
        }

        var found = await CallAsync("getFile", new { file_id = file.FileId }, cancellationToken);
        if (!found.Ok)
        {
            return ChannelResult.Failure<byte[]>(found.Error!, found.Permanent, found.RetryAfter);
        }

        if (found.Value?["file_path"]?.GetValue<string>() is not { Length: > 0 } path)
        {
            return ChannelResult.Failure<byte[]>("getFile: no file_path");
        }

        var connection = (await ConnectionAsync(cancellationToken))!.Value;
        try
        {
            using var response = await clients.For(connection.Proxy).GetAsync(
                new Uri($"{BaseUrl}file/bot{connection.Token}/{path}"), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return ChannelResult.Failure<byte[]>(string.Create(CultureInfo.InvariantCulture, $"download: {(int)response.StatusCode}"));
            }

            // The size in the update is the sender's side of the story: the limit holds for what really arrives.
            await using var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var kept = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (kept.Length + read > maxBytes)
                {
                    return ChannelResult.Failure<byte[]>(ChannelResult.FileTooLarge, permanent: true);
                }

                kept.Write(buffer, 0, read);
            }

            return ChannelResult.Success(kept.ToArray());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested)
        {
            return ChannelResult.Failure<byte[]>($"download: {e.GetType().Name}");
        }
    }

    private static JsonObject Body(OutgoingMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var body = new JsonObject
        {
            ["chat_id"] = message.ChatId,
            ["text"] = BotApiUpdates.Fit(BotApiUpdates.Neutralise(message.Text)),
        };
        if (BotApiUpdates.Markup(message.Keyboard) is { } markup)
        {
            body["reply_markup"] = markup;
        }

        return body;
    }

    private static ChannelResult<bool> Done(ChannelResult<JsonNode?> result) =>
        result.Ok ? ChannelResult.Success(true) : ChannelResult.Failure<bool>(result.Error!, result.Permanent, result.RetryAfter);

    public async Task AnswerCallbackAsync(string callbackId, CancellationToken cancellationToken) =>
        await CallAsync("answerCallbackQuery", new { callback_query_id = callbackId }, cancellationToken);

    public async Task DeleteMessageAsync(long chatId, long messageId, CancellationToken cancellationToken) =>
        await CallAsync("deleteMessage", new { chat_id = chatId, message_id = messageId }, cancellationToken);

    public async Task<ChannelResult<bool>> SetWebhookAsync(Uri url, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(url);
        var result = await CallAsync("setWebhook", new { url = url.AbsoluteUri }, cancellationToken);
        return result.Ok ? ChannelResult.Success(true) : ChannelResult.Failure<bool>(result.Error!);
    }

    public async Task<ChannelResult<bool>> DeleteWebhookAsync(CancellationToken cancellationToken)
    {
        var result = await CallAsync("deleteWebhook", new { }, cancellationToken);
        return result.Ok ? ChannelResult.Success(true) : ChannelResult.Failure<bool>(result.Error!);
    }

    public async Task<ChannelResult<IReadOnlyList<RawUpdate>>> GetUpdatesAsync(long offset, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var result = await CallAsync("getUpdates", new { offset, limit = 100, timeout = (int)timeout.TotalSeconds }, cancellationToken);
        if (!result.Ok)
        {
            return ChannelResult.Failure<IReadOnlyList<RawUpdate>>(result.Error!, retryAfter: result.RetryAfter);
        }

        var updates = (result.Value as JsonArray ?? [])
            .OfType<JsonObject>()
            .Where(u => u["update_id"] is not null)
            .Select(u => new RawUpdate(u["update_id"]!.GetValue<long>(), u.ToJsonString()))
            .ToList();
        return ChannelResult.Success<IReadOnlyList<RawUpdate>>(updates);
    }

    private async Task<ChannelResult<JsonNode?>> CallAsync(string method, object body, CancellationToken cancellationToken)
    {
        var connection = await ConnectionAsync(cancellationToken);
        if (connection is null)
        {
            return ChannelResult.Failure<JsonNode?>("not configured");
        }

        try
        {
            var client = clients.For(connection.Value.Proxy);
            // Not new Uri(BaseUrl, relative): the token's colon would make "bot<id>:" the scheme of another address.
            using var response = await client.PostAsJsonAsync(new Uri($"{BaseUrl}bot{connection.Value.Token}/{method}"), body, Json, cancellationToken);
            var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (answer?["ok"]?.GetValue<bool>() == true)
            {
                return ChannelResult.Success(answer["result"]);
            }

            var code = answer?["error_code"]?.GetValue<int>() ?? (int)response.StatusCode;
            var description = answer?["description"]?.GetValue<string>() ?? "";
            TimeSpan? retryAfter = answer?["parameters"]?["retry_after"]?.GetValue<int>() is { } seconds ? TimeSpan.FromSeconds(seconds) : null;
            if (code == (int)HttpStatusCode.TooManyRequests)
            {
                retryAfter ??= DefaultRetryAfter;
            }

            // 403: the person never started the bot, or blocked it; 400: the chat does not exist; 404: the message to
            // edit or delete is gone (spike findings). Elsewhere a 404 can mean a wrong token, which is worth a retry.
            var permanent = code is (int)HttpStatusCode.Forbidden or (int)HttpStatusCode.BadRequest
                || (code == (int)HttpStatusCode.NotFound && method is "editMessageText" or "deleteMessage");
            return ChannelResult.Failure<JsonNode?>(
                string.Create(CultureInfo.InvariantCulture, $"{method}: {code} {description}"),
                permanent,
                retryAfter);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !cancellationToken.IsCancellationRequested)
        {
            // The exception's message is left out: it could carry the address, which holds the token.
            return ChannelResult.Failure<JsonNode?>($"{method}: {e.GetType().Name}");
        }
    }

    private async Task<(string Token, string? Proxy)?> ConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is null)
        {
            var settings = await db.PlatformSettings.AsNoTracking()
                .Select(s => new { s.BotMessenger, s.BotTokenProtected, s.BotProxyProtected })
                .SingleAsync(cancellationToken);
            if (settings.BotMessenger != Messenger || secrets.Unprotect(settings.BotTokenProtected) is not { } token)
            {
                return null;
            }

            _connection = (token, secrets.Unprotect(settings.BotProxyProtected));
        }

        return _connection;
    }
}

/// <summary>Bale's Bot API (owner's decision: the platform bot is on Bale first).</summary>
public sealed class BaleChannel(IAppDb db, IBotSecrets secrets, BotHttpClients clients) : BotApiChannel(db, secrets, clients)
{
    public override Messenger Messenger => Messenger.Bale;

    protected override Uri BaseUrl { get; } = new("https://tapi.bale.ai/");
}
