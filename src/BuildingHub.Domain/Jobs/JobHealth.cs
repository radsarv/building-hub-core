namespace BuildingHub.Domain.Jobs;

/// <summary>What a run changed in a job's health.</summary>
public enum JobHealthChange
{
    None,

    /// <summary>The job failed, or finished with failed items, after it was healthy or never judged.</summary>
    Broke,

    /// <summary>The job went through all its work without a failure, after a problem.</summary>
    Recovered,
}

/// <summary>
/// Reads a job's health from its run history, so that operators are told once when it breaks and once when it recovers
/// (R-0019 FR-3; OBS-05), and nothing more needs storing. A chunk that stopped with work left never counts as recovery,
/// and failed items in one chunk make the whole pass a failure. Abandoned runs say nothing: they are tried again.
/// </summary>
public static class JobHealth
{
    /// <summary>What the last of <paramref name="runsOldestFirst"/> changed.</summary>
    public static JobHealthChange LastChange(IEnumerable<JobRun> runsOldestFirst)
    {
        ArgumentNullException.ThrowIfNull(runsOldestFirst);
        bool? before = null;
        bool? healthy = null;
        var passHasFailures = false;
        foreach (var run in runsOldestFirst)
        {
            before = healthy;
            if (run.Outcome is JobOutcome.Running or JobOutcome.Abandoned)
            {
                continue;
            }

            passHasFailures |= run.Failed > 0;
            if (run.Outcome == JobOutcome.Failed || passHasFailures)
            {
                healthy = false;
            }
            else if (run.Outcome == JobOutcome.Succeeded)
            {
                healthy = true;
            }

            if (run.Outcome == JobOutcome.Succeeded)
            {
                passHasFailures = false;
            }
        }

        return (before, healthy) switch
        {
            (not false, false) => JobHealthChange.Broke,
            (false, true) => JobHealthChange.Recovered,
            _ => JobHealthChange.None,
        };
    }
}
