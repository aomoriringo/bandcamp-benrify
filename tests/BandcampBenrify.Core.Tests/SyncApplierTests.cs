using System.Text.Json;
using BandcampBenrify.Core.Sync;

namespace BandcampBenrify.Core.Tests;

public sealed class SyncApplierTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(9));

    private static TrackInfo Track(long id, string? title = null) => new()
    {
        TrackId = id,
        Title = title ?? $"Song {id}",
        Artist = "Artist",
        AlbumTitle = "Album",
        TrackUrl = $"https://x.bandcamp.com/track/song-{id}",
    };

    /// <summary>A = [1, 2]、B = [2, 3]。</summary>
    private static LibrarySyncTarget CreateTarget(params long[] checkedIds) => new(
        new QueueLibrary
        {
            SelectedId = "A",
            Queues =
            [
                new SavedQueue { Id = "A", Name = "A", Tracks = [Track(1), Track(2)] },
                new SavedQueue { Id = "B", Name = "B", Tracks = [Track(2), Track(3)] },
            ],
        },
        checkedIds);

    private static SyncOperation Move(long trackId, string from, string to, long seq = 1, string? title = null) =>
        new(seq, SyncKind.Move, SyncTrack.From(Track(trackId, title)), At, from, to);

    private static SyncOperation Check(long trackId, bool value, long seq = 1) =>
        new(seq, value ? SyncKind.Check : SyncKind.Uncheck, SyncTrack.From(Track(trackId)), At);

    private static long[] Ids(LibrarySyncTarget target, string queueId) =>
        [.. target.Library.Queues.Single(q => q.Id == queueId).Tracks.Select(t => t.TrackId)];

    private static void AssertMove(SyncOperation operation, SyncOutcome outcome, long[] a, long[] b, bool skipped)
    {
        var target = CreateTarget();

        var result = Assert.Single(SyncApplier.Apply(target, [operation], 0));

        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(skipped, result.IsSkipped);
        Assert.Equal(operation.Track.Title, result.Title);
        Assert.Equal(a, Ids(target, "A"));
        Assert.Equal(b, Ids(target, "B"));
    }

    [Fact]
    public void Move_MovesToEndOfTarget() => AssertMove(Move(1, "A", "B"), SyncOutcome.Applied, [2], [2, 3, 1], skipped: false);

    [Fact]
    public void Move_AlreadyInTarget_OnlyRemovesFromSource() => AssertMove(Move(2, "A", "B"), SyncOutcome.Applied, [1], [2, 3], skipped: false);

    [Fact]
    public void Move_GoneFromSourceButInTarget_IsAlreadyDone() => AssertMove(Move(3, "A", "B"), SyncOutcome.AlreadyDone, [1, 2], [2, 3], skipped: false);

    [Fact]
    public void Move_GoneFromBoth_IsSkipped() => AssertMove(Move(9, "A", "B"), SyncOutcome.TrackMissing, [1, 2], [2, 3], skipped: true);

    [Fact]
    public void Move_SourceQueueDeleted_IsSkipped() => AssertMove(Move(1, "X", "B"), SyncOutcome.SourceQueueMissing, [1, 2], [2, 3], skipped: true);

    [Fact]
    public void Move_TargetQueueDeleted_KeepsTrackInSource() => AssertMove(Move(1, "A", "X"), SyncOutcome.TargetQueueMissing, [1, 2], [2, 3], skipped: true);

    [Fact]
    public void Move_SameQueue_ChangesNothing() => AssertMove(Move(1, "A", "A"), SyncOutcome.AlreadyDone, [1, 2], [2, 3], skipped: false);

    [Fact]
    public void Move_UsesPcTrackInfo()
    {
        var target = CreateTarget();

        SyncApplier.Apply(target, [Move(1, "A", "B", title: "iPhone 側の古い題名")], 0);

        Assert.Equal("Song 1", target.Library.Queues.Single(q => q.Id == "B").Tracks[^1].Title);
    }

    [Fact]
    public void Check_TrackInNoQueue_IsApplied()
    {
        var target = CreateTarget();

        var result = Assert.Single(SyncApplier.Apply(target, [Check(9, true)], 0));

        Assert.Equal(SyncOutcome.Applied, result.Outcome);
        Assert.Equal([9L], target.CheckedIds);
    }

    [Fact]
    public void Apply_RunsInSeqOrder()
    {
        var target = CreateTarget();

        var results = SyncApplier.Apply(target, [Check(1, false, seq: 2), Check(1, true, seq: 1)], 0);

        Assert.Empty(target.CheckedIds);
        Assert.Equal([1L, 2L], results.Select(r => r.Seq));
    }

    [Fact]
    public void Apply_SkipsUpToLastSeq()
    {
        var target = CreateTarget();

        var results = SyncApplier.Apply(target, [Check(1, true, 1), Check(2, true, 2), Check(3, true, 3)], 2);

        Assert.Equal(3, Assert.Single(results).Seq);
        Assert.Equal([3L], target.CheckedIds);
    }

    [Fact]
    public void Json_WritesNamesAndRoundTrips()
    {
        var operation = Move(1, "A", "B", seq: 7);
        var json = JsonSerializer.Serialize(operation);

        Assert.Contains("\"Move\"", json);
        Assert.Equal(operation, JsonSerializer.Deserialize<SyncOperation>(json));
        Assert.Contains("\"TrackMissing\"", JsonSerializer.Serialize(new SyncResult(1, SyncKind.Move, "t", SyncOutcome.TrackMissing)));
    }
}
