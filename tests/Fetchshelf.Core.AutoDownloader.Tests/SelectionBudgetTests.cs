namespace Fetchshelf.Core.AutoDownloader.Tests;

public sealed class SelectionBudgetTests
{
    [Fact]
    public void Compute_IsTheCapLessWhatIsWaiting_FlooredAtZero()
    {
        Assert.Equal(3, SelectionBudget.Compute(5, 2));
        Assert.Equal(0, SelectionBudget.Compute(5, 9));
    }

    [Fact]
    public void Compute_WithoutACap_HasNoLimit() =>
        Assert.Equal(long.MaxValue, SelectionBudget.Compute(null, 400));

    [Fact]
    public void Explain_NamesTheCap_AndWhenItIsAnAutograbsDefault()
    {
        Assert.Equal("max_active_downloads 5 - 2 already queued", SelectionBudget.Explain(5, 2));
        Assert.Equal("max_active_downloads 20 (an autograb's default) - 20 already queued", SelectionBudget.Explain(20, 20, isDefault: true));
        Assert.Equal("no max_active_downloads", SelectionBudget.Explain(null, 0));
    }

    [Fact]
    public void FreeSlots_AreTheLimitLessThoseInUseAndTheBuffer_FlooredAtZero()
    {
        Assert.Equal(4, SelectionBudget.FreeSlots(20, 14, 2));
        Assert.Equal(0, SelectionBudget.FreeSlots(20, 19, 2));
        Assert.Equal("unsatisfied-snatch slots: 20 allowed - 14 in use - unsat_buffer 2", SelectionBudget.ExplainFreeSlots(20, 14, 2));
    }
}
