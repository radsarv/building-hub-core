#:property PublishAot=false
// Probes a Bale test bot for the M4B step B.1 spike: what the spike of step T.3b (BaleProbe.cs) left open about
// button callbacks, editing and deleting messages, file downloads and rate limits. It guides one person through the
// checks in the chat and writes what it observed. The report holds no names, numbers, IDs, texts of the person or the
// token; raw updates are not kept. Use a bot that nothing else uses: polling takes its updates.
//
// Usage: dotnet run build/tools/BaleLimitsProbe.cs -- --token-file <path> --report <path> [--burst <1-100>] [--only <sections>] [--api <url>]
//   --only   some of callbacks,answers,edits,files,rates, separated by commas (default: all).
//   --burst  the most messages sent in one go for the rate limit (default 60); it stops at the first refusal.
//   --api    another address of the API, for a trial against a local fake.

using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

string? tokenFile = null;
string? reportFile = null;
var api = "https://tapi.bale.ai";
var burst = 60;
var only = "callbacks,answers,edits,files,rates";
for (var i = 0; i + 1 < args.Length; i += 2)
{
    switch (args[i])
    {
        case "--token-file": tokenFile = args[i + 1]; break;
        case "--report": reportFile = args[i + 1]; break;
        case "--burst": burst = Math.Clamp(int.Parse(args[i + 1], CultureInfo.InvariantCulture), 1, 100); break;
        case "--only": only = args[i + 1]; break;
        case "--api": api = args[i + 1].TrimEnd('/'); break;
    }
}

if (tokenFile is null || reportFile is null)
{
    Console.Error.WriteLine("Usage: dotnet run build/tools/BaleLimitsProbe.cs -- --token-file <path> --report <path> [--burst <1-100>] [--only <sections>] [--api <url>]");
    return 2;
}

var token = File.ReadAllText(tokenFile).Trim();
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
var pending = new Queue<JsonNode>();
long offset = 0;
long chat = 0;

var me = await Call("getMe");
if (!me.Ok)
{
    Console.Error.WriteLine($"The token does not work: {me}");
    return 1;
}

var webhook = await Call("getWebhookInfo");
if (!string.IsNullOrEmpty(webhook.Result?["url"]?.ToString()))
{
    Console.Error.WriteLine("This bot has a webhook, so an installation may be using it. Use another bot, or remove the webhook first.");
    return 1;
}

// Only the person who opens this link is answered: anybody can find a bot.
var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
Console.WriteLine($"Open on the phone: https://ble.ir/{me.Result?["username"]}?start={code}");
while (chat == 0)
{
    var update = await Next(TimeSpan.FromMinutes(30));
    if (update is null)
    {
        Console.Error.WriteLine("Nobody opened the link.");
        return 1;
    }

    if (update["message"]?["text"]?.ToString() == $"/start {code}" && update["message"]?["chat"]?["type"]?.ToString() == "private")
    {
        chat = update["message"]!["chat"]!["id"]!.GetValue<long>();
    }
}

Report($"# Bale limits probe, {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC");
foreach (var (name, section) in new (string, Func<Task>)[]
{
    ("callbacks", Callbacks), ("answers", AnswerTimes), ("edits", EditsAndDeletes), ("files", Files), ("rates", Rates),
})
{
    if (only.Split(',').Contains(name))
    {
        await section();
    }
}

await Send("Finished. Thank you! You can close the chat.");
Report("Finished");
return 0;

