using Kirinuki.Core.Recording;

namespace Kirinuki.Core.Tests;

public class SegmentRingTests
{
    private static ReplaySegment Segment(int index, double seconds = 10, long bytes = 1000) =>
        new($"seg-{index}.mp4", TimeSpan.FromSeconds(index * seconds), TimeSpan.FromSeconds(seconds), bytes);

    [Fact]
    public void AddKeepsSegmentsInsideTheRetentionWindow()
    {
        var ring = new SegmentRing(TimeSpan.FromSeconds(30));

        for (var i = 0; i < 3; i++) Assert.Empty(ring.Add(Segment(i)));

        Assert.Equal(TimeSpan.FromSeconds(30), ring.Buffered);
        Assert.Equal(3000, ring.Bytes);
    }

    [Fact]
    public void AddReturnsSegmentsThatFellOutOfTheWindow()
    {
        var ring = new SegmentRing(TimeSpan.FromSeconds(30));
        for (var i = 0; i < 3; i++) ring.Add(Segment(i));

        var expired = ring.Add(Segment(3));

        Assert.Equal(["seg-0.mp4"], expired.Select(s => s.Path));
        Assert.Equal(["seg-1.mp4", "seg-2.mp4", "seg-3.mp4"], ring.Segments.Select(s => s.Path));
        Assert.Equal(TimeSpan.FromSeconds(30), ring.Buffered);
    }

    [Fact]
    public void SelectLastReturnsTheNewestSegmentsCoveringTheWindowOldestFirst()
    {
        var ring = new SegmentRing(TimeSpan.FromMinutes(5));
        for (var i = 0; i < 6; i++) ring.Add(Segment(i));

        var chosen = ring.SelectLast(TimeSpan.FromSeconds(25));

        // 25 seconds needs three 10 second segments, so the clip may run a little long.
        Assert.Equal(["seg-3.mp4", "seg-4.mp4", "seg-5.mp4"], chosen.Select(s => s.Path));
    }

    [Fact]
    public void SelectLastReturnsEverythingWhenLessIsBuffered()
    {
        var ring = new SegmentRing(TimeSpan.FromMinutes(5));
        ring.Add(Segment(0));
        ring.Add(Segment(1));

        Assert.Equal(2, ring.SelectLast(TimeSpan.FromMinutes(5)).Count);
    }

    [Fact]
    public void SelectLastWithNothingBufferedReturnsNothing() =>
        Assert.Empty(new SegmentRing(TimeSpan.FromMinutes(5)).SelectLast(TimeSpan.FromMinutes(1)));

    [Fact]
    public void SelectLastRejectsAnEmptyWindow() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new SegmentRing(TimeSpan.FromMinutes(5)).SelectLast(TimeSpan.Zero));

    [Fact]
    public void PruneAppliesAShorterRetentionImmediately()
    {
        var ring = new SegmentRing(TimeSpan.FromMinutes(1));
        for (var i = 0; i < 6; i++) ring.Add(Segment(i));

        ring.Retention = TimeSpan.FromSeconds(20);
        var expired = ring.Prune();

        Assert.Equal(["seg-0.mp4", "seg-1.mp4", "seg-2.mp4", "seg-3.mp4"], expired.Select(s => s.Path));
        Assert.Equal(TimeSpan.FromSeconds(20), ring.Buffered);
    }

    [Fact]
    public void DrainAllEmptiesTheRing()
    {
        var ring = new SegmentRing(TimeSpan.FromMinutes(5));
        ring.Add(Segment(0));

        Assert.Single(ring.DrainAll());
        Assert.Empty(ring.Segments);
        Assert.Equal(TimeSpan.Zero, ring.Buffered);
        Assert.Equal(0, ring.Bytes);
    }

    [Fact]
    public void TheRingNeverGrowsPastTheRetentionWindow()
    {
        var ring = new SegmentRing(TimeSpan.FromSeconds(30));

        for (var i = 0; i < 20; i++) ring.Add(Segment(i));

        // Exactly the window, so the folder holds that plus the segment being written.
        Assert.Equal(TimeSpan.FromSeconds(30), ring.Buffered);
        Assert.Equal(3, ring.Segments.Count);
        Assert.Equal(3, ring.SelectLast(TimeSpan.FromSeconds(30)).Count);
    }

    [Fact]
    public void ARetentionShorterThanOneSegmentStillKeepsTheNewestOne()
    {
        var ring = new SegmentRing(TimeSpan.FromSeconds(5));

        ring.Add(Segment(0));
        var expired = ring.Add(Segment(1));

        Assert.Equal(["seg-0.mp4"], expired.Select(s => s.Path));
        Assert.Single(ring.Segments);
    }
}
