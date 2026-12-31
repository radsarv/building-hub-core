using BuildingHub.Domain.Statements;

namespace BuildingHub.Domain.Tests.Statements;

/// <summary>The states of a batch of statements and how long its files stay (R-0014 FR-7).</summary>
public sealed class StatementBatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 31);

    [Fact]
    public void A_finished_batch_keeps_its_files_for_seven_days()
    {
        var batch = Start();
        Assert.False(batch.HasFiles(Now));

        batch.Finish(300, 200, Now);

        Assert.Equal((StatementBatchState.Ready, 300, 200, Now.AddDays(7)), (batch.State, batch.PicturesSize, batch.PdfSize, batch.KeptUntil));
        Assert.True(batch.HasFiles(Now.AddDays(7).AddSeconds(-1)));
        Assert.False(batch.HasFiles(Now.AddDays(7)));
        Assert.Equal(StatementErrors.BatchEnded, batch.Stop(Now).Errors[0].Code);
        Assert.Equal(StatementErrors.BatchEnded, batch.Continue(Now).Errors[0].Code);
        Assert.Throws<InvalidOperationException>(() => batch.Fail(Now));
    }

    [Fact]
    public void A_failed_batch_goes_on_until_its_files_are_deleted()
    {
        var batch = Start();
        Assert.Equal(StatementErrors.BatchEnded, batch.Continue(Now).Errors[0].Code);
        batch.Fail(Now);
        Assert.False(batch.HasFiles(Now));

        Assert.True(batch.Continue(Now).IsSuccess);
        Assert.Equal((StatementBatchState.Running, null, null), (batch.State, batch.EndedAt, batch.KeptUntil));

        batch.Fail(Now);
        Assert.Equal(StatementErrors.BatchEnded, batch.Continue(Now.AddDays(7)).Errors[0].Code);
        batch.FilesDeleted(Now);
        Assert.Equal(StatementErrors.BatchEnded, batch.Continue(Now).Errors[0].Code);
        Assert.Equal(StatementErrors.BatchEnded, batch.Stop(Now).Errors[0].Code);
    }

    [Fact]
    public void What_is_stopped_or_let_go_leaves_time_for_who_still_uses_the_files()
    {
        var stopped = Start();
        Assert.True(stopped.Stop(Now).IsSuccess);
        Assert.Equal((StatementBatchState.Stopped, Now + StatementBatch.LetGoAfter), (stopped.State, stopped.KeptUntil));

        var ready = Start();
        ready.Finish(1, 1, Now);
        ready.LetGo(Now);
        ready.LetGo(Now.AddMinutes(1));
        Assert.Equal(Now + StatementBatch.LetGoAfter, ready.KeptUntil);
        Assert.True(ready.HasFiles(Now));
    }

    private static StatementBatch Start() => StatementBatch.Start(null, false, Today, 3, 1, Now);
}
