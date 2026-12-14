using BandcampBenrify.Core.Sync;

namespace BandcampBenrify.Core.Tests;

/// <summary>Windows の画面の代わり。呼ばれた順番を残す。</summary>
internal sealed class FakeDesk() : LibrarySyncTarget(CreateLibrary(), []), ISyncDesk
{
    public List<string> Calls { get; } = [];

    public SyncRefusal? Unavailable { get; set; }

    public bool BackupFails { get; set; }

    public bool SaveFails { get; set; }

    IReadOnlyCollection<long> ISyncDesk.CheckedIds => CheckedIds;

    public void Backup()
    {
        Calls.Add("Backup");
        if (BackupFails)
        {
            throw new IOException("写しを書けない");
        }
    }

    public void Save()
    {
        Calls.Add("Save");
        if (SaveFails)
        {
            throw new IOException("保存できない");
        }
    }

    public override void Move(long trackId, string fromQueueId, string toQueueId)
    {
        Calls.Add("Move");
        base.Move(trackId, fromQueueId, toQueueId);
    }

    public long[] Ids(string queueId) => [.. Library.Queues.Single(q => q.Id == queueId).Tracks.Select(t => t.TrackId)];

    public static TrackInfo Track(long id) => new() { TrackId = id, Title = $"Song {id}", Artist = "Artist", AlbumTitle = "Album" };

    /// <summary>A = [1, 2]、B = [2, 3]。</summary>
    private static QueueLibrary CreateLibrary() => new()
    {
        SelectedId = "A",
        Queues =
        [
            new SavedQueue { Id = "A", Name = "A", Tracks = [Track(1), Track(2)] },
            new SavedQueue { Id = "B", Name = "B", Tracks = [Track(2), Track(3)] },
        ],
    };
}

