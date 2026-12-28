using BuildingHub.Application.Alerting;
using BuildingHub.Application.Common;
using BuildingHub.Domain.Messaging;
using BuildingHub.Infrastructure.Email;
using Microsoft.Extensions.Options;

namespace BuildingHub.Infrastructure.Alerting;

/// <summary>Alerts by email to <c>Alerting:Email:To</c>.</summary>
internal sealed class EmailAlertSink(AlertingOptions options, IOptions<EmailOptions> email, EmailOutbox queue) : IAlertSink
{
    public bool Enabled => options.EmailTo.Count > 0 && email.Value.IsConfigured;

    public Task QueueAsync(Alert alert, CancellationToken cancellationToken)
    {
        foreach (var recipient in options.EmailTo)
        {
            queue.TryEnqueue(new EmailMessage(recipient, alert.Title, alert.Body));
        }

        return Task.CompletedTask;
    }
}

/// <summary>Alerts to a messenger channel through the platform bot and its outbox (R-0021 FR-13), so they are retried and
/// their refusals are visible like any other notice.</summary>
internal sealed class MessengerAlertSink(AlertingOptions options, IAppDb db, TimeProvider clock) : IAlertSink
{
    public bool Enabled => options.Messenger is not null;

    public Task QueueAsync(Alert alert, CancellationToken cancellationToken)
    {
        db.OutboundMessages.Add(OutboundMessage.Queue(options.Messenger!.Value, options.ChatId, $"{alert.Title}\n\n{alert.Body}", clock.GetUtcNow()));
        return db.SaveAsync(cancellationToken);
    }
}