async Task Callbacks()
{
    Report("## Callbacks");
    foreach (var (name, data) in new[] { ("64 bytes", new string('a', 64)), ("65 bytes", new string('a', 65)), ("Persian, 64 bytes", new string('ب', 32)) })
    {
        var sent = await Send($"Button with data of {name}: press it if you see it, or nothing for 20 seconds", Buttons(("Press", data)));
        Report($"callback data {name}: send {sent}");
        if (sent.Ok)
        {
            var pressed = await Press(TimeSpan.FromSeconds(20));
            await Answer(pressed, null, false);
            Report($"callback data {name}: arrived whole={(pressed is null ? "not pressed" : pressed["data"]?.ToString() == data)}");
        }
    }

    foreach (var (name, alert) in new[] { ("a note at the top", false), ("a box to close", true) })
    {
        await Send($"Press the button and look for {name}", Buttons(("Press", "show")));
        var pressed = await Press(TimeSpan.FromMinutes(5));
        var id = pressed?["id"]?.ToString();
        Report($"answer with text, show_alert={alert}: {await Answer(pressed, "This is the answer", alert)}; id length {id?.Length}, begins with 1 (old client): {id?.StartsWith('1')}");
        await Task.Delay(TimeSpan.FromSeconds(4));
        Report($"  seen by the person: {await Ask($"Did you see {name}?")}");
    }

    await Send("Now press this button five times, as fast as you can. The answer comes after 20 seconds.", Buttons(("Press 5 times", "many")));
    var first = await Press(TimeSpan.FromMinutes(5));
    var presses = new List<JsonNode?> { first };
    var until = Stopwatch.StartNew();
    while (until.Elapsed < TimeSpan.FromSeconds(20))
    {
        if (await Press(TimeSpan.FromSeconds(20) - until.Elapsed) is { } more)
        {
            presses.Add(more);
        }
    }

    var ids = presses.Select(p => p?["id"]?.ToString()).Distinct().Count();
    Report($"five fast presses, unanswered: {presses.Count} updates, {ids} different ids");
    Report($"answer after 20 seconds: {await Answer(first, "late", false)}; the same id again: {await Answer(first, "again", false)}");
    Report($"answer to an unknown id: {await Call("answerCallbackQuery", new { callback_query_id = "123456789" })}");
    Report($"  button usable while it waited: {await Ask("While it waited, could you still press the button?")}");

    await Send("If this chat has an OLD message with a button (from another day), press that button now. Otherwise press Skip.", Buttons(("Skip", "skip")));
    var old = await Press(TimeSpan.FromMinutes(5));
    if (old is not null && old["data"]?.ToString() != "skip")
    {
        var message = old["message"];
        var sentAt = message?["date"]?.GetValue<long>() ?? 0;
        var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(sentAt);
        var messageId = message?["message_id"]?.GetValue<long>() ?? 0;
        Report($"button of an old message (sent {age.TotalHours:F0} hours ago by its date): answer {await Answer(old, "old", false)}");
        Report($"  edit it: {await Edit(messageId, "An old message, edited")}; delete it: {await Delete(messageId)}");
    }
    else
    {
        await Answer(old, null, false);
        Report("button of an old message: skipped");
    }
}

// How long after a press its answer is still accepted.
async Task AnswerTimes()
{
    Report("## Time to answer a press");
    foreach (var seconds in new[] { 0, 3, 6, 10, 15 })
    {
        await Send($"Press once. The answer comes after {seconds} seconds.", Buttons(("Press", "wait")));
        var pressed = await Press(TimeSpan.FromMinutes(5));
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        Report($"answer after {seconds} seconds: {await Answer(pressed, $"Answered after {seconds}", false)}");
    }

    Report($"  short notes seen by the person: {await Ask("Did you see any short note 'Answered after ...' on the screen?")}");
}

async Task EditsAndDeletes()
{
    Report("## Edits and deletes");
    var buttons = Buttons(("One", "1"), ("Two", "2"));
    var id = (await Send("Edit check", buttons)).MessageId;
    Report($"edit with the same text and buttons: {await Edit(id, "Edit check", buttons)}");
    Report($"edit with another text, no reply_markup: {await Edit(id, "Edit check: are there buttons under this?")}");
    Report($"  buttons still there: {await Ask("Does the message 'Edit check' above still have buttons One and Two?")}");
    id = (await Send("Markup check", buttons)).MessageId;
    Report($"editMessageReplyMarkup to no buttons: {await Call("editMessageReplyMarkup", new { chat_id = chat, message_id = id, reply_markup = Buttons() })}");
    Report($"  buttons gone: {await Ask("Does the message 'Markup check' above have NO buttons now?")}");
    Report($"send 4096 characters: {await Send(new string('x', 4096))}; 4097: {await Send(new string('x', 4097))}");
    id = (await Send("This is deleted at once")).MessageId;
    Report($"delete: {await Delete(id)}; again: {await Delete(id)}; edit it after: {await Edit(id, "gone")}");
    Report($"delete a message that never was: {await Delete(999_999_999)}");
}

