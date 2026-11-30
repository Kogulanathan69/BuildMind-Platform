using System.Text;
using BuildMind.Application.Features.Survey.Services;

namespace BuildMind.Application.UnitTests.SurveyValidation;

public sealed class SurveyUploadValidatorTests
{
    private readonly SurveyUploadValidator _validator = new();

    [Fact]
    public async Task Accepts_tiff_little_and_big_endian_and_webp_headers()
    {
        var tiffLe = new byte[] { (byte)'I', (byte)'I', 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00 };
        var tiffBe = new byte[] { (byte)'M', (byte)'M', 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08 };
        var webp = Encoding.ASCII.GetBytes("RIFF\x24\x00\x00\x00WEBP");

        Assert.Null(await _validator.ValidateAsync("scan.tif", "image/tiff", tiffLe.Length, new MemoryStream(tiffLe), default));
        Assert.Null(await _validator.ValidateAsync("scan.tiff", "image/tiff", tiffBe.Length, new MemoryStream(tiffBe), default));
        Assert.Null(await _validator.ValidateAsync("scan.webp", "image/webp", webp.Length, new MemoryStream(webp), default));
    }

    [Fact]
    public async Task Rejects_spoofed_tiff_or_webp_magic_bytes()
    {
        var bogus = Encoding.ASCII.GetBytes("NOT_A_VALID_HEADER");
        Assert.Equal("FILE_SIGNATURE_MISMATCH",
            await _validator.ValidateAsync("bad.tif", "image/tiff", bogus.Length, new MemoryStream(bogus), default));
        Assert.Equal("FILE_SIGNATURE_MISMATCH",
            await _validator.ValidateAsync("bad.webp", "image/webp", bogus.Length, new MemoryStream(bogus), default));
    }
}
