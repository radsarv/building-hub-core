namespace BuildingHub.Contracts.Messaging;

/// <summary>How the platform bot receives updates: a webhook (default), or long polling where the server cannot be
/// reached from the messenger (the container profile, development; <c>Messaging:Polling</c>).</summary>
public enum BotDelivery
{
    Webhook,
    Polling,
}

/// <summary>The platform bot as the administrator sees it. The token and proxy are never returned, only whether they
/// are set (owner's decision at the start of step T.3b).</summary>
public sealed record BotSettingsResponse(
    bool TokenSet,
    bool ProxySet,
    string? UserName,
    string? Link,
    DateTimeOffset? ConnectedAt,
    BotDelivery Delivery,
    bool WebhookAvailable);

/// <summary>Changes the bot's token or proxy. A null field keeps the current value; an empty one removes it. A new
/// token renews the webhook secret, and the bot must be connected again.</summary>
public sealed record UpdateBotSettingsRequest(string? Token, string? Proxy);

/// <summary>The bot's notices of the last <see cref="Days"/> days: how many were sent, still wait (and since when), or
/// were given up, with the messenger's reasons, most frequent first. Never the chats or texts.</summary>
public sealed record BotOutboxResponse(
    int Days,
    int Sent,
    int Waiting,
    DateTimeOffset? WaitingSince,
    int Failed,
    IReadOnlyList<BotOutboxFailure> Failures);

/// <summary>One reason why notices were given up, as the messenger said it.</summary>
public sealed record BotOutboxFailure(string Reason, int Count, DateTimeOffset LastAt);

/// <summary>Redeems a one-time sign-in link from the bot (R-0021 FR-15).</summary>
public sealed record SignInLinkRequest(string? Token);

/// <summary>Redeems a one-time password reset link from the bot (ADR 0021 point 8).</summary>
public sealed record ResetLinkRequest(string? Token, string? NewPassword);

/// <summary>A link that opens the platform bot for the signed-in account, valid 15 minutes, used once.</summary>
public sealed record ConnectLinkResponse(string Link, DateTimeOffset ExpiresAt);
