using DualLcd.Core;
using DualLcd.Protocols;
using SkiaSharp;

namespace DualLcd.Tests;

public class HongtaiTests
{
    private static byte[] Solid(int w, int h, byte r, byte g, byte b)
    {
        var rgb = new byte[w * h * 3];
        for (int i = 0; i < rgb.Length; i += 3)
        {
            rgb[i] = r;
            rgb[i + 1] = g;
            rgb[i + 2] = b;
        }
        return Jpeg420Encoder.Encode(rgb, w, h, 75);
    }
}

public class JpegTests
{
    [Fact]
    public void Encoder_emits_baseline_420_and_roundtrips_a_flat_color()
    {
        int w = 32, h = 32;
        var rgb = new byte[w * h * 3];
        for (int i = 0; i < rgb.Length; i += 3)
        {
            rgb[i] = 200;
            rgb[i + 1] = 40;
            rgb[i + 2] = 40;
        }
        var jpeg = Jpeg420Encoder.Encode(rgb, w, h, 80);
        var markers = Jpeg420Encoder.Inspect(jpeg);
        Assert.True(markers.Baseline);
        Assert.True(markers.Sampling420);
        Assert.Equal(3, markers.ComponentCount);
        Assert.Equal(w, markers.Width);
        Assert.Equal(h, markers.Height);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
        Assert.Equal(0xFF, jpeg[^2]);
        Assert.Equal(0xD9, jpeg[^1]);
        using var decoded = SKBitmap.Decode(jpeg);
        Assert.NotNull(decoded);
        Assert.Equal(w, decoded.Width);
        var pixel = decoded.GetPixel(w / 2, h / 2);
        Assert.InRange(pixel.Red, 170, 230);
        Assert.InRange(pixel.Blue, 0, 80);
    }

    [Fact]
    public void Skia_quality_80_is_baseline_420_on_this_runtime()
    {
        using var bmp = new SKBitmap(64, 48, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bmp))
            canvas.Clear(new SKColor(20, 40, 180));
        using var data = bmp.Encode(SKEncodedImageFormat.Jpeg, 80);
        var info = Jpeg420Encoder.Inspect(data.ToArray());
        Assert.True(info.Baseline, "Skia JPEG should be baseline SOF0");
        Assert.True(info.Sampling420, "Skia JPEG at quality 80 should be 4:2:0");
    }

    [Fact]
    public void Odd_sizes_keep_the_sof_dimensions()
    {
        var rgb = new byte[17 * 15 * 3];
        Array.Fill(rgb, (byte)20);
        var jpeg = Jpeg420Encoder.Encode(rgb, 17, 15, 50);
        var markers = Jpeg420Encoder.Inspect(jpeg);
        Assert.Equal(17, markers.Width);
        Assert.Equal(15, markers.Height);
        Assert.True(markers.Sampling420);
        using var decoded = SKBitmap.Decode(jpeg);
        Assert.NotNull(decoded);
        Assert.Equal(17, decoded!.Width);
        Assert.Equal(15, decoded.Height);
    }

}

public class TrofeoTests
{
    [Fact]
    public void Hid_handshake_and_reports_are_513_byte_writes()
    {
        var handshake = TrofeoHid.Handshake();
        Assert.Equal(512, handshake.Length);
        Assert.Equal(new byte[] { 0xDA, 0xDB, 0xDC, 0xDD }, handshake[..4]);
        Assert.All(handshake[4..12], b => Assert.Equal(0, b));
        Assert.Equal(0x01, handshake[12]);
        Assert.Equal(0x00, TrofeoHid.HandshakeReport()[0]);

        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
        var frame = TrofeoHid.Frame(1280, 480, jpeg);
        Assert.Equal(0, frame.Length % 512);
        Assert.Equal(1280, BitConverter.ToUInt16(frame, 8));
        Assert.Equal(480, BitConverter.ToUInt16(frame, 10));
        Assert.Equal(0x02, frame[4]);
        Assert.Equal(0x00, frame[6]);
        Assert.Equal(0x02, frame[12]);
        Assert.Equal(jpeg.Length, BitConverter.ToInt32(frame, 16));
        var reports = TrofeoHid.Reports(frame);
        Assert.Equal(frame.Length / 512, reports.Count);
        Assert.All(reports, r =>
        {
            Assert.Equal(513, r.Length);
            Assert.Equal(0x00, r[0]);
        });
        Assert.Equal(frame.Length, reports.Sum(r => r.Length - 1));
    }

