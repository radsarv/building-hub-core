using BuildingHub.Application.Alerting;
using BuildingHub.Application.Common;
using BuildingHub.Application.Messaging;
using BuildingHub.Domain.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BuildingHub.Infrastructure.Alerting;

/// <summary>Tells the operators when a scheduled job starts to fail or to find problems, and when it works again
/// (R-0019 FR-3; JOB-07). In Persian, like the bot's other notices.</summary>
internal sealed partial class JobAlerts(IAppDb db, IEnumerable<IAlertSink> sinks, ISiteLinks site, ILogger<JobAlerts> logger)
{
    /// <summary>Enough history to find the pass before a long one done in chunks.</summary>
    private const int History = 200;

    public async Task RunEndedAsync(JobRun run, CancellationToken cancellationToken)
    {
        var enabled = sinks.Where(s => s.Enabled).ToList();
        if (enabled.Count == 0 || run.Outcome is JobOutcome.Abandoned)
        {
            return;
        }

        var runs = await db.JobRuns.AsNoTracking()
            .Where(r => r.JobName == run.JobName && r.Id <= run.Id)
            .OrderByDescending(r => r.Id)
            .Take(History)
            .ToListAsync(cancellationToken);
        var change = JobHealth.LastChange(runs.AsEnumerable().Reverse());
        if (change == JobHealthChange.None)
        {
            return;
        }

        var text = BotText.For(null);
        var state = change == JobHealthChange.Recovered ? "Recovered" : run.Outcome == JobOutcome.Failed ? "Failed" : "Findings";
        var alert = new Alert(
            text.Format($"Alert.Job{state}", run.JobName),
            text.Format(
                "Alert.JobDetails",
                site.PublicBaseUrl?.Host ?? "BuildingHub",
                BotText.Moment(run.EndedAt ?? run.StartedAt, Domain.Buildings.Building.DefaultTimeZone),
                run.Failed,
                run.CorrelationId ?? ""));
        foreach (var sink in enabled)
        {
            try
            {
                await sink.QueueAsync(alert, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // One way failing does not stop the other.
                LogSinkFailed(logger, e, sink.GetType().Name);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "An alert could not be queued through {Sink}.")]
    private static partial void LogSinkFailed(ILogger logger, Exception exception, string sink);
}
