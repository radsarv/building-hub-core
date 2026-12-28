namespace BuildingHub.Application.Alerting;

/// <summary>A message to the operators (R-0019 FR-3): a problem, or its end. It holds no personal data and no exception
/// text, because it leaves the installation; the log has the details under the correlation ID it names.</summary>
public sealed record Alert(string Title, string Body);

/// <summary>One way to reach the operators: email, or a messenger channel through the platform bot (R-0021 FR-13).
/// </summary>
public interface IAlertSink
{
    /// <summary>False while it is not configured.</summary>
    bool Enabled { get; }

    /// <summary>Queues the alert; it is sent in the background.</summary>
    Task QueueAsync(Alert alert, CancellationToken cancellationToken);
}