async Task Files()
{
    Report("## Files");
    const int mebibyte = 1024 * 1024;
    await Send("Now files. First the bot sends three large test files itself; this can take a few minutes.");
    foreach (var size in new[] { 5 * mebibyte, 20 * mebibyte, (20 * mebibyte) + 1 })
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(RandomNumberGenerator.GetBytes(size));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(new StringContent(chat.ToString(CultureInfo.InvariantCulture)), "chat_id");
        form.Add(content, "document", "probe.bin");
        var sent = await Request("sendDocument", form);
        Report($"sendDocument {size} bytes: {sent}");
        if (sent.Result?["document"] is { } document)
        {
            await Download($"  its download, {size} bytes", document);
        }

        await Delete(sent.MessageId);
    }

    foreach (var wanted in new[]
    {
        "a PHOTO from the gallery, with a caption", "the same photo as a FILE", "TWO photos at once", "a PDF",
        "a file LARGER than 20 MB",
    })
    {
        await Send($"Send {wanted}. It may be any picture or file that is not private. Or press Skip.", Buttons(("Skip", "skip")));
        var wait = TimeSpan.FromMinutes(5);
        while (await Next(wait) is { } update)
        {
            if (update["callback_query"] is { } skip)
            {
                await Answer(skip, null, false);
                if (wait == TimeSpan.FromMinutes(5))
                {
                    Report($"{wanted}: skipped");
                }

                break;
            }

            if (update["message"] is not { } message || (message["document"] ?? message["photo"]?.AsArray().LastOrDefault()) is not { } file)
            {
                continue;
            }

            var sizes = message["photo"]?.AsArray().Select(p => $"{p?["width"]}x{p?["height"]}, {p?["file_size"] ?? "no size"}");
            Report($"{wanted}: fields {string.Join(",", message.AsObject().Select(p => p.Key))}; photo sizes [{string.Join("; ", sizes ?? [])}]; "
                + $"document mime={message["document"]?["mime_type"]} size={message["document"]?["file_size"]} name present={message["document"]?["file_name"] is not null}");
            await Download("  its download", file);
            wait = TimeSpan.FromSeconds(8); // for a second photo of the same press
        }
    }
}

async Task Rates()
{
    Report("## Rate limits");
    await Send($"Last check: up to {burst} short messages at once. Mute the chat if you like, then press Start.", Buttons(("Start", "go")));
    await Answer(await Press(TimeSpan.FromMinutes(5)), null, false);

    var sent = new List<long>();
    await Repeat("sendMessage, one after the other", burst, async n =>
    {
        var result = await Send($"{n}");
        sent.Add(result.MessageId);
        return result;
    });

    var clock = Stopwatch.StartNew();
    var together = await Task.WhenAll(Enumerable.Range(1, 10).Select(n => Send($"together {n}")));
    sent.AddRange(together.Select(t => t.MessageId));
    Report($"10 sendMessage at the same time: {together.Count(t => t.Ok)} accepted in {clock.Elapsed.TotalSeconds:F1} s; refusals: {string.Join(" | ", together.Where(t => !t.Ok).Select(t => t.ToString()).Distinct())}");

    var edited = (await Send("edit 0")).MessageId;
    await Repeat("editMessageText of one message", 30, n => Edit(edited, $"edit {n}"));
    var toDelete = new Queue<long>(sent.Where(id => id > 0));
    await Repeat("deleteMessage", toDelete.Count, _ => Delete(toDelete.Dequeue()));
}

// Calls until the count or the first refusal, then waits as told (at most two minutes) and tries once more.
async Task Repeat(string name, int count, Func<int, Task<Outcome>> call)
{
    var clock = Stopwatch.StartNew();
    for (var n = 1; n <= count; n++)
    {
        var result = await call(n);
        if (result.Ok)
        {
            continue;
        }

        Report($"{name}: refused at {n} after {clock.Elapsed.TotalSeconds:F1} s: {result}");
        await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(result.RetryAfter ?? 30, 1, 120)));
        if (n < count)
        {
            Report($"  after waiting: {await call(n + 1)}");
        }

        return;
    }

    Report($"{name}: {count} accepted in {clock.Elapsed.TotalSeconds:F1} s, no refusal");
}

async Task Download(string name, JsonNode file)
{
    var got = await Call("getFile", new { file_id = file["file_id"]!.ToString() });
    if (got.Result?["file_path"]?.ToString() is not { } path)
    {
        Report($"{name}: getFile {got}");
        return;
    }

    var clock = Stopwatch.StartNew();
    try
    {
        using var response = await http.GetAsync(new Uri($"{api}/file/bot{token}/{path}"), HttpCompletionOption.ResponseHeadersRead);
        using var stream = await response.Content.ReadAsStreamAsync();
        // At most the first mebibyte: the limit shows before that, and a slow line needs minutes for a large file.
        var start = new byte[1024 * 1024];
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var read = await stream.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, stop.Token);
        Report($"{name}: getFile ok, file_size={got.Result?["file_size"]}; HTTP {(int)response.StatusCode}, Content-Length {response.Content.Headers.ContentLength?.ToString(CultureInfo.InvariantCulture) ?? "none"}, "
            + $"first {read} bytes in {clock.Elapsed.TotalSeconds:F1} s, type {response.Content.Headers.ContentType}, begins {Convert.ToHexString(start.AsSpan(0, Math.Min(4, read)))}");
    }
    catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
    {
        Report($"{name}: download failed, {e.GetType().Name}");
    }
}