    [Theory]
    [InlineData(128)]
    [InlineData(68)]
    public void Pm_128_and_68_are_the_686(byte pm)
    {
        var reply = new byte[512];
        reply[0] = 0xDA; reply[1] = 0xDB; reply[2] = 0xDC; reply[3] = 0xDD;
        reply[4] = 1; reply[5] = pm; reply[12] = 0x01; reply[16] = 0x10;
        Assert.True(TrofeoHid.TryParse(reply, out var parsedPm, out var sub, out var known));
        Assert.Equal(pm, parsedPm);
        Assert.Equal(1, sub);
        Assert.True(known);
        Assert.Equal(new SizePx(1280, 480), TrofeoHid.SizeForKnownPm(pm));
    }

    [Fact]
    public void Ly_chunks_match_the_capture_layout()
    {
        var handshake = TrofeoLy.Handshake(TrofeoBulkKind.Ly);
        Assert.Equal(2048, handshake.Length);
        Assert.Equal(new byte[] { 0x02, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01 }, handshake[..9]);

        var jpeg = new byte[1000];
        jpeg[0] = 0xFF; jpeg[1] = 0xD8;
        var transfer = TrofeoLy.BuildTransfer(jpeg, TrofeoBulkKind.Ly);
        Assert.Equal(0, transfer.Length % 2048);
        Assert.Equal(0x01, transfer[0]);
        Assert.Equal(0xFF, transfer[1]);
        Assert.Equal(1000u, BitConverter.ToUInt32(transfer, 2));
        Assert.Equal(496, BitConverter.ToUInt16(transfer, 6));
        Assert.Equal(0x01, transfer[8]);
        Assert.Equal(3, BitConverter.ToUInt16(transfer, 9));
        Assert.Equal(0, BitConverter.ToUInt16(transfer, 11));
        var bursts = TrofeoLy.Bursts(transfer, TrofeoBulkKind.Ly);
        Assert.All(bursts.Take(bursts.Count - 1), b => Assert.Equal(4096, b.Length));
        Assert.Equal(2048, bursts[^1].Length);

        var reply = new byte[512];
        reply[0] = 0x03; reply[1] = 0xFF; reply[8] = 0x01;
        reply[20] = 2; reply[22] = 4;
        BitConverter.GetBytes(1920).CopyTo(reply, 24);
        BitConverter.GetBytes(599).CopyTo(reply, 28);
        Assert.True(TrofeoLy.TryParse(reply, TrofeoBulkKind.Ly, false, out var info));
        Assert.Equal(65, info.Pm);
        Assert.Equal(new SizePx(1920, 462), info.Picture);
        Assert.False(info.ElevenThree);
    }

    [Fact]
    public void Byte_20_of_05_is_the_113_at_1920x440_even_when_firmware_says_480()
    {
        Assert.True(TrofeoLy.IsElevenThree(0x05));
        Assert.Equal(69, TrofeoLy.ProductMode(0x05));
        var reply = new byte[512];
        reply[0] = 0x03; reply[1] = 0xFF; reply[8] = 0x01;
        reply[20] = 0x05; reply[22] = 4;
        BitConverter.GetBytes(1920).CopyTo(reply, 24);
        BitConverter.GetBytes(480).CopyTo(reply, 28);
        Assert.True(TrofeoLy.TryParse(reply, TrofeoBulkKind.Ly, false, out var info));
        Assert.True(info.ElevenThree);
        Assert.Equal(69, info.Pm);
        Assert.Equal(new SizePx(1920, 440), info.Picture);

        Assert.True(TrofeoLy.TryParse(reply, TrofeoBulkKind.Ly, false, out var narrow, Trofeo113Sizes.Alternate400));
        Assert.Equal(new SizePx(1920, 400), narrow.Picture);
        Assert.True(TrofeoLy.TryParse(reply, TrofeoBulkKind.Ly, false, out var reported, Trofeo113Sizes.Reported480));
        Assert.Equal(new SizePx(1920, 480), reported.Picture);
    }

    [Fact]
    public void Ly1_uses_the_other_chunk_flag_and_does_not_pad()
    {
        var jpeg = new byte[100];
        var transfer = TrofeoLy.BuildTransfer(jpeg, TrofeoBulkKind.Ly1);
        Assert.Equal(512, transfer.Length);
        Assert.Equal(0x02, transfer[8]);
        Assert.Equal(2048, TrofeoLy.Handshake(TrofeoBulkKind.Ly1).Length);
        Assert.Contains(512, TrofeoLy.HandshakeLengths(TrofeoBulkKind.Ly1));
    }
}
