using BuildingHub.Domain.Jobs;

namespace BuildingHub.Domain.Tests.Jobs;

/// <summary>When operators hear about a job (R-0019 FR-3): once when it breaks, once when it recovers. Runs are written
/// S (succeeded), P (paused with work left), F (failed), A (abandoned); a lower-case letter had failed items.</summary>
public sealed class JobHealthTests
{
    [Theory]
    [InlineData("S", JobHealthChange.None)]
    [InlineData("F", JobHealthChange.Broke)]
    [InlineData("s", JobHealthChange.Broke)]
    [InlineData("SF", JobHealthChange.Broke)]
    [InlineData("SFF", JobHealthChange.None)]
    [InlineData("SFS", JobHealthChange.Recovered)]
    [InlineData("SFSS", JobHealthChange.None)]
    [InlineData("FAS", JobHealthChange.Recovered)]
    [InlineData("SA", JobHealthChange.None)]
    [InlineData("FP", JobHealthChange.None)]
    [InlineData("FPS", JobHealthChange.Recovered)]
    [InlineData("Sp", JobHealthChange.Broke)]
    [InlineData("SpS", JobHealthChange.None)]
    [InlineData("SpFS", JobHealthChange.None)]
    [InlineData("SpSPS", JobHealthChange.Recovered)]
    [InlineData("", JobHealthChange.None)]
    public void Only_a_change_is_told(string runs, JobHealthChange change) =>
        Assert.Equal(change, JobHealth.LastChange(runs.Select(Run)));

    private static JobRun Run(char kind)
    {
        var run = new JobRun("Sample", JobTrigger.Schedule, "test:1", null, DateTimeOffset.UnixEpoch);
        var outcome = char.ToUpperInvariant(kind) switch
        {
            'S' => JobOutcome.Succeeded,
            'P' => JobOutcome.Paused,
            'F' => JobOutcome.Failed,
            _ => JobOutcome.Abandoned,
        };
        run.End(DateTimeOffset.UnixEpoch, outcome, 1, char.IsLower(kind) ? 1 : 0, 0, null);
        return run;
    }
}
