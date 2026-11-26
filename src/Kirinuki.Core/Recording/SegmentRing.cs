namespace Kirinuki.Core.Recording;

/// <summary>One finished chunk of the always-on recording, on disk.</summary>
public sealed record ReplaySegment(string Path, TimeSpan Start, TimeSpan Duration, long Bytes)
{
    public TimeSpan End => Start + Duration;
}

/// <summary>
/// The ledger behind the always-on recording: it keeps recording in short segments and
/// only remembers the ones inside the configured window. Older segments are handed back
/// so the caller can delete the files, which is what keeps the folder from growing.
/// </summary>
public sealed class SegmentRing
{
    private readonly List<ReplaySegment> _segments = [];

    public SegmentRing(TimeSpan retention)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        Retention = retention;
    }

    /// <summary>How far back the buffer can reach. Changing it takes effect on the next <see cref="Prune"/>.</summary>
    public TimeSpan Retention { get; set; }

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<ReplaySegment> Segments => _segments;

    public TimeSpan Buffered => _segments.Aggregate(TimeSpan.Zero, (total, s) => total + s.Duration);

    public long Bytes => _segments.Sum(s => s.Bytes);

    /// <summary>Records a finished segment and returns the ones that have aged out.</summary>
    public IReadOnlyList<ReplaySegment> Add(ReplaySegment segment)
    {
        _segments.Add(segment);
        return Prune();
    }

    /// <summary>
    /// Drops the oldest segments while the rest still cover the window. Whole segments are
    /// kept, so the buffer holds the window plus at most the segment being written.
    /// </summary>
    public IReadOnlyList<ReplaySegment> Prune()
    {
        var expired = new List<ReplaySegment>();
        var buffered = Buffered;
        while (_segments.Count > 1 && buffered - _segments[0].Duration >= Retention)
        {
            buffered -= _segments[0].Duration;
            expired.Add(_segments[0]);
            _segments.RemoveAt(0);
        }
        return expired;
    }

    /// <summary>
    /// The newest segments that together cover <paramref name="window"/>, oldest first.
    /// Because whole segments are taken, the result can be a little longer than the window.
    /// </summary>
    public IReadOnlyList<ReplaySegment> SelectLast(TimeSpan window)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        var taken = 0;
        var covered = TimeSpan.Zero;
        for (var i = _segments.Count - 1; i >= 0 && covered < window; i--)
        {
            covered += _segments[i].Duration;
            taken++;
        }
        return _segments.GetRange(_segments.Count - taken, taken);
    }

    /// <summary>Empties the ring and returns what was in it, for cleanup.</summary>
    public IReadOnlyList<ReplaySegment> DrainAll()
    {
        var all = _segments.ToList();
        _segments.Clear();
        return all;
    }
}
