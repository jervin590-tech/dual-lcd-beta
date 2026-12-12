using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DualLcd.Core;

namespace DualLcd.Protocols;

public enum HongtaiPath
{
    Family,
    Majesty,
    V2,
}

public sealed record HongtaiIdentity(
    HongtaiPath Path,
    SizePx Native,
    string Model,
    string? Version,
    bool SendSetup15,
    bool BareJpeg,
    byte? SetupCommand);

public static class HongtaiCodec
{
    public const int Baud = 2_000_000;
    public const int DataBits = 8;
    public const bool DtrEnable = true;
    public const bool RtsEnable = false;
    public const int WriteTimeoutMs = 5_000;
    public const int WriteChunk = 20_480;
    public const int MaxJpeg = 80 * 1024;
    public const int TargetJpeg = 64 * 1024;
    public static readonly byte[] FlushMarker = [0xFF, 0xD9, 0xFF, 0xD9];
    public static readonly byte[] FlushZeros = [0x00, 0x00, 0x00, 0x00];
    public static readonly byte[] NeverSend = [0x01, 0x0C, 0x14, 0x20, 0x23, 0x25];

    public const byte CmdLight = 0x03;
    public const byte CmdInfo = 0x06;
    public const byte CmdLive = 0x11;
    public const byte CmdSetup = 0x15;
    public const byte CmdClose = 0x21;
    public const byte CmdV2Setup = 0x26;
    public const byte CmdStopped = 0xFF;

    public static byte[] Frame(byte command, ReadOnlySpan<byte> payload)
    {
        if (NeverSend.Contains(command) || command is CmdSetup or CmdV2Setup)
            throw new ProtocolException($"Command 0x{command:X2} is not sent on this path.");
        return Build(command, payload);
    }

    public static byte[] Info() => Frame(CmdInfo, ReadOnlySpan<byte>.Empty);

    public static byte[] Live() => Frame(CmdLive, ReadOnlySpan<byte>.Empty);

    public static byte[] Brightness(int percent) =>
        Frame(CmdLight, [(byte)Math.Clamp(percent, 0, 100)]);

    public static byte[] CloseFamily() => Frame(CmdClose, ReadOnlySpan<byte>.Empty);

    public static byte[] MajestySetup() => Build(CmdSetup, [0x00, 0x03]);

    public static byte[] V2Setup() => Build(CmdV2Setup, [0x0A]);

    /// <summary>size u32 LE + JPEG + sum u16 LE. No extra FF D9 FF D9 after the sum.</summary>
    public static byte[] Envelope(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length > MaxJpeg)
            throw new ProtocolException($"JPEG is {jpeg.Length} bytes. The PF 360 accepts at most {MaxJpeg}.");
        var buf = new byte[4 + jpeg.Length + 2];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, (uint)jpeg.Length);
        jpeg.CopyTo(buf.AsSpan(4));
        long sum = 0;
        for (int i = 0; i < 4 + jpeg.Length; i++)
            sum += buf[i];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4 + jpeg.Length), (ushort)sum);
        return buf;
    }

    /// <summary>0x11 frame followed by the data envelope. The panel's JPEG EOI stays inside the JPEG.</summary>
    public static byte[] ImagePacket(ReadOnlySpan<byte> jpeg)
    {
        var live = Live();
        var env = Envelope(jpeg);
        var packet = new byte[live.Length + env.Length];
        live.CopyTo(packet, 0);
        env.CopyTo(packet, live.Length);
        return packet;
    }

    public static List<byte[]> ChunkWrites(ReadOnlySpan<byte> data, int chunk = WriteChunk)
    {
        var list = new List<byte[]>();
        for (int i = 0; i < data.Length; i += chunk)
        {
            int n = Math.Min(chunk, data.Length - i);
            list.Add(data.Slice(i, n).ToArray());
        }
        return list;
    }

    public static bool TryTakeFrame(List<byte> buffer, out byte command, out byte[] payload)
    {
        command = 0;
        payload = [];
        while (buffer.Count >= 2)
        {
            int start = -1;
            for (int i = 0; i < buffer.Count - 1; i++)
            {
                if (buffer[i] == 0x55 && buffer[i + 1] == 0xAA)
                {
                    start = i;
                    break;
                }
            }
            if (start < 0)
            {
                if (buffer[^1] == 0x55)
                    buffer.RemoveRange(0, buffer.Count - 1);
                else
                    buffer.Clear();
                return false;
            }
            if (buffer.Count < start + 5)
                return false;
            int length = buffer[start + 2] | (buffer[start + 3] << 8);
            if (length < 7 || length > 4096)
            {
                buffer.RemoveAt(start);
                continue;
            }
            if (buffer.Count < start + length)
                return false;
            int sum = 0;
            for (int i = 0; i < length - 2; i++)
                sum += buffer[start + i];
            int got = buffer[start + length - 2] | (buffer[start + length - 1] << 8);
            if ((sum & 0xFFFF) != got)
            {
                buffer.RemoveAt(start);
                continue;
            }
            command = buffer[start + 4];
            int dataLen = length - 7;
            payload = new byte[dataLen];
            for (int i = 0; i < dataLen; i++)
                payload[i] = buffer[start + 5 + i];
            buffer.RemoveRange(0, start + length);
            return true;
        }
        return false;
    }

    public static bool IsDarkFrame(ReadOnlySpan<byte> frame) =>
        frame.Length >= 5 && frame[0] == 0x55 && frame[1] == 0xAA && frame[4] == CmdStopped;

    private static byte[] Build(byte command, ReadOnlySpan<byte> payload)
    {
        int length = payload.Length + 7;
        if (length > ushort.MaxValue)
            throw new ProtocolException("Hongtai frame is too long.");
        var body = new byte[length];
        body[0] = 0x55;
        body[1] = 0xAA;
        body[2] = (byte)length;
        body[3] = (byte)(length >> 8);
        body[4] = command;
        payload.CopyTo(body.AsSpan(5));
        int sum = 0;
        for (int i = 0; i < length - 2; i++)
            sum += body[i];
        body[length - 2] = (byte)sum;
        body[length - 1] = (byte)(sum >> 8);
        return body;
    }
}

