using BuildingHub.Application.Common;
using BuildingHub.Application.Jobs;
using Microsoft.EntityFrameworkCore;

namespace BuildingHub.Infrastructure.Jobs;

/// <summary>Moves the due time of a job forward. One without a lease row yet is due when it gets one.</summary>
internal sealed class JobStarter(IAppDb db, JobCatchUp catchUp, TimeProvider clock) : IJobStarter
{
    public async Task StartSoonAsync(string name, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await db.JobLeases.Where(l => l.Name == name).ExecuteUpdateAsync(s => s.SetProperty(l => l.DueAt, now), cancellationToken);
        catchUp.PokeNow();
    }
}
