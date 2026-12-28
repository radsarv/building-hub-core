using System.Collections.Concurrent;
using System.Net;
using System.Text;
using BuildingHub.Application.Messaging;
using BuildingHub.Contracts.Messaging;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.Platform;
using BuildingHub.Infrastructure.Messaging;
using BuildingHub.Integration.Tests.Access;
using BuildingHub.Integration.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildingHub.Integration.Tests.Messaging;

/// <summary>The real Bale adapter against answers in the shapes the spikes recorded (docs/plan/spikes/m4b-b1-bale-limits.md):
/// edits, messages that are gone, rate limits and downloads (M4B step B.2).</summary>
public sealed class BaleChannelTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string Token = "123456:sample-token";
    private readonly FakeBale _bale = new();
    private AppHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await AppHost.StartAsync(database, services: services =>
        {
            services.RemoveAll<BotHttpClients>();
            services.AddSingleton(_ => new BotHttpClients(_ => _bale));
        });
        await SetupData.RunAsync(_host);
        using var admin = await StaffAccounts.SignInAsync(_host, "admin", SetupData.AdminPassword);
        await admin.PostOkAsync<BotSettingsResponse>("platform/bot", new UpdateBotSettingsRequest(Token, null));
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task An_answer_replaces_the_message_or_is_sent_anew_when_that_is_gone()
    {
        var message = new OutgoingMessage(7, "Approved");
        Assert.True((await WithChannelAsync(c => c.EditOrSendAsync(17, message, CancellationToken.None))).Ok);
        var edit = Assert.Single(_bale.Take());
        Assert.Equal($"https://tapi.bale.ai/bot{Token}/editMessageText", edit.Url);
        // Without reply_markup the buttons go.
        Assert.Equal("""{"chat_id":7,"text":"Approved","message_id":17}""", edit.Body);

        _bale.Answers["editMessageText"] = (HttpStatusCode.NotFound, """{"ok":false,"error_code":404,"description":"Not Found: message not found"}""");
        Assert.True((await WithChannelAsync(c => c.EditOrSendAsync(17, message, CancellationToken.None))).Ok);
        Assert.Equal(["editMessageText", "sendMessage"], _bale.Take().Select(r => r.Method));

        Assert.True((await WithChannelAsync(c => c.EditOrSendAsync(null, message, CancellationToken.None))).Ok);
        Assert.Equal(["sendMessage"], _bale.Take().Select(r => r.Method));
    }

    [Fact]
    public async Task A_404_is_final_for_an_edit_and_retried_for_a_notice()
    {
        var gone = (HttpStatusCode.NotFound, """{"ok":false,"error_code":404,"description":"Not Found"}""");
        _bale.Answers["editMessageText"] = gone;
        _bale.Answers["sendMessage"] = gone;

        Assert.True((await WithChannelAsync(c => c.EditAsync(17, new OutgoingMessage(7, "x"), CancellationToken.None))).Permanent);
        Assert.False((await WithChannelAsync(c => c.SendAsync(new OutgoingMessage(7, "x"), CancellationToken.None))).Permanent);
    }

    [Theory]
    [InlineData("""{"ok":false,"error_code":429,"description":"Too Many Requests","parameters":{"retry_after":7}}""", 7)]
    [InlineData("""{"ok":false,"error_code":429,"description":"Too Many Requests"}""", 30)]
    public async Task A_rate_limit_always_says_how_long_to_wait(string answer, int seconds)
    {
        _bale.Answers["sendMessage"] = (HttpStatusCode.TooManyRequests, answer);
        var sent = await WithChannelAsync(c => c.SendAsync(new OutgoingMessage(7, "x"), CancellationToken.None));

        Assert.Equal((false, false, (TimeSpan?)TimeSpan.FromSeconds(seconds)), (sent.Ok, sent.Permanent, sent.RetryAfter));
        Assert.DoesNotContain("sample-token", sent.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_file_is_downloaded_up_to_the_limit_whatever_its_stated_size()
    {
        _bale.Answers["getFile"] = (HttpStatusCode.OK, """{"ok":true,"result":{"file_id":"f1","file_path":"files/f1","file_size":10}}""");
        _bale.File = [.. Enumerable.Range(0, 10).Select(i => (byte)i)];

        var file = await WithChannelAsync(c => c.DownloadFileAsync(new IncomingFile("f1", 10, null, false), 10, CancellationToken.None));
        Assert.Equal(_bale.File, file.Value);
        Assert.Equal(["getFile", "files/f1"], _bale.Take().Select(r => r.Method));

        // The stated size is over the limit: nothing is asked of the messenger.
        var stated = await WithChannelAsync(c => c.DownloadFileAsync(new IncomingFile("f1", 11, null, false), 10, CancellationToken.None));
        Assert.Equal((ChannelResult.FileTooLarge, true), (stated.Error, stated.Permanent));
        Assert.Empty(_bale.Take());

        // No size stated, or a wrong one: the download stops at the limit.
        var arrived = await WithChannelAsync(c => c.DownloadFileAsync(new IncomingFile("f1", null, null, false), 9, CancellationToken.None));
        Assert.Equal(ChannelResult.FileTooLarge, arrived.Error);
    }

    [Fact]
    public async Task A_rate_limit_holds_back_every_waiting_notice()
    {
        var now = _host.Clock.GetUtcNow();
        await _host.WithDbAsync(async db =>
        {
            // More than one batch, so that the rest does not go on in the next one.
            for (var i = 0; i < Outbox.BatchSize + 5; i++)
            {
                db.OutboundMessages.Add(OutboundMessage.Queue(Messenger.Bale, 7_100_000 + i, "notice", now));
            }

            return await db.SaveChangesAsync();
        });
        _bale.Answers["sendMessage"] = (HttpStatusCode.TooManyRequests, """{"ok":false,"error_code":429,"description":"Too Many Requests","parameters":{"retry_after":60}}""");

        Assert.Equal(1, await SendDueAsync());
        Assert.Equal(0, await SendDueAsync());
        Assert.Single(_bale.Take());
        Assert.Equal(1, await _host.WithDbAsync(db => db.OutboundMessages.SumAsync(m => m.Attempts)));

        _bale.Answers.Clear();
        _host.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal((Outbox.BatchSize, 5, 0), (await SendDueAsync(), await SendDueAsync(), await SendDueAsync()));
        Assert.Equal(Outbox.BatchSize + 5, await _host.WithDbAsync(db => db.OutboundMessages.CountAsync(m => m.Status == OutboundStatus.Sent)));
    }

    private async Task<T> WithChannelAsync<T>(Func<IMessengerChannel, Task<T>> work)
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MessengerChannels>().For(Messenger.Bale)!);
    }

    private async Task<int> SendDueAsync()
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<Outbox>().SendDueAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Answers as Bale's API would and keeps what was asked. <c>Method</c> is the last part of the address, or
    /// the file's path.</summary>
    private sealed class FakeBale : HttpMessageHandler
    {
        private readonly ConcurrentQueue<(string Url, string Method, string Body)> _requests = new();

        public ConcurrentDictionary<string, (HttpStatusCode Status, string Body)> Answers { get; } = new(StringComparer.Ordinal);

        public byte[] File { get; set; } = [];

        public List<(string Url, string Method, string Body)> Take()
        {
            var taken = new List<(string, string, string)>();
            while (_requests.TryDequeue(out var request))
            {
                taken.Add(request);
            }

            return taken;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            const string files = $"https://tapi.bale.ai/file/bot{Token}/";
            if (url.StartsWith(files, StringComparison.Ordinal))
            {
                _requests.Enqueue((url, url[files.Length..], body));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(File) };
            }

            var method = url[(url.LastIndexOf('/') + 1)..];
            _requests.Enqueue((url, method, body));
            var (status, answer) = Answers.TryGetValue(method, out var given) ? given : (HttpStatusCode.OK, """{"ok":true,"result":{}}""");
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }
}
