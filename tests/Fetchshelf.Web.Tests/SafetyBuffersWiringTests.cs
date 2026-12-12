using Fetchshelf.Core.AutoDownloader;
using Fetchshelf.Data.Configuration;
using Fetchshelf.Web.Hosting;

namespace Fetchshelf.Web.Tests;

public class SafetyBuffersWiringTests
{
    [Fact]
    public void BlockBuffersOf_SearchUnsatBuffer_HoldsTheSearchPagesDownloadsToIt()
    {
        var settings = new FetchshelfSettings { UnsatBuffer = 10, Search = new SearchSettings { UnsatBuffer = 0 } };

        var buffers = new SafetyBuffers(settings.UnsatBuffer, settings.WedgeBuffer, RunnerServices.BlockBuffersOf(settings, []));

        Assert.Equal(0, buffers.UnsatBufferFor(JobNames.ManualSearchGrabber));
        Assert.Equal(10, buffers.UnsatBufferFor("Some autograb"));
    }

    [Fact]
    public void BlockBuffersOf_SearchWedgeBuffer_HoldsTheSearchPagesDownloadsToIt()
    {
        var settings = new FetchshelfSettings { UnsatBuffer = 10, WedgeBuffer = 5, Search = new SearchSettings { WedgeBuffer = 0 } };

        var buffers = new SafetyBuffers(settings.UnsatBuffer, settings.WedgeBuffer, RunnerServices.BlockBuffersOf(settings, []));

        Assert.Equal((0, 10), (buffers.WedgeBufferFor(JobNames.ManualSearchGrabber), buffers.UnsatBufferFor(JobNames.ManualSearchGrabber)));
        Assert.Equal(5, buffers.WedgeBufferFor("Some autograb"));
    }

    [Fact]
    public void BlockBuffersOf_SearchWithoutBuffers_LeavesTheSearchPageOnTheGlobalOnes()
    {
        var settings = new FetchshelfSettings { UnsatBuffer = 10, WedgeBuffer = 5 };

        var buffers = new SafetyBuffers(settings.UnsatBuffer, settings.WedgeBuffer, RunnerServices.BlockBuffersOf(settings, []));

        Assert.Equal((10, 5), (buffers.UnsatBufferFor(JobNames.ManualSearchGrabber), buffers.WedgeBufferFor(JobNames.ManualSearchGrabber)));
    }
}