public static class HongtaiIdentityParser
{
    public static HongtaiIdentity Parse(string json, int pid, SizePx fallback)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
        var root = doc.RootElement;
        var scope = root;
        if (!Has(root, "width") && !Has(root, "model") && !Has(root, "version")
            && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            scope = data;

        int width = IntOf(scope, "width");
        int height = IntOf(scope, "height");
        string model = StringOf(scope, "model") ?? "?";
        string? version = StringOf(scope, "version");
        var native = width > 0 && height > 0 ? new SizePx(width, height) : fallback;

        if (pid == 0x7788 || LooksLikePf360(model, native))
            return new HongtaiIdentity(HongtaiPath.Family, native, model, version, false, false, null);

        int? major = Major(version);
        if (major is >= 5)
        {
            if (Math.Max(native.Width, native.Height) >= 1600)
                native = new SizePx(Math.Min(native.Width, native.Height), Math.Max(native.Width, native.Height));
            return new HongtaiIdentity(HongtaiPath.V2, native, model, version, false, false, HongtaiCodec.CmdV2Setup);
        }

        double? firmware = FirmwareNumber(version);
        bool namedSkip = model.Contains("F101", StringComparison.OrdinalIgnoreCase)
            || model.Contains("QZ", StringComparison.OrdinalIgnoreCase);
        bool setup = (firmware is null || firmware >= 2.8) && !namedSkip;
        bool bare = firmware is <= 2.8;
        return new HongtaiIdentity(
            HongtaiPath.Majesty,
            native,
            model,
            version,
            setup,
            bare,
            setup ? HongtaiCodec.CmdSetup : null);
    }

    public static int? Major(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;
        var token = version.Split('.')[0].Trim();
        return int.TryParse(token, out var n) ? n : null;
    }

    public static double? FirmwareNumber(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return null;
        version = version.Trim();
        int end = 0;
        bool point = false;
        for (int i = 0; i < version.Length; i++)
        {
            char c = version[i];
            if (char.IsDigit(c))
                end = i + 1;
            else if (c == '.' && !point)
            {
                point = true;
                end = i + 1;
            }
            else
                break;
        }
        if (end == 0)
            return null;
        return double.TryParse(version[..end], System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
    }

    private static bool LooksLikePf360(string model, SizePx native)
    {
        if (model.Contains("TXW818", StringComparison.OrdinalIgnoreCase)
            || model.Contains("PF360", StringComparison.OrdinalIgnoreCase)
            || model.Contains("5.5inch", StringComparison.OrdinalIgnoreCase)
            || model.Contains("Pro Flow", StringComparison.OrdinalIgnoreCase))
            return true;
        var shortSide = Math.Min(native.Width, native.Height);
        var longSide = Math.Max(native.Width, native.Height);
        return (shortSide, longSide) is (480, 960) or (600, 1024);
    }

    private static bool Has(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out _);

    private static int IntOf(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
            return 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var n) => n,
            JsonValueKind.String when int.TryParse(value.GetString(), out var n) => n,
            _ => 0,
        };
    }

    private static string? StringOf(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
            return null;
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.ToString(),
            _ => null,
        };
        text = text?.Trim().Trim('\0');
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

