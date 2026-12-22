using Fetchshelf.Core.Metadata;
using Fetchshelf.Tests.Shared;

namespace Fetchshelf.Core.Tests;

public class ImageHeaderTests
{
    [Fact]
    public void Jpeg_SizeFromTheFrameHeader_AfterExif()
    {
        Assert.Equal("image/jpeg", ImageHeader.TypeOf(TestImages.Jpeg(1988, 3056)));
        Assert.Equal((1988, 3056), ImageHeader.SizeOf(TestImages.Jpeg(1988, 3056)));
    }

    [Fact]
    public void Png_Gif_AndEachKindOfWebP()
    {
        Assert.Equal((800, 1200), ImageHeader.SizeOf(TestImages.Png(800, 1200)));
        Assert.Equal((320, 480), ImageHeader.SizeOf(TestImages.Gif(320, 480)));
        Assert.Equal((1000, 1500), ImageHeader.SizeOf(TestImages.WebPLossy(1000, 1500)));
        Assert.Equal((1000, 1500), ImageHeader.SizeOf(TestImages.WebPLossless(1000, 1500)));
        Assert.Equal((20000, 1500), ImageHeader.SizeOf(TestImages.WebPExtended(20000, 1500)));
        Assert.Equal("image/webp", ImageHeader.TypeOf(TestImages.WebPLossless(1, 1)));
    }

    [Fact]
    public void Avif_TypeWithoutASize()
    {
        byte[] avif = [0, 0, 0, 0x1C, .. "ftypavif"u8, 0, 0, 0, 0];

        Assert.Equal("image/avif", ImageHeader.TypeOf(avif));
        Assert.Null(ImageHeader.SizeOf(avif));
    }

    [Fact]
    public void TruncatedOrUnknown_IsNull()
    {
        Assert.Null(ImageHeader.SizeOf(TestImages.Jpeg(100, 100)[..30]));
        Assert.Null(ImageHeader.SizeOf(TestImages.Png(100, 100)[..20]));
        Assert.Null(ImageHeader.SizeOf("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8));
        Assert.Null(ImageHeader.TypeOf("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8));
        Assert.Null(ImageHeader.TypeOf("BM6"u8));
    }
}