public sealed class SyncHostTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "benrify-host-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDesk _desk = new();
    private readonly SyncPairing _pairing;
    private readonly SyncHost _host;

    public SyncHostTests()
    {
        _pairing = SyncPairing.Load(Path.Combine(_dir, "sync.json"), new FakeProtector());
        _pairing.Enable();
        _pairing.Authorize(_pairing.CreateLink("PC", ["x"], 1).Token, "P1");
        _host = new SyncHost(_pairing, _desk, TimeProvider.System);
    }

    private static SyncOperation Move(long seq, long trackId, string from = "A", string to = "B") =>
        new(seq, SyncKind.Move, SyncTrack.From(FakeDesk.Track(trackId)), DateTimeOffset.Now, from, to);

    private static SyncOperation Check(long seq, long trackId) =>
        new(seq, SyncKind.Check, SyncTrack.From(FakeDesk.Track(trackId)), DateTimeOffset.Now);

    [Fact]
    public void Sync_BacksUpThenSavesThenCommits()
    {
        var response = _host.Sync([Move(1, 1), Check(2, 3)]);

        Assert.Null(response.Refusal);
        Assert.Equal(["Backup", "Move", "Save"], _desk.Calls);
        Assert.Equal(2, _pairing.LastSeq);
        Assert.NotNull(_pairing.LastSyncAt);
        Assert.Equal(_pairing.PcId, response.Snapshot!.PcId);
        Assert.Equal([2L, 3L, 1L], response.Snapshot.Library.Queues[1].Tracks.Select(t => t.TrackId));
        Assert.Equal([3L], response.Snapshot.CheckedIds);
        Assert.All(response.Results, r => Assert.Equal(SyncOutcome.Applied, r.Outcome));
    }

    [Fact]
    public void Sync_WithoutNewOperations_DoesNotBackUpOrSave()
    {
        var response = _host.Sync([]);

        Assert.Null(response.Refusal);
        Assert.NotNull(response.Snapshot);
        Assert.Empty(_desk.Calls);
        Assert.NotNull(_pairing.LastSyncAt);
    }

    [Fact]
    public void Sync_Repeated_ReturnsPreviousResults()
    {
        SyncOperation[] operations = [Move(1, 1), Move(2, 9)];
        var first = _host.Sync(operations);
        _desk.Calls.Clear();

        var second = _host.Sync(operations);

        Assert.Equal(SyncOutcome.TrackMissing, first.Results[1].Outcome);
        Assert.Equal(first.Results, second.Results);
        Assert.Empty(_desk.Calls);

        // 返事が届かないまま操作が増えても、前の分の理由は残る
        var third = _host.Sync([.. operations, Check(3, 2)]);
        Assert.Equal(first.Results, third.Results.Take(2));
        Assert.Equal(first.Results, _host.Sync([.. operations, Check(3, 2)]).Results.Take(2));
    }

    [Fact]
    public void Sync_ForgottenOldOperation_IsAlreadyDone()
    {
        _host.Sync([Move(1, 9)]);
        _host.Sync([]);

        Assert.Equal(SyncOutcome.AlreadyDone, Assert.Single(_host.Sync([Move(1, 9)]).Results).Outcome);
    }

    [Fact]
    public void Sync_SaveFails_KeepsLastSeqAndCanRetry()
    {
        _desk.SaveFails = true;

        var failed = _host.Sync([Move(1, 1)]);

        Assert.Equal(SyncRefusal.SaveFailed, failed.Refusal);
        Assert.Null(failed.Snapshot);
        Assert.Equal(0, _pairing.LastSeq);

        _desk.SaveFails = false;
        _desk.Calls.Clear();
        var retried = _host.Sync([Move(1, 1)]);

        Assert.Null(retried.Refusal);
        Assert.False(Assert.Single(retried.Results).IsSkipped);
        Assert.Contains("Save", _desk.Calls); // 画面には反映済みでも、保存はやり直す
        Assert.Equal([2L, 3L, 1L], _desk.Ids("B"));
        Assert.Equal(1, _pairing.LastSeq);
    }

    [Fact]
    public void Sync_BackupFails_AppliesNothing()
    {
        _desk.BackupFails = true;

        Assert.Equal(SyncRefusal.SaveFailed, _host.Sync([Move(1, 1)]).Refusal);

        Assert.Equal([1L, 2L], _desk.Ids("A"));
        Assert.Equal(0, _pairing.LastSeq);
    }

    [Fact]
    public void Sync_CommitFails_IsRefusedAndCanRetry()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sync.json.tmp"));

        Assert.Equal(SyncRefusal.SaveFailed, _host.Sync([Move(1, 1)]).Refusal);
        Assert.Equal(0, _pairing.LastSeq);

        Directory.Delete(Path.Combine(_dir, "sync.json.tmp"));
        Assert.Null(_host.Sync([Move(1, 1)]).Refusal);
        Assert.Equal([2L, 3L, 1L], _desk.Ids("B"));
    }

    [Theory]
    [InlineData(SyncRefusal.DataUnavailable)]
    [InlineData(SyncRefusal.Busy)]
    public void Sync_Unavailable_IsRefused(SyncRefusal reason)
    {
        _desk.Unavailable = reason;

        var response = _host.Sync([Move(1, 1)]);

        Assert.Equal(reason, response.Refusal);
        Assert.Null(response.Snapshot);
        Assert.Empty(_desk.Calls);
        Assert.Equal(0, _pairing.LastSeq);
    }

    [Fact]
    public void Snapshot_DoesNotChangeLater()
    {
        var snapshot = _host.Sync([]).Snapshot!;

        _desk.Library.Queues[0].Tracks.Add(FakeDesk.Track(7));
        _desk.Library.Queues[0].Name = "変えた";
        _desk.Library.Queues.RemoveAt(1);
        _desk.CheckedIds.Add(7);

        Assert.Equal(2, snapshot.Library.Queues.Count);
        Assert.Equal("A", snapshot.Library.Queues[0].Name);
        Assert.Equal(2, snapshot.Library.Queues[0].Tracks.Count);
        Assert.Equal("A", snapshot.Library.SelectedId);
        Assert.Empty(snapshot.CheckedIds);
    }

    [Fact]
    public void Backup_KeepsNewestTen()
    {
        var file = Path.Combine(_dir, "queues.json");
        var folder = Path.Combine(_dir, "sync-backup");
        Directory.CreateDirectory(Path.Combine(folder, "自分で作ったフォルダ"));
        var start = new DateTime(2026, 12, 14, 9, 0, 0);

        for (var i = 0; i < 12; i++)
        {
            File.WriteAllText(file, $"{i}");
            SyncBackup.Create(folder, [file, Path.Combine(_dir, "無いファイル.json")], start.AddMinutes(i));
        }

        var contents = Directory.GetFiles(folder, "queues.json", SearchOption.AllDirectories).Select(File.ReadAllText).Select(int.Parse).Order();
        Assert.Equal(Enumerable.Range(2, 10), contents);
        Assert.True(Directory.Exists(Path.Combine(folder, "自分で作ったフォルダ")));
    }

    [Fact]
    public void Backup_TwiceInSameSecond_KeepsBoth()
    {
        var file = Path.Combine(_dir, "queues.json");
        var folder = Path.Combine(_dir, "sync-backup");
        File.WriteAllText(file, "前");
        SyncBackup.Create(folder, [file], new DateTime(2026, 12, 14));
        File.WriteAllText(file, "後");
        SyncBackup.Create(folder, [file], new DateTime(2026, 12, 14));

        Assert.Equal(["前", "後"], Directory.GetDirectories(folder).Order(StringComparer.Ordinal).Select(d => File.ReadAllText(Path.Combine(d, "queues.json"))));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