public interface IByteLink
{
    void Write(ReadOnlySpan<byte> data);
    int Read(Span<byte> buffer);
    void DiscardInput();
}

public sealed class ScriptedLink : IByteLink
{
    private readonly Queue<byte> _input = new();
    public List<byte[]> Writes { get; } = [];
    public Func<byte[], byte[]?>? OnWrite { get; set; }

    public void Write(ReadOnlySpan<byte> data)
    {
        var copy = data.ToArray();
        Writes.Add(copy);
        var reply = OnWrite?.Invoke(copy);
        if (reply == null)
            return;
        foreach (var b in reply)
            _input.Enqueue(b);
    }

    public int Read(Span<byte> buffer)
    {
        int n = Math.Min(buffer.Length, _input.Count);
        for (int i = 0; i < n; i++)
            buffer[i] = _input.Dequeue();
        return n;
    }

    public void DiscardInput() => _input.Clear();

    public void Push(ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            _input.Enqueue(b);
    }
}

public sealed class HongtaiSession
{
    private readonly IByteLink _link;
    private readonly int _pid;
    private readonly SizePx _fallback;
    private readonly TimeSpan _resendEvery;
    private readonly TimeSpan _setupTimeout;
    public bool? SetupAcked { get; private set; }
    private DateTimeOffset _lastImage = DateTimeOffset.MinValue;
    private byte[]? _lastPacket;
    public HongtaiIdentity? Identity { get; private set; }
    public bool Started { get; private set; }
    public string? Fault { get; private set; }

    private readonly IPacer _pacer;
    public IReadOnlyList<TimeSpan> Waits => _pacer.Waits;

    public HongtaiSession(IByteLink link, int pid, SizePx fallback, TimeSpan? resendEvery = null, IPacer? pacer = null, TimeSpan? setupTimeout = null)
    {
        _link = link;
        _pid = pid;
        _fallback = fallback;
        _resendEvery = resendEvery ?? TimeSpan.FromSeconds(1);
        _setupTimeout = setupTimeout ?? TimeSpan.FromSeconds(3);
        _pacer = pacer ?? ImmediatePacer.Instance;
    }

    public HongtaiIdentity Open(Func<string, byte[]>? frameJson = null)
    {
        _link.Write(HongtaiCodec.FlushMarker);
        _pacer.Wait(TimeSpan.FromMilliseconds(100));
        _link.Write(HongtaiCodec.FlushZeros);
        _pacer.Wait(TimeSpan.FromMilliseconds(150));
        _link.DiscardInput();
        _link.Write(HongtaiCodec.Info());
        var payload = ReadFrame(HongtaiCodec.CmdInfo, TimeSpan.FromSeconds(2));
        var json = Encoding.UTF8.GetString(payload).Trim('\0', ' ', '\r', '\n');
        if (frameJson != null)
            json = Encoding.UTF8.GetString(frameJson(json));
        try
        {
            Identity = HongtaiIdentityParser.Parse(json, _pid, _fallback);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new ProtocolException("The panel's info was not JSON: " + ex.Message);
        }
        if (Identity.Path == HongtaiPath.V2)
        {
            _link.Write(HongtaiCodec.V2Setup());
            _pacer.Wait(TimeSpan.FromMilliseconds(200));
            _link.Write(HongtaiCodec.Brightness(95));
            _pacer.Wait(TimeSpan.FromMilliseconds(200));
            _link.Write(HongtaiCodec.Live());
            Started = true;
        }
        else if (Identity.SendSetup15)
        {
            _link.Write(HongtaiCodec.MajestySetup());
            try
            {
                ReadFrame(HongtaiCodec.CmdSetup, _setupTimeout);
                SetupAcked = true;
            }
            catch (ProtocolException)
            {
                SetupAcked = false;
            }
        }
        return Identity;
    }

