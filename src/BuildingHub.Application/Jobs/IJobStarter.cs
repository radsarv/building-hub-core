namespace BuildingHub.Application.Jobs;

/// <summary>Starts a job because a user asked for work that it does, instead of when its period ends.</summary>
public interface IJobStarter
{
    /// <summary>Makes the job due and looks for due jobs in the background, in every mode (R-0022 FR-4). Called after the work was
    /// saved. A job that is running already runs once more when it ends.</summary>
    Task StartSoonAsync(string name, CancellationToken cancellationToken);
}
