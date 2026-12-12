namespace DualLcd.Protocols;

public readonly record struct JpegMarkers(bool Baseline, bool Sampling420, int Width, int Height, int ComponentCount);

/// <summary>
/// Baseline SOF0 JPEG, 4:2:0 only. Skia is used when it already emits that;
/// this encoder is the guarantee, because 4:4:4 smears on the PF 360.
/// </summary>
public static class Jpeg420Encoder
{
    private static readonly byte[] BitsDcLum = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] ValDcLum = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] BitsDcChr = [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    private static readonly byte[] ValDcChr = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] BitsAcLum =
    [
        0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7d,
    ];
    private static readonly byte[] ValAcLum =
    [
        0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12, 0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
        0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xa1, 0x08, 0x23, 0x42, 0xb1, 0xc1, 0x15, 0x52, 0xd1, 0xf0,
        0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0a, 0x16, 0x17, 0x18, 0x19, 0x1a, 0x25, 0x26, 0x27, 0x28,
        0x29, 0x2a, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
        0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
        0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
        0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7,
        0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3, 0xc4, 0xc5,
        0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda, 0xe1, 0xe2,
        0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa,
    ];
    private static readonly byte[] BitsAcChr =
    [
        0x00, 0x02, 0x01, 0x02, 0x04, 0x04, 0x03, 0x04, 0x07, 0x05, 0x04, 0x04, 0x00, 0x01, 0x02, 0x77,
    ];
    private static readonly byte[] ValAcChr =
    [
        0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21, 0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
        0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91, 0xa1, 0xb1, 0xc1, 0x09, 0x23, 0x33, 0x52, 0xf0,
        0x15, 0x62, 0x72, 0xd1, 0x0a, 0x16, 0x24, 0x34, 0xe1, 0x25, 0xf1, 0x17, 0x18, 0x19, 0x1a, 0x26,
        0x27, 0x28, 0x29, 0x2a, 0x35, 0x36, 0x37, 0x38, 0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
        0x49, 0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
        0x69, 0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7a, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
        0x88, 0x89, 0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5,
        0xa6, 0xa7, 0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3,
        0xc4, 0xc5, 0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda,
        0xe2, 0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
        0xf9, 0xfa,
    ];

    private static readonly byte[] QuantLum =
    [
        16, 11, 10, 16, 24, 40, 51, 61,
        12, 12, 14, 19, 26, 58, 60, 55,
        14, 13, 16, 24, 40, 57, 69, 56,
        14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77,
        24, 35, 55, 64, 81, 104, 113, 92,
        49, 64, 78, 87, 103, 121, 120, 101,
        72, 92, 95, 98, 112, 100, 103, 99,
    ];

    private static readonly byte[] QuantChr =
    [
        17, 18, 24, 47, 99, 99, 99, 99,
        18, 21, 26, 66, 99, 99, 99, 99,
        24, 26, 56, 99, 99, 99, 99, 99,
        47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99,
    ];

    private static readonly int[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10,
        17, 24, 32, 25, 18, 11, 4, 5,
        12, 19, 26, 33, 40, 48, 41, 34,
        27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36,
        29, 22, 15, 23, 30, 37, 44, 51,
        58, 59, 52, 45, 38, 31, 39, 46,
        53, 60, 61, 54, 47, 55, 62, 63,
    ];

    private static readonly (int Code, int Len)[] DcLum = Build(BitsDcLum, ValDcLum);
    private static readonly (int Code, int Len)[] DcChr = Build(BitsDcChr, ValDcChr);
    private static readonly (int Code, int Len)[] AcLum = Build(BitsAcLum, ValAcLum);
    private static readonly (int Code, int Len)[] AcChr = Build(BitsAcChr, ValAcChr);
    private static readonly float[,] Cos = BuildCos();

    public static readonly int[] Qualities = [85, 75, 65, 55, 45, 35, 25, 15];

    public static byte[] EncodeWithin(ReadOnlySpan<byte> rgb, int width, int height, int maxBytes, int targetBytes)
    {
        var working = rgb.ToArray();
        for (int pass = 0; pass < 5; pass++)
        {
            foreach (var quality in Qualities.Concat(new[] { 5 }))
            {
                var data = Encode(working, width, height, quality);
                if (data.Length <= targetBytes)
                    return data;
                if (data.Length <= maxBytes && quality <= 45)
                    return data;
            }
            working = Blur(working, width, height);
        }
        var last = Encode(working, width, height, 5);
        if (last.Length > maxBytes)
            throw new ProtocolException($"JPEG is {last.Length} bytes, above the {maxBytes} byte cap.");
        return last;
    }

    private static byte[] Blur(ReadOnlySpan<byte> rgb, int width, int height)
    {
        var dst = new byte[rgb.Length];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int x2 = Math.Min(width - 1, x + 1);
                int y2 = Math.Min(height - 1, y + 1);
                for (int c = 0; c < 3; c++)
                {
                    int sum = rgb[(y * width + x) * 3 + c]
                        + rgb[(y * width + x2) * 3 + c]
                        + rgb[(y2 * width + x) * 3 + c]
                        + rgb[(y2 * width + x2) * 3 + c];
                    dst[(y * width + x) * 3 + c] = (byte)(sum / 4);
                }
            }
        }
        return dst;
    }

    public static byte[] Encode(ReadOnlySpan<byte> rgb, int width, int height, int quality)
    {
        if (width <= 0 || height <= 0 || rgb.Length < width * height * 3)
            throw new ProtocolException("JPEG source is smaller than width × height × 3.");
        quality = Math.Clamp(quality, 1, 100);
        var qLum = Scale(QuantLum, quality);
        var qChr = Scale(QuantChr, quality);
        int mcuW = (width + 15) / 16;
        int mcuH = (height + 15) / 16;
        var bits = new BitWriter();
        int predY = 0, predC = 0, predR = 0;
        var block = new float[64];
        var freq = new float[64];
        var quant = new int[64];
        for (int my = 0; my < mcuH; my++)
        {
            for (int mx = 0; mx < mcuW; mx++)
            {
                for (int by = 0; by < 2; by++)
                {
                    for (int bx = 0; bx < 2; bx++)
                    {
                        LoadLuma(rgb, width, height, mx * 16 + bx * 8, my * 16 + by * 8, block);
                        EncodeBlock(block, freq, quant, qLum, DcLum, AcLum, ref predY, bits);
                    }
                }
                LoadChroma(rgb, width, height, mx * 16, my * 16, block, cr: false);
                EncodeBlock(block, freq, quant, qChr, DcChr, AcChr, ref predC, bits);
                LoadChroma(rgb, width, height, mx * 16, my * 16, block, cr: true);
                EncodeBlock(block, freq, quant, qChr, DcChr, AcChr, ref predR, bits);
            }
        }
        var entropy = bits.Finish();
        var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]);
        WriteApp0(ms);
        WriteDqt(ms, qLum, qChr);
        WriteSof0(ms, width, height);
        WriteDht(ms);
        WriteSos(ms);
        ms.Write(entropy);
        ms.Write([0xFF, 0xD9]);
        return ms.ToArray();
    }

    public static JpegMarkers Inspect(ReadOnlySpan<byte> jpeg)
    {
        bool baseline = false, sampling = false;
        int width = 0, height = 0, components = 0;
        for (int i = 0; i + 1 < jpeg.Length;)
        {
            if (jpeg[i] != 0xFF)
            {
                i++;
                continue;
            }
            while (i < jpeg.Length && jpeg[i] == 0xFF)
                i++;
            if (i >= jpeg.Length)
                break;
            byte marker = jpeg[i++];
            if (marker == 0xD8 || marker == 0xD9 || marker is >= 0xD0 and <= 0xD7)
                continue;
            if (marker == 0x00)
                continue;
            if (i + 1 >= jpeg.Length)
                break;
            int len = (jpeg[i] << 8) | jpeg[i + 1];
            if (marker == 0xC0 && i + len <= jpeg.Length && len >= 8)
            {
                baseline = true;
                height = (jpeg[i + 3] << 8) | jpeg[i + 4];
                width = (jpeg[i + 5] << 8) | jpeg[i + 6];
                components = jpeg[i + 7];
                sampling = components == 3
                    && i + 8 + 9 <= jpeg.Length
                    && jpeg[i + 9] == 0x22
                    && jpeg[i + 12] == 0x11
                    && jpeg[i + 15] == 0x11;
            }
            if (marker is 0xC1 or 0xC2)
                baseline = false;
            i += len;
        }
        return new JpegMarkers(baseline, sampling, width, height, components);
    }

    private static void EncodeBlock(float[] spatial, float[] freq, int[] quant, byte[] table,
        (int Code, int Len)[] dc, (int Code, int Len)[] ac, ref int pred, BitWriter bits)
    {
        Dct(spatial, freq);
        for (int i = 0; i < 64; i++)
        {
            int natural = ZigZag[i];
            quant[i] = (int)Math.Round(freq[natural] / table[natural]);
        }
        int diff = quant[0] - pred;
        pred = quant[0];
        WriteCoef(diff, dc, bits);
        int run = 0;
        for (int i = 1; i < 64; i++)
        {
            int v = quant[i];
            if (v == 0)
            {
                run++;
                continue;
            }
            while (run >= 16)
            {
                WriteSymbol(0xF0, ac, bits);
                run -= 16;
            }
            int cat = Category(v);
            WriteSymbol((run << 4) | cat, ac, bits);
            WriteExtra(v, cat, bits);
            run = 0;
        }
        if (run > 0)
            WriteSymbol(0x00, ac, bits);
    }

    private static void WriteCoef(int value, (int Code, int Len)[] dc, BitWriter bits)
    {
        int cat = Category(value);
        WriteSymbol(cat, dc, bits);
        WriteExtra(value, cat, bits);
    }

    private static void WriteSymbol(int symbol, (int Code, int Len)[] table, BitWriter bits)
    {
        if ((uint)symbol >= (uint)table.Length || table[symbol].Len == 0)
            throw new ProtocolException($"JPEG Huffman symbol {symbol} is missing.");
        var (code, len) = table[symbol];
        bits.Write(code, len);
    }

    private static void WriteExtra(int value, int category, BitWriter bits)
    {
        if (category == 0)
            return;
        int mag = value >= 0 ? value : value + ((1 << category) - 1);
        bits.Write(mag, category);
    }

    private static int Category(int value)
    {
        int a = Math.Abs(value);
        int c = 0;
        while (a > 0)
        {
            a >>= 1;
            c++;
        }
        return c;
    }

    private static void LoadLuma(ReadOnlySpan<byte> rgb, int width, int height, int ox, int oy, float[] block)
    {
        for (int y = 0; y < 8; y++)
        {
            int sy = Math.Clamp(oy + y, 0, height - 1);
            for (int x = 0; x < 8; x++)
            {
                int sx = Math.Clamp(ox + x, 0, width - 1);
                int i = (sy * width + sx) * 3;
                block[y * 8 + x] = Y(rgb[i], rgb[i + 1], rgb[i + 2]) - 128f;
            }
        }
    }

    private static void LoadChroma(ReadOnlySpan<byte> rgb, int width, int height, int ox, int oy, float[] block, bool cr)
    {
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                float acc = 0;
                for (int dy = 0; dy < 2; dy++)
                {
                    int sy = Math.Clamp(oy + y * 2 + dy, 0, height - 1);
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int sx = Math.Clamp(ox + x * 2 + dx, 0, width - 1);
                        int i = (sy * width + sx) * 3;
                        acc += cr ? Cr(rgb[i], rgb[i + 1], rgb[i + 2]) : Cb(rgb[i], rgb[i + 1], rgb[i + 2]);
                    }
                }
                block[y * 8 + x] = acc / 4f - 128f;
            }
        }
    }

    private static float Y(byte r, byte g, byte b) => 0.299f * r + 0.587f * g + 0.114f * b;
    private static float Cb(byte r, byte g, byte b) => 128f - 0.168736f * r - 0.331264f * g + 0.5f * b;
    private static float Cr(byte r, byte g, byte b) => 128f + 0.5f * r - 0.418688f * g - 0.081312f * b;

    private static void Dct(float[] spatial, float[] freq)
    {
        for (int v = 0; v < 8; v++)
        {
            for (int u = 0; u < 8; u++)
            {
                float sum = 0;
                for (int y = 0; y < 8; y++)
                {
                    float cy = Cos[y, v];
                    for (int x = 0; x < 8; x++)
                        sum += spatial[y * 8 + x] * Cos[x, u] * cy;
                }
                float cu = u == 0 ? 0.70710678f : 1f;
                float cv = v == 0 ? 0.70710678f : 1f;
                freq[v * 8 + u] = 0.25f * cu * cv * sum;
            }
        }
    }

    private static float[,] BuildCos()
    {
        var cos = new float[8, 8];
        for (int x = 0; x < 8; x++)
            for (int u = 0; u < 8; u++)
                cos[x, u] = (float)Math.Cos((2 * x + 1) * u * Math.PI / 16.0);
        return cos;
    }

    private static byte[] Scale(byte[] table, int quality)
    {
        int scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        var q = new byte[64];
        for (int i = 0; i < 64; i++)
            q[i] = (byte)Math.Clamp((table[i] * scale + 50) / 100, 1, 255);
        return q;
    }

    private static (int Code, int Len)[] Build(byte[] bits, byte[] values)
    {
        int count = 0;
        foreach (var b in bits)
            count += b;
        if (count != values.Length)
            throw new InvalidOperationException("JPEG Huffman table is corrupt.");
        var table = new (int, int)[256];
        int code = 0;
        int k = 0;
        for (int len = 1; len <= 16; len++)
        {
            for (int j = 0; j < bits[len - 1]; j++)
            {
                table[values[k]] = (code, len);
                code++;
                k++;
            }
            code <<= 1;
        }
        return table;
    }

    private static void WriteApp0(Stream s)
    {
        s.Write([
            0xFF, 0xE0, 0x00, 0x10,
            (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00,
            0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
        ]);
    }

    private static void WriteDqt(Stream s, byte[] lum, byte[] chr)
    {
        s.Write([0xFF, 0xDB, 0x00, 132]);
        s.WriteByte(0x00);
        WriteZig(s, lum);
        s.WriteByte(0x01);
        WriteZig(s, chr);
    }

    private static void WriteZig(Stream s, byte[] table)
    {
        var order = new byte[64];
        for (int i = 0; i < 64; i++)
            order[i] = table[ZigZag[i]];
        s.Write(order);
    }

    private static void WriteSof0(Stream s, int width, int height)
    {
        s.Write([
            0xFF, 0xC0, 0x00, 17, 8,
            (byte)(height >> 8), (byte)height,
            (byte)(width >> 8), (byte)width,
            3,
            1, 0x22, 0,
            2, 0x11, 1,
            3, 0x11, 1,
        ]);
    }

    private static void WriteDht(Stream s)
    {
        int bytes = 2 + 4 * (1 + 16) + ValDcLum.Length + ValDcChr.Length + ValAcLum.Length + ValAcChr.Length;
        s.Write([0xFF, 0xC4, (byte)(bytes >> 8), (byte)bytes]);
        WriteOne(s, 0x00, BitsDcLum, ValDcLum);
        WriteOne(s, 0x01, BitsDcChr, ValDcChr);
        WriteOne(s, 0x10, BitsAcLum, ValAcLum);
        WriteOne(s, 0x11, BitsAcChr, ValAcChr);
    }

    private static void WriteOne(Stream s, byte id, byte[] bits, byte[] values)
    {
        s.WriteByte(id);
        s.Write(bits);
        s.Write(values);
    }

    private static void WriteSos(Stream s)
    {
        s.Write([
            0xFF, 0xDA, 0x00, 12, 3,
            1, 0x00,
            2, 0x11,
            3, 0x11,
            0x00, 0x3F, 0x00,
        ]);
    }

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _acc;
        private int _n;

        public void Write(int code, int len)
        {
            for (int i = len - 1; i >= 0; i--)
            {
                _acc = (_acc << 1) | ((code >> i) & 1);
                _n++;
                if (_n == 8)
                    Emit(_acc);
            }
        }

        public byte[] Finish()
        {
            if (_n > 0)
            {
                int pad = 8 - _n;
                _acc = (_acc << pad) | ((1 << pad) - 1);
                Emit(_acc);
            }
            return _bytes.ToArray();
        }

        private void Emit(int value)
        {
            _bytes.Add((byte)value);
            if ((byte)value == 0xFF)
                _bytes.Add(0x00);
            _acc = 0;
            _n = 0;
        }
    }
}
