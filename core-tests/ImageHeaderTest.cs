using XYVR.Core;

namespace core_tests;

[TestFixture]
public class ImageHeaderTest
{
    [TestCase("89504E470D0A1A0A0000000D", "image/png")]
    [TestCase("FFD8FFE000104A464946", "image/jpeg")]
    [TestCase("474946383761", "image/gif")]
    [TestCase("474946383961", "image/gif")]
    [TestCase("524946461A000000574542505650384C", "image/webp")]
    public void It_should_tell_the_accepted_formats(string hex, string expected)
    {
        Assert.That(ImageHeader.ContentTypeOrNull(Convert.FromHexString(hex)), Is.EqualTo(expected));
    }

    [TestCase("")]
    [TestCase("89504E47")] // Cut short
    [TestCase("3C737667")] // SVG
    [TestCase("25504446")] // PDF
    [TestCase("25215053")] // PostScript
    [TestCase("424D3600")] // BMP
    [TestCase("49492A00")] // TIFF
    [TestCase("524946461A00000041564920")] // Another RIFF file
    public void It_should_refuse_anything_else(string hex)
    {
        Assert.That(ImageHeader.ContentTypeOrNull(Convert.FromHexString(hex)), Is.Null);
    }
}
