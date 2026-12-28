using System.Globalization;
using BuildingHub.Domain.Platform;
using Microsoft.Extensions.Configuration;
using MimeKit;

namespace BuildingHub.Infrastructure.Alerting;

/// <summary>Where operations alerts go (<c>Alerting</c>, R-0019 FR-3, docs/deployment/README.md), read once at start-up;
/// a wrong value stops the app there (CONF rules), because a lost alert would not be noticed. Nothing set means no
/// alerts.</summary>
public sealed class AlertingOptions
{
    public const string Section = "Alerting";

    public AlertingOptions(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(Section);
        EmailTo = [.. section.GetSection("Email:To").GetChildren().Select(c => c.Value?.Trim() ?? "").Where(a => a.Length > 0)];
        if (EmailTo.FirstOrDefault(a => !MailboxAddress.TryParse(a, out _)) is not null)
        {
            throw new InvalidOperationException($"{Section}:Email:To holds something that is not an email address.");
        }

        if (section["Messenger:Provider"] is not { Length: > 0 } provider)
        {
            return;
        }

        if (!Enum.TryParse<Messenger>(provider, ignoreCase: true, out var messenger) || messenger != Domain.Platform.Messenger.Bale)
        {
            throw new InvalidOperationException($"{Section}:Messenger:Provider must be Bale (Telegram comes after release 1.0).");
        }

        if (!long.TryParse(section["Messenger:ChatId"], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var chat) || chat == 0)
        {
            throw new InvalidOperationException($"{Section}:Messenger:ChatId must be the channel's numeric ID.");
        }

        Messenger = messenger;
        ChatId = chat;
    }

    public IReadOnlyList<string> EmailTo { get; }

    /// <summary>The messenger whose platform bot posts the alerts, or null.</summary>
    public Messenger? Messenger { get; }

    /// <summary>The channel or group the bot posts to.</summary>
    public long ChatId { get; }
}
