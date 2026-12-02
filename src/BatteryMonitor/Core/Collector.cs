using System.Diagnostics;

namespace BatteryMonitor.Core;

/// <summary>
/// Polls the battery on a background loop, keeps unflushed samples in RAM and
/// batch-writes them to the store every <see cref="FlushInterval"/> (or after every
/// sample when polling is that slow anyway). The GUI combines <see cref="PendingSnapshot"/>
/// with the store, so it always shows data that has not hit disk yet.
/// </summary>
public sealed class Collector : IDisposable
{
    public static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(60);

    private readonly IBatteryReader _reader;
    private readonly SampleStore _store;
    private readonly object _pendingLock = new();
    private readonly object _flushLock = new();
    private readonly List<Sample> _pending = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Timer _flushTimer;
    private CancellationTokenSource _wake = new();
    private TimeSpan _interval;
    private BatteryInfo? _storedInfo;
    private Task? _loop;

    public event Action<Sample>? SampleCollected;

    public Sample? Latest { get; private set; }
    public BatteryInfo? LatestInfo { get; private set; }
    public MemoryMonitor Memory { get; } = new();
    public string SourceName => _reader.SourceName;
    public bool Paused { get; set; }

    public Collector(IBatteryReader reader, SampleStore store, TimeSpan interval)
    {
        _reader = reader;
        _store = store;
        _interval = interval;
        _storedInfo = store.LatestInfo();
        LatestInfo = _storedInfo;
        _flushTimer = new Timer(_ => Flush(), null, FlushInterval, FlushInterval);
    }

    public TimeSpan Interval
    {
        get => _interval;
        set
        {
            _interval = value;
            PollNow();
        }
    }

    public void Start() => _loop ??= Task.Run(RunAsync);

    /// <summary>Wakes the loop for an immediate poll (interval change, resume from sleep).</summary>
    public void PollNow()
    {
        try { _wake.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            if (!Paused) PollOnce();

            // Dispose the previous linked source, or its registration on _stop leaks every poll.
            var previous = _wake;
            _wake = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            previous.Dispose();
            try
            {
                await Task.Delay(_interval, _wake.Token);
            }
            catch (OperationCanceledException)
            {
                // Woken early or stopping; the loop condition decides which.
            }
        }
    }

    private void PollOnce()
    {
        BatteryReading? reading;
        try
        {
            reading = _reader.Read();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Battery read failed");
            return;
        }
        Memory.Sample();
        if (reading is null) return;

        var (sample, info) = reading;
        lock (_pendingLock) _pending.Add(sample);
        Latest = sample;
        LatestInfo = info;

        if (!info.SameMeasurements(_storedInfo))
        {
            try
            {
                _store.InsertInfo(sample.TimestampMs, info);
                _storedInfo = info;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Storing battery info failed");
            }
        }

        if (_interval >= FlushInterval) Flush();

        try
        {
            SampleCollected?.Invoke(sample);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "SampleCollected handler failed");
        }
    }

    /// <summary>Writes pending samples to disk. Safe to call from any thread.</summary>
    public void Flush()
    {
        lock (_flushLock)
        {
            Sample[] batch;
            lock (_pendingLock) batch = [.. _pending];
            if (batch.Length == 0) return;
            try
            {
                _store.Insert(batch);
                lock (_pendingLock) _pending.RemoveRange(0, Math.Min(batch.Length, _pending.Count));
            }
            catch (Exception ex)
            {
                // Keep them pending and retry on the next flush.
                Log.Error(ex, $"Flushing {batch.Length} samples failed");
            }
        }
    }

    public Sample[] PendingSnapshot()
    {
        lock (_pendingLock) return [.. _pending];
    }

    public void Dispose()
    {
        _stop.Cancel();
        _flushTimer.Dispose();
        try { _loop?.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        Flush();
        _reader.Dispose();
    }
}

/// <summary>Tracks this process's private memory each poll for the calculator's "actual" figure.</summary>
public sealed class MemoryMonitor
{
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly object _gate = new();
    private double _sum;
    private long _count;

    public long CurrentBytes { get; private set; }

    public long AverageBytes
    {
        get { lock (_gate) return _count == 0 ? CurrentBytes : (long)(_sum / _count); }
    }

    public void Sample()
    {
        _process.Refresh();
        long bytes = _process.PrivateMemorySize64;
        lock (_gate)
        {
            CurrentBytes = bytes;
            _sum += bytes;
            _count++;
        }
    }
}

/// <summary>Deletes history older than the retention window on startup, hourly, and on demand.</summary>
public sealed class RetentionService : IDisposable
{
    private static readonly TimeSpan Period = TimeSpan.FromHours(1);
    private readonly SampleStore _store;
    private readonly Func<TimeSpan> _retention;
    private readonly TimeProvider _clock;
    private readonly Timer _timer;
    private readonly object _gate = new();

    public RetentionService(SampleStore store, Func<TimeSpan> retention, TimeProvider? clock = null)
    {
        _store = store;
        _retention = retention;
        _clock = clock ?? TimeProvider.System;
        _timer = new Timer(_ => RunNow(), null, TimeSpan.FromSeconds(10), Period);
    }

    public long RunNow()
    {
        lock (_gate)
        {
            try
            {
                long cutoff = _clock.GetUtcNow().Subtract(_retention()).ToUnixTimeMilliseconds();
                long deleted = _store.DeleteOlderThan(cutoff);
                if (deleted > 0) _store.Compact();
                return deleted;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Retention cleanup failed");
                return 0;
            }
        }
    }

    public void Dispose() => _timer.Dispose();
}
