using System.Text;
using VBear.Data.Jobs;

namespace VBear.Data.Tests;

public class VideoSnifferTests
{
    private static byte[] Box(string type, uint size = 24, string? brand = "mp42")
    {
        var bytes = new List<byte> { (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size };
        bytes.AddRange(Encoding.ASCII.GetBytes(type));
        if (brand is not null) bytes.AddRange(Encoding.ASCII.GetBytes(brand));
        return [.. bytes];
    }

    [Theory]
    [InlineData(".mp4")]
    [InlineData(".MP4")]
    [InlineData(".mov")]
    public void A_file_starting_with_an_ftyp_box_is_accepted(string extension) =>
        Assert.Equal(extension.ToLowerInvariant(), VideoSniffer.Inspect(Box("ftyp"), extension, out _));

    [Fact]
    public void Classic_quicktime_without_ftyp_is_accepted_only_as_mov()
    {
        foreach (var atom in new[] { "moov", "mdat", "wide", "free", "skip", "pnot" })
        {
            Assert.Equal(".mov", VideoSniffer.Inspect(Box(atom, 40, null), ".mov", out _));
            Assert.Null(VideoSniffer.Inspect(Box(atom, 40, null), ".mp4", out var error));
            Assert.NotEmpty(error);
        }
    }

    [Theory]
    [InlineData(".avi")]
    [InlineData(".mkv")]
    [InlineData(".png")]
    [InlineData("")]
    [InlineData(".mp4.exe")]
    public void Other_extensions_are_refused_even_with_a_valid_header(string extension) =>
        Assert.Null(VideoSniffer.Inspect(Box("ftyp"), extension, out _));

    [Fact]
    public void Content_that_is_not_a_video_is_refused_whatever_the_name_says()
    {
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];
        byte[] html = Encoding.ASCII.GetBytes("<html><body>");
        byte[] exe = [(byte)'M', (byte)'Z', 0x90, 0, 3, 0, 0, 0, 4, 0, 0, 0];
        foreach (var bytes in new[] { png, html, exe })
        {
            Assert.Null(VideoSniffer.Inspect(bytes, ".mp4", out var e1));
            Assert.Null(VideoSniffer.Inspect(bytes, ".mov", out _));
            Assert.NotEmpty(e1);
        }
    }

    [Fact]
    public void A_box_size_between_2_and_7_is_not_a_real_box() =>
        Assert.Null(VideoSniffer.Inspect(Box("ftyp", 5), ".mp4", out _));

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public void Size_zero_and_one_are_the_legal_special_cases(uint size) =>
        Assert.Equal(".mp4", VideoSniffer.Inspect(Box("ftyp", size), ".mp4", out _));

    [Fact]
    public void Too_short_is_refused()
    {
        Assert.Null(VideoSniffer.Inspect([], ".mp4", out _));
        Assert.Null(VideoSniffer.Inspect(Box("ftyp")[..7], ".mp4", out _));
    }
}
