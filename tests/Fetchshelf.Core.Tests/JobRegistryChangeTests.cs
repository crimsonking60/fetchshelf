using Fetchshelf.Core.Jobs;

namespace Fetchshelf.Core.Tests;

/// <summary>Jobs that change while Fetchshelf runs, as a list set on the Lists page: replaced, renamed and removed.</summary>
public class JobRegistryChangeTests
{
    private static Func<CancellationToken, Task<JobOutcome?>> Returning(string summary) =>
        _ => Task.FromResult<JobOutcome?>(new JobOutcome(summary));

    [Fact]
    public async Task Replace_TheNextRunIsTheNewOne_AndTheLastRunIsKept()
    {
        var registry = new JobRegistry();
        registry.Register("Saga", Returning("old"), "old description");
        await registry.TriggerAsync("Saga");

        registry.Replace("Saga", Returning("new"), "new description");

        var job = registry.Get("Saga")!;
        Assert.Equal("new description", job.Description);
        Assert.Equal("old", job.LastRun!.Summary);
        await registry.TriggerAsync("Saga");
        Assert.Equal("new", registry.Get("Saga")!.LastRun!.Summary);
    }

    [Fact]
    public void Replace_WithoutADryRun_TheJobHasNone()
    {
        var registry = new JobRegistry();
        registry.Register("Saga", Returning("run"), dryRunAsync: Returning("dry"));

        registry.Replace("Saga", Returning("run"));

        Assert.Null(registry.Get("Saga")!.DryRunAsync);
    }

    [Fact]
    public async Task Rename_KeepsTheJobsLastRun_UnderItsNewName()
    {
        var registry = new JobRegistry();
        registry.Register("Saga", Returning("read"));
        await registry.TriggerAsync("Saga");

        Assert.True(registry.Rename("Saga", "Lantern"));

        Assert.Null(registry.Get("Saga"));
        Assert.Equal("Lantern", registry.Get("Lantern")!.Name);
        Assert.Equal("read", registry.Get("Lantern")!.LastRun!.Summary);
    }

    [Fact]
    public void Rename_ToANameTaken_ThrowsAndKeepsBoth()
    {
        var registry = new JobRegistry();
        registry.Register("Saga", Returning("saga"));
        registry.Register("Lantern", Returning("lantern"));

        Assert.Throws<InvalidOperationException>(() => registry.Rename("Saga", "Lantern"));

        Assert.NotNull(registry.Get("Saga"));
        Assert.Equal("Lantern", registry.Get("Lantern")!.Name);
    }

    [Fact]
    public void Rename_NoSuchJob_IsFalse() => Assert.False(new JobRegistry().Rename("Saga", "Lantern"));

    [Fact]
    public void Unregister_RemovesTheJob()
    {
        var registry = new JobRegistry();
        registry.Register("Saga", Returning("run"));

        Assert.True(registry.Unregister("Saga"));

        Assert.Null(registry.Get("Saga"));
        Assert.False(registry.Unregister("Saga"));
        // The name can be taken again, such as by a list added under it later.
        registry.Register("Saga", Returning("again"));
    }

    [Fact]
    public async Task Unregister_WhileItRuns_CancelsTheRun()
    {
        var registry = new JobRegistry();
        var started = new TaskCompletionSource();
        registry.Register("Saga", async ct =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        var run = registry.TriggerAsync("Saga");
        await started.Task;

        registry.Unregister("Saga");

        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
