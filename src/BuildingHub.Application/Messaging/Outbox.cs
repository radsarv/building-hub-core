using BuildingHub.Application.Common;
using BuildingHub.Contracts.Messaging;
using BuildingHub.Domain.Messaging;
using BuildingHub.Domain.Platform;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Application.Messaging;

/// <summary>
/// Sends the notices waiting in <c>Messaging.OutboundMessage</c> (ADR 0018): oldest first, a few at a time, each
/// attempt saved before the next so a crash never sends one twice in a row. A refusal for good (a chat that never
/// started the bot, or blocked it: 403) gives up; a rate limit holds back every message to that messenger for its
/// <c>retry_after</c>, because the limit is the bot's and not the chat's; other failures retry with growing delays
/// (<see cref="OutboundMessage.MarkFailed"/>). Run by a worker, and by tests.
/// </summary>
public sealed class Outbox(IAppDb db, MessengerChannels channels, TimeProvider clock)
{
    public const int BatchSize = 20;

    /// <summary>Sends what is due and returns how many messages were tried.</summary>
    public async Task<int> SendDueAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var due = await db.OutboundMessages
            .Where(m => m.Status == OutboundStatus.Pending && m.NextAttemptAt <= now)
            .OrderBy(m => m.NextAttemptAt).ThenBy(m => m.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        var limited = new HashSet<Messenger>();
        var tried = 0;
        foreach (var message in due)
        {
            if (limited.Contains(message.Messenger))
            {
                continue;
            }

            tried++;
            TimeSpan? wait = null;
            var channel = channels.For(message.Messenger);
            if (channel is null)
            {
                message.MarkFailed(clock.GetUtcNow(), "no adapter", permanent: true, retryAfter: null);
            }
            else
            {
                var sent = await channel.SendAsync(new OutgoingMessage(message.ChatId, message.Text ?? ""), cancellationToken);
                if (sent.Ok)
                {
                    message.MarkSent(clock.GetUtcNow());
                }
                else
                {
                    message.MarkFailed(clock.GetUtcNow(), sent.Error ?? "unknown", sent.Permanent, sent.RetryAfter);
                    wait = sent.RetryAfter;
                }
            }

            await db.SaveAsync(cancellationToken);
            if (wait is { } pause)
            {
                limited.Add(message.Messenger);
                await HoldBackAsync(message.Messenger, clock.GetUtcNow() + pause, cancellationToken);
            }
        }

        return tried;
    }

    /// <summary>Waiting messages to <paramref name="messenger"/> become due at <paramref name="until"/>, without counting
    /// an attempt.</summary>
    private Task<int> HoldBackAsync(Messenger messenger, DateTimeOffset until, CancellationToken cancellationToken) =>
        db.OutboundMessages
            .Where(m => m.Messenger == messenger && m.Status == OutboundStatus.Pending && m.NextAttemptAt < until)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.NextAttemptAt, until), cancellationToken);
}

/// <summary>What became of the bot's notices in the last <see cref="Days"/> days, for the administrator (M4B step B.2):
/// counts and the messenger's reasons, without chats or texts. Many refusals for its rate limit mean that the bot needs
/// Bale's business API (spike of M4B step B.1).</summary>
public sealed class OutboxReport(IAppDb db, TimeProvider clock)
{
    /// <summary>As long as <see cref="Jobs.OutboxCleanupJob"/> keeps a finished message.</summary>
    public const int Days = 30;

    private const int MaxReasons = 20;

    public async Task<BotOutboxResponse> GetAsync(CancellationToken cancellationToken)
    {
        var since = clock.GetUtcNow().AddDays(-Days);
        var messages = db.OutboundMessages.AsNoTracking();
        var waiting = messages.Where(m => m.Status == OutboundStatus.Pending);
        var failed = messages.Where(m => m.Status == OutboundStatus.Failed && m.ModifiedAt >= since);
        var reasons = await failed
            .GroupBy(m => m.LastError)
            .Select(g => new { Reason = g.Key, Count = g.Count(), LastAt = g.Max(m => m.ModifiedAt) })
            .OrderByDescending(r => r.Count).ThenBy(r => r.Reason)
            .Take(MaxReasons)
            .ToListAsync(cancellationToken);
        return new BotOutboxResponse(
            Days,
            await messages.CountAsync(m => m.Status == OutboundStatus.Sent && m.SentAt >= since, cancellationToken),
            await waiting.CountAsync(cancellationToken),
            await waiting.MinAsync(m => (DateTimeOffset?)m.CreatedAt, cancellationToken),
            await failed.CountAsync(cancellationToken),
            [.. reasons.Select(r => new BotOutboxFailure(r.Reason ?? "", r.Count, r.LastAt!.Value))]);
    }
}