    public byte[] Show(ReadOnlySpan<byte> jpeg, DateTimeOffset now)
    {
        var id = Identity ?? throw new ProtocolException("Panel is not open.");
        byte[] packet = id.BareJpeg ? jpeg.ToArray() : HongtaiCodec.ImagePacket(jpeg);
        if (id.Path == HongtaiPath.Majesty && !Started)
        {
            _link.Write(HongtaiCodec.Brightness(95));
            _link.Write(HongtaiCodec.Live());
            Started = true;
        }
        _link.Write(packet);
        _lastPacket = packet;
        _lastImage = now;
        return packet;
    }

    public bool KeepaliveDue(DateTimeOffset now) =>
        _lastPacket != null && now - _lastImage >= _resendEvery;

    public void Resend(DateTimeOffset now)
    {
        if (_lastPacket == null)
            return;
        _link.Write(_lastPacket);
        _lastImage = now;
    }

    /// <summary>Writes the desk's cached wire bytes and moves <see cref="_lastImage"/> with them.</summary>
    public void ResendCached(byte[] packet, DateTimeOffset now)
    {
        if (packet.Length == 0)
            return;
        _lastPacket = packet;
        _link.Write(packet);
        _lastImage = now;
    }

    public void SetBrightness(int percent)
    {
        var id = Identity ?? throw new ProtocolException("Panel is not open.");
        if (id.Path == HongtaiPath.Family)
            _link.Write(HongtaiCodec.Brightness(percent));
    }

    public void Close()
    {
        if (Identity == null)
            return;
        var firmware = HongtaiIdentityParser.FirmwareNumber(Identity.Version);
        var familyClose = _pid == 0x7788 && Identity.Path == HongtaiPath.Family && firmware >= 3.1;
        if (familyClose)
            _link.Write(HongtaiCodec.CloseFamily());
        else
            _link.Write(HongtaiCodec.FlushMarker);
    }

    private readonly List<byte> _inbox = [];

    public void Ingest(ReadOnlySpan<byte> incoming)
    {
        foreach (var b in incoming)
            _inbox.Add(b);
        while (HongtaiCodec.TryTakeFrame(_inbox, out var command, out _))
        {
            if (command == HongtaiCodec.CmdStopped)
                Fault = "The panel said FF: it went dark and should be opened again after it rests.";
        }
    }

    private byte[] ReadFrame(byte command, TimeSpan timeout)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var scratch = new byte[512];
        while (clock.Elapsed <= timeout)
        {
            int n = _link.Read(scratch);
            if (n > 0)
            {
                for (int i = 0; i < n; i++)
                    _inbox.Add(scratch[i]);
            }
            if (HongtaiCodec.TryTakeFrame(_inbox, out var got, out var payload) && got == command)
                return payload;
            if (n <= 0 && clock.Elapsed <= timeout)
                _pacer.Wait(TimeSpan.FromMilliseconds(20));
        }
        throw new ProtocolException($"The panel did not answer 0x{command:X2}.");
    }
}

public sealed class SleepPacer : IPacer
{
    private readonly List<TimeSpan> _waits = [];
    public IReadOnlyList<TimeSpan> Waits => _waits;
    public void Wait(TimeSpan delay)
    {
        if (delay > TimeSpan.Zero)
            Thread.Sleep(delay);
        _waits.Add(delay);
    }
}

public interface IPacer
{
    IReadOnlyList<TimeSpan> Waits { get; }
    void Wait(TimeSpan delay);
}

public sealed class ImmediatePacer : IPacer
{
    public static readonly ImmediatePacer Instance = new();
    public IReadOnlyList<TimeSpan> Waits { get; } = [];
    public void Wait(TimeSpan delay) { }
}

public sealed class RecordingPacer : IPacer
{
    private readonly List<TimeSpan> _waits = [];
    private readonly Action<TimeSpan>? _onWait;
    public RecordingPacer(Action<TimeSpan>? onWait = null) => _onWait = onWait;
    public IReadOnlyList<TimeSpan> Waits => _waits;
    public void Wait(TimeSpan delay)
    {
        _waits.Add(delay);
        _onWait?.Invoke(delay);
    }
}

public sealed class ProtocolException : Exception
{
    public ProtocolException(string message) : base(message) { }
}
