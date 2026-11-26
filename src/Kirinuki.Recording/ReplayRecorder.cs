using Kirinuki.Core.Recording;

namespace Kirinuki.Recording;

public sealed record ReplayOptions(RecordingOptions Recording, string Folder, TimeSpan Retention);

/// <summary>
/// The always-on recording. It keeps capturing into short segment files and deletes the
/// ones that fall outside the configured window, so the last few minutes can be saved
/// after the fact without ever filling the disk. Saving joins the segments as they are,
/// which takes a second or two instead of re-encoding minutes of video.
/// </summary>
public sealed class ReplayRecorder : IDisposable
{
    public const string SegmentPrefix = "seg-";

    /// <summary>Shorter segments waste less at the edges; longer ones rotate less often.</summary>
    public static readonly TimeSpan SegmentLength = TimeSpan.FromSeconds(10);

    /// <summary>Below this much free space the buffer stops rather than filling the drive.</summary>
    public const long MinimumFreeBytes = 5L * 1024 * 1024 * 1024;

    private readonly SegmentRing _ring;
    private readonly string _folder;
    private readonly object _gate = new();
    private readonly Timer _rotation;
    private EncoderSink? _current;
    private int _sequence;
    private bool _started;
    private bool _stopped;

    public ReplayRecorder(IntPtr monitor, ReplayOptions options)
    {
        _folder = options.Folder;
        _ring = new SegmentRing(options.Retention);
        Session = new CaptureSession(monitor, options.Recording);
        _rotation = new Timer(_ => RotateSafely(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The live capture, which a manual recording can attach itself to as well.</summary>
    public CaptureSession Session { get; }

    public string Folder => _folder;

    /// <summary>How far back the buffer currently reaches.</summary>
    public TimeSpan Buffered
    {
        get { lock (_gate) return _ring.Buffered + (_current?.Duration ?? TimeSpan.Zero); }
    }

    /// <summary>What the segment files take up on disk.</summary>
    public long Bytes
    {
        get { lock (_gate) return _ring.Bytes + FileLength(_current?.Path); }
    }

    public TimeSpan Retention
    {
        get { lock (_gate) return _ring.Retention; }
        set
        {
            IReadOnlyList<ReplaySegment> expired;
            lock (_gate)
            {
                _ring.Retention = value;
                expired = _ring.Prune();
            }
            Delete(expired);
        }
    }

    /// <summary>Raised when the buffer had to stop: no disk space, or the folder went away.</summary>
    public event Action<string>? Failed;

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            _started = true;
        }

        Directory.CreateDirectory(_folder);
        CleanLeftovers(_folder);
        if (FreeBytes(_folder) is { } free && free < MinimumFreeBytes)
        {
            throw new IOException($"空き容量が足りません（残り {free / 1024 / 1024 / 1024.0:0.0}GB）。");
        }

        Rotate();
        Session.Start();
        _rotation.Change(SegmentLength, SegmentLength);
    }

    /// <summary>
    /// Saves the last <paramref name="window"/> into one file. Whole segments are taken, so
    /// the clip can start up to a segment early.
    /// </summary>
    public TrimResult Save(TimeSpan window, string destinationPath, bool keepAudio = true,
        IList<string>? log = null)
    {
        // Close the segment in progress first; it holds the moment the user just saw.
        Rotate();

        IReadOnlyList<ReplaySegment> chosen;
        lock (_gate) chosen = _ring.SelectLast(window);
        if (chosen.Count == 0) throw new InvalidOperationException("まだ保存できる映像がありません。");

        return Mp4Concat.Join(chosen.Select(s => s.Path).ToList(), destinationPath, keepAudio, log);
    }

    /// <summary>Starts a new segment file and books the finished one into the ring.</summary>
    private void Rotate()
    {
        EncoderSink? finished;
        lock (_gate)
        {
            if (_stopped) return;
            var next = new EncoderSink(Session, NextPath());
            finished = _current;
            if (finished is null) Session.Add(next);
            else Session.Replace(finished, next);
            _current = next;
        }

        if (finished is null) return;
        finished.Dispose();

        IReadOnlyList<ReplaySegment> expired;
        lock (_gate)
        {
            expired = _ring.Add(new ReplaySegment(finished.Path, finished.StartedAt, finished.Duration,
                FileLength(finished.Path)));
        }
        Delete(expired);
    }

    private void RotateSafely()
    {
        try
        {
            if (FreeBytes(_folder) is { } free && free < MinimumFreeBytes)
            {
                StopBuffering();
                Failed?.Invoke($"空き容量が少なくなったため常時録画を止めました（残り {free / 1024 / 1024 / 1024.0:0.0}GB）。");
                return;
            }
            Rotate();
        }
        catch (Exception e)
        {
            StopBuffering();
            Failed?.Invoke($"常時録画を続けられませんでした。{e.Message}");
        }
    }

    /// <summary>Stops rotating but leaves what is already buffered in place.</summary>
    private void StopBuffering() => _rotation.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

    private string NextPath() => Path.Combine(_folder, $"{SegmentPrefix}{++_sequence:00000}.mp4");

    /// <summary>
    /// Segments left behind by a crash are of no use on the next run, and they would
    /// otherwise sit on the disk forever.
    /// </summary>
    public static void CleanLeftovers(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.EnumerateFiles(folder, SegmentPrefix + "*.mp4"))
            {
                TryDelete(file);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void Delete(IReadOnlyList<ReplaySegment> segments)
    {
        foreach (var segment in segments) TryDelete(segment.Path);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A file still held by the encoder is picked up by the next cleanup.
        }
    }

    private static long FileLength(string? path)
    {
        if (path is null) return 0;
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Free space on the drive the buffer lives on, or null when it cannot be read.</summary>
    public static long? FreeBytes(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return root is null ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopped) return;
            _stopped = true;
        }
        _rotation.Dispose();
        var current = _current;
        _current = null;
        if (current is not null)
        {
            Session.Remove(current);
            current.Dispose();
        }
        Session.Dispose();

        // The buffer is deliberately not kept across runs: it is scratch space.
        if (current is not null) TryDelete(current.Path);
        Delete(_ring.DrainAll());
    }
}
