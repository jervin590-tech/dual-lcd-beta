using DualLcd.Core;

namespace DualLcd.Session;

/// <summary>One desktop duplication bound to one output.</summary>
public interface ICaptureSource : IDisposable
{
    int OutputIndex { get; }
    void Pump(CapturedDesktop target, CancellationToken cancel);
}

/// <summary>
/// Gives every screen in Virtual Monitor mode its own capture of its own virtual monitor, so two
/// virtual screens never mirror each other. Each worker opens its source while excluding the
/// outputs other workers already hold, and writes into <see cref="ScreenChannel.OwnCapture"/>.
/// </summary>
public sealed class PerChannelCapture
{
    public delegate ICaptureSource Opener(int width, int height, IReadOnlySet<int> exclude);

    private readonly ScreenDesk _desk;
    private readonly Opener _open;
    private readonly object _gate = new();
    private readonly Dictionary<string, Worker> _workers = new();
    private readonly Dictionary<string, int> _claimed = new();
    private readonly TimeSpan _retry;

    public PerChannelCapture(ScreenDesk desk, Opener open, TimeSpan? retry = null)
    {
        _desk = desk;
        _open = open;
        _retry = retry ?? TimeSpan.FromSeconds(2);
    }

    public IReadOnlyDictionary<string, int> Claimed
    {
        get
        {
            lock (_gate)
                return new Dictionary<string, int>(_claimed);
        }
    }

    public int Opened { get; private set; }

    public static SizePx WantedSize(ScreenDesk desk, ScreenChannel channel) => TurnkeyFixServices.VirtualSize(desk, channel);

    public void Sync()
    {
        var wanted = new[] { _desk.Jungle, _desk.Trofeo }
            .Where(c => !_desk.Simulation && !c.Hidden && c.Mode == ScreenMode.VirtualMonitor)
            .ToDictionary(c => c.Slot);
        List<Worker> stop;
        lock (_gate)
        {
            stop = _workers.Where(pair => !wanted.ContainsKey(pair.Key) || pair.Value.Size != WantedSize(_desk, wanted[pair.Key])).Select(pair => pair.Value).ToList();
            foreach (var worker in stop)
                _workers.Remove(worker.Channel.Slot);
        }
        foreach (var worker in stop)
            worker.Stop();
        foreach (var channel in wanted.Values)
        {
            lock (_gate)
            {
                if (_workers.ContainsKey(channel.Slot))
                    continue;
                var worker = new Worker(this, channel, WantedSize(_desk, channel));
                _workers[channel.Slot] = worker;
                worker.Start();
            }
        }
    }

    public void StopAll()
    {
        List<Worker> all;
        lock (_gate)
        {
            all = _workers.Values.ToList();
            _workers.Clear();
        }
        foreach (var worker in all)
            worker.Stop();
    }

    private ICaptureSource OpenFor(ScreenChannel channel, SizePx size)
    {
        lock (_gate)
        {
            var exclude = new HashSet<int>(_claimed.Where(pair => pair.Key != channel.Slot).Select(pair => pair.Value));
            var source = _open(size.Width, size.Height, exclude);
            if (exclude.Contains(source.OutputIndex))
            {
                source.Dispose();
                throw new InvalidOperationException("That virtual monitor is already used by the other screen.");
            }
            _claimed[channel.Slot] = source.OutputIndex;
            Opened++;
            return source;
        }
    }

    private void Release(ScreenChannel channel)
    {
        lock (_gate)
            _claimed.Remove(channel.Slot);
    }

    private sealed class Worker
    {
        private readonly PerChannelCapture _owner;
        private readonly CancellationTokenSource _stop = new();
        private Thread? _thread;
        private string? _lastError;

        public Worker(PerChannelCapture owner, ScreenChannel channel, SizePx size)
        {
            _owner = owner;
            Channel = channel;
            Size = size;
            Target = new CapturedDesktop { Size = size };
        }

        public ScreenChannel Channel { get; }
        public SizePx Size { get; }
        public CapturedDesktop Target { get; }

        public void Start()
        {
            Channel.OwnCapture = Target;
            _thread = new Thread(Run) { IsBackground = true, Name = "DualLcd.Capture." + Channel.Slot, Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public void Stop()
        {
            _stop.Cancel();
            _thread?.Join(TimeSpan.FromSeconds(3));
            if (ReferenceEquals(Channel.OwnCapture, Target))
                Channel.OwnCapture = null;
            _owner.Release(Channel);
            _stop.Dispose();
        }

        private void Run()
        {
            var cancel = _stop.Token;
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    using var source = _owner.OpenFor(Channel, Size);
                    Target.AccessLost = false;
                    _lastError = null;
                    source.Pump(Target, cancel);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Target.AccessLost = true;
                    if (_lastError != ex.Message)
                    {
                        _lastError = ex.Message;
                        _owner._desk.AddNote($"Capture ({Channel.Slot}): {ex.Message}");
                    }
                }
                finally
                {
                    _owner.Release(Channel);
                }
                if (!cancel.IsCancellationRequested)
                    cancel.WaitHandle.WaitOne(_owner._retry);
            }
        }
    }
}