async Task<string> Ask(string question)
{
    await Send(question, Buttons(("Yes", "yes"), ("No", "no")));
    while (await Press(TimeSpan.FromMinutes(5)) is { } pressed)
    {
        await Answer(pressed, null, false);
        if (pressed["data"]?.ToString() is "yes" or "no")
        {
            return pressed["data"]!.ToString();
        }
    }

    return "no answer";
}

async Task<JsonNode?> Press(TimeSpan wait)
{
    var clock = Stopwatch.StartNew();
    while (clock.Elapsed < wait && await Next(wait - clock.Elapsed) is { } update)
    {
        if (update["callback_query"] is { } pressed)
        {
            return pressed;
        }
    }

    return null;
}

// The next update of this chat (of any chat until the link was opened), or null when none came in time.
async Task<JsonNode?> Next(TimeSpan wait)
{
    var clock = Stopwatch.StartNew();
    while (true)
    {
        while (pending.TryDequeue(out var update))
        {
            var from = (update["message"] ?? update["callback_query"]?["message"])?["chat"]?["id"]?.GetValue<long>();
            if (chat == 0 || from == chat)
            {
                return update;
            }
        }

        var left = wait - clock.Elapsed;
        if (left <= TimeSpan.Zero)
        {
            return null;
        }

        var got = await Call("getUpdates", new { offset, limit = 100, timeout = (int)Math.Clamp(Math.Ceiling(left.TotalSeconds), 1, 30) });
        if (!got.Ok)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        foreach (var update in (got.Result as JsonArray ?? []).OfType<JsonNode>())
        {
            offset = Math.Max(offset, update["update_id"]!.GetValue<long>() + 1);
            pending.Enqueue(update);
        }
    }
}

Task<Outcome> Send(string text, object? markup = null) =>
    markup is null ? Call("sendMessage", new { chat_id = chat, text }) : Call("sendMessage", new { chat_id = chat, text, reply_markup = markup });

Task<Outcome> Edit(long id, string text, object? markup = null) =>
    markup is null
        ? Call("editMessageText", new { chat_id = chat, message_id = id, text })
        : Call("editMessageText", new { chat_id = chat, message_id = id, text, reply_markup = markup });

Task<Outcome> Delete(long id) => Call("deleteMessage", new { chat_id = chat, message_id = id });

async Task<string> Answer(JsonNode? pressed, string? text, bool alert) => pressed is null
    ? "not pressed"
    : (await Call("answerCallbackQuery", new { callback_query_id = pressed["id"]!.ToString(), text = text ?? "", show_alert = alert })).ToString();

static object Buttons(params (string Text, string Data)[] buttons) => new
{
    inline_keyboard = buttons.Length == 0 ? [] : new[] { buttons.Select(b => new { text = b.Text, callback_data = b.Data }).ToArray() },
};

async Task<Outcome> Call(string method, object? body = null)
{
    using var content = JsonContent.Create(body ?? new { });
    return await Request(method, content);
}

async Task<Outcome> Request(string method, HttpContent content)
{
    try
    {
        using var response = await http.PostAsync(new Uri($"{api}/bot{token}/{method}"), content);
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync());
        return new Outcome(
            answer?["ok"]?.GetValue<bool>() == true,
            answer?["result"],
            (int)response.StatusCode,
            $"{answer?["error_code"]} {answer?["description"]}",
            answer?["parameters"]?["retry_after"]?.GetValue<int>());
    }
    catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
    {
        // Only the kind: the message could carry the address, which holds the token.
        return new Outcome(false, null, 0, e.GetType().Name, null);
    }
}

void Report(string line)
{
    Console.WriteLine(line);
    File.AppendAllText(reportFile, line + "\n", Encoding.UTF8);
}

internal sealed record Outcome(bool Ok, JsonNode? Result, int Status, string Error, int? RetryAfter)
{
    public long MessageId => (Result as JsonObject)?["message_id"]?.GetValue<long>() ?? 0;

    public override string ToString() => Ok ? "ok" : $"HTTP {Status}: {Error}, retry_after={RetryAfter?.ToString(CultureInfo.InvariantCulture) ?? "none"}";
}
