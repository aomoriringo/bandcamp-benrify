using System.Buffers.Text;
using BandcampBenrify.Core;
using BandcampBenrify.Core.Sync;
using BandcampBenrify.Phone.Sync;

namespace BandcampBenrify.Phone.Tests;

public sealed class PhoneSyncTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("benrify-sync").FullName;
    private readonly FakeSecrets _secrets = new();
    private readonly FakePc _pc1 = new("PC1", [1, 2], [2, 3]);
    private readonly FakePc _pc2 = new("PC2", [8], [9]);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static TrackInfo Track(long id) => new() { TrackId = id, Title = $"曲{id}", Artist = "だれか" };

    /// <summary>指紋で相手を選ぶので、違う PC の操作が混ざれば分かる。</summary>
    private Task<SyncClientResult> CallAsync(
        SyncPeer peer, string phoneId, Func<long, IReadOnlyList<SyncOperation>> prepare, CancellationToken ct) =>
        new[] { _pc1, _pc2 }.Single(p => p.Link.Fingerprint == peer.Fingerprint).SyncAsync(peer, phoneId, prepare);

    private Task<PhoneSync> OpenAsync() => PhoneSync.OpenAsync(_dir, _secrets, CallAsync, TimeProvider.System);

    private async Task<PhoneSync> PairedAsync()
    {
        var sync = await OpenAsync();
        await sync.PairAsync(_pc1.Link, default);
        return sync;
    }

    private static long[] Ids(PhoneSync sync, int queue) => [.. sync.View!.Library.Queues[queue].Tracks.Select(t => t.TrackId)];

    private string PcDir(FakePc pc) => Path.Combine(_dir, "sync", pc.Link.PcId);

    [Fact]
    public async Task 組にする前は操作できない()
    {
        var sync = await OpenAsync();

        Assert.Null(sync.View);
        Assert.Null(sync.PcName);
        Assert.Throws<InvalidOperationException>(() => sync.SetChecked(Track(1), true));
        Assert.Throws<InvalidOperationException>(() => sync.Move(Track(1), "A", "B"));
        Assert.Equal(PairKind.New, sync.Evaluate(_pc1.Link));
    }

    [Fact]
    public async Task 送っていない操作を種類ごとに数える()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        sync.SetChecked(Track(3), true);
        sync.Move(Track(1), "A", "B");

        Assert.Equal((2, 1), sync.UnsentByKind());
    }

    [Fact]
    public async Task View_OverlaysPendingOperations()
    {
        var sync = await PairedAsync();
        var file = Path.Combine(PcDir(_pc1), "snapshot.json");
        var before = File.ReadAllText(file);
        var changed = 0;
        sync.Changed += () => changed++;

        sync.SetChecked(Track(1), true);
        sync.Move(Track(1), "A", "B");

        Assert.Equal([1L], sync.View!.CheckedIds);
        Assert.Equal([2L], Ids(sync, 0));
        Assert.Equal([2L, 3L, 1L], Ids(sync, 1));
        Assert.Equal(2, sync.UnsentCount);
        Assert.Equal(2, changed);
        Assert.Equal(before, File.ReadAllText(file));
    }

    [Fact]
    public async Task Operations_SurviveRestart()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        sync.Move(Track(1), "A", "B");

        var reopened = await OpenAsync();

        Assert.Equal("PC1", reopened.PcName);
        Assert.Equal(2, reopened.UnsentCount);
        Assert.Equal([2L, 3L, 1L], Ids(reopened, 1));
        Assert.Equal(sync.LastReport!.At, reopened.LastReport!.At);
        await reopened.SyncAsync(default);
        Assert.Equal([1L], _pc1.Checked);
    }

    [Fact]
    public async Task SetChecked_AlreadyInThatState_AddsNothing()
    {
        _pc1.Checked.Add(2);
        var sync = await PairedAsync();

        sync.SetChecked(Track(2), true);
        sync.SetChecked(Track(1), false);

        Assert.Equal(0, sync.UnsentCount);
    }

    [Fact]
    public async Task Move_NotInQueue_AddsNothing()
    {
        var sync = await PairedAsync();

        sync.Move(Track(3), "A", "B");
        sync.Move(Track(1), "A", "A");
        sync.Move(Track(1), "A", "無い");

        Assert.Equal(0, sync.UnsentCount);
    }

    [Fact]
    public async Task CheckThenUncheck_BeforeSending_LeavesNothing()
    {
        var sync = await PairedAsync();

        sync.SetChecked(Track(1), true);
        sync.SetChecked(Track(1), false);

        Assert.Equal(0, sync.UnsentCount);
        Assert.Empty(sync.View!.CheckedIds);
    }

    [Fact]
    public async Task CheckThenUncheck_AfterSending_AddsUncheck()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        _pc1.ReplyLost = true;
        Assert.Equal(SyncFailure.Broken, (await Assert.ThrowsAsync<SyncException>(() => sync.SyncAsync(default))).Failure);

        sync = await OpenAsync(); // 送ろうとしたことは、開き直しても忘れない
        sync.SetChecked(Track(1), false);

        Assert.Equal(2, sync.UnsentCount);
        Assert.Empty(sync.View!.CheckedIds);
        await sync.SyncAsync(default);
        Assert.Empty(_pc1.Checked);
        Assert.Equal(0, sync.UnsentCount);
    }

    [Fact]
    public async Task Unreachable_DoesNotMarkAsSent()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        _pc1.Unreachable = true;
        await Assert.ThrowsAsync<SyncException>(() => sync.SyncAsync(default));
        Assert.Equal(1, sync.UnsentCount);

        sync.SetChecked(Track(1), false);

        Assert.Equal(0, sync.UnsentCount);
    }

    [Fact]
    public async Task Sync_RemovesOnlyOperationsThatWereSent()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        _pc1.DuringSync = () => sync.Move(Track(1), "A", "B");

        await sync.SyncAsync(default);

        Assert.Equal(1, sync.UnsentCount);
        Assert.Equal([1L], sync.View!.CheckedIds);
        Assert.Equal([2L, 3L, 1L], Ids(sync, 1));
        Assert.Equal([1L, 2L], _pc1.Ids("A"));
    }

    [Fact]
    public async Task Sync_TwiceAtOnce_RunsOnce()
    {
        var sync = await PairedAsync();
        _pc1.Gate = new TaskCompletionSource();
        var calls = _pc1.Received.Count;

        var first = sync.SyncAsync(default);
        var second = sync.SyncAsync(default);
        _pc1.Gate.SetResult();

        Assert.Same(await first, await second);
        Assert.Equal(calls + 1, _pc1.Received.Count);
    }

    [Fact]
    public async Task Sync_Refused_KeepsEverything()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        _pc1.Refusal = SyncRefusal.SaveFailed;

        Assert.Equal(SyncRefusal.SaveFailed, (await Assert.ThrowsAsync<SyncException>(() => sync.SyncAsync(default))).Refusal);

        Assert.Equal(1, sync.UnsentCount);
        Assert.Equal([1L], sync.View!.CheckedIds);

        _pc1.Refusal = null;
        await sync.SyncAsync(default); // 失敗のあとも、もう一度できる
        Assert.Equal(0, sync.UnsentCount);
    }

    [Fact]
    public async Task Report_ListsSkipped()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        sync.Move(Track(1), "A", "B");
        sync.Move(Track(2), "A", "B");
        _pc1.Library.Queues[0].Tracks.Clear();              // Windows で 1 を消し、
        _pc1.Library.Queues[1].Tracks.RemoveAll(t => t.TrackId == 1); // 2 は B にだけ残っている

        var report = await sync.SyncAsync(default);

        Assert.Equal(1, report.Checks);
        Assert.Equal(1, report.Moves); // 2 は AlreadyDone
        Assert.Equal(("曲1", SyncOutcome.TrackMissing), (Assert.Single(report.Skipped).Title, report.Skipped[0].Outcome));
        Assert.Same(report, sync.LastReport);
        Assert.Single((await OpenAsync()).LastReport!.Skipped);
    }

    [Fact]
    public async Task PairWithOtherPc_FirstSyncFails_KeepsOldData()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        _pc2.Unreachable = true;
        Assert.Equal(PairKind.OtherPc, sync.Evaluate(_pc2.Link));

        await Assert.ThrowsAsync<SyncException>(() => sync.PairAsync(_pc2.Link, default));

        foreach (var opened in new[] { sync, await OpenAsync() })
        {
            Assert.Equal("PC1", opened.PcName);
            Assert.Equal(1, opened.UnsentCount);
            Assert.Equal([1L, 2L], Ids(opened, 0));
            await opened.SyncAsync(default);
        }
    }

    [Fact]
    public async Task PairWithOtherPc_SendsNoOldOperations()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        sync.Move(Track(1), "A", "B");

        await sync.PairAsync(_pc2.Link, default);

        Assert.Empty(_pc2.Received.SelectMany(o => o));
        Assert.Empty(_pc2.Checked);
        foreach (var opened in new[] { sync, await OpenAsync() })
        {
            Assert.Equal("PC2", opened.PcName);
            Assert.Equal(0, opened.UnsentCount);
            Assert.Equal([8L], Ids(opened, 0));
        }

        Assert.False(Directory.Exists(PcDir(_pc1)));
        Assert.Single(_secrets.Values);
    }

    [Fact]
    public async Task ReturnToFirstPc_SeqKeepsIncreasing()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        await sync.SyncAsync(default);
        await sync.PairAsync(_pc2.Link, default);
        sync.SetChecked(Track(8), true);
        await sync.SyncAsync(default);
        sync = await OpenAsync();
        await sync.PairAsync(_pc1.Link, default);

        sync.SetChecked(Track(1), false);
        await sync.SyncAsync(default);

        Assert.Empty(_pc1.Checked); // 番号が戻っていたら「反映済み」と見なされて残る
        var seqs = _pc1.Received.SelectMany(o => o).Select(o => o.Seq).ToList();
        Assert.Equal(seqs.Distinct().Order(), seqs);
    }

    [Fact]
    public async Task SamePcLink_UpdatesHostsAndKeepsOperations()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        _pc1.Unreachable = true;
        var link = _pc1.Link with { Hosts = ["PC1.local", "192.168.9.9"], Token = Base64Url.EncodeToString(new byte[32]) };
        Assert.Equal(PairKind.SamePc, sync.Evaluate(link));

        await Assert.ThrowsAsync<SyncException>(() => sync.PairAsync(link, default));
        Assert.Equal(1, sync.UnsentCount);

        _pc1.Unreachable = false;
        sync = await OpenAsync();
        await sync.SyncAsync(default);
        Assert.Contains("192.168.9.9", _pc1.LastPeer!.Hosts);
        Assert.Equal(link.Token, _pc1.LastPeer.Token);
        Assert.Equal([1L], _pc1.Checked);
    }

    [Fact]
    public async Task SameIdButOtherCertificate_IsOtherPc()
    {
        var sync = await PairedAsync();

        Assert.Equal(PairKind.OtherPc, sync.Evaluate(_pc1.Link with { Fingerprint = _pc2.Link.Fingerprint }));
    }

    [Fact]
    public async Task NoPairingFile_IgnoresLeftoverSecret()
    {
        await PairedAsync();
        Directory.Delete(Path.Combine(_dir, "sync"), recursive: true);

        var sync = await OpenAsync();

        Assert.Null(sync.PcName);
        Assert.Null(sync.View);
        Assert.Equal(PairKind.New, sync.Evaluate(_pc1.Link));
    }

    [Fact]
    public async Task PhoneId_IsKeptEvenIfFirstSyncFails()
    {
        // PC は iPhone を覚えたのに、返事だけ届かなかった
        _pc1.ReplyLost = true;
        await Assert.ThrowsAsync<SyncException>(async () => await (await OpenAsync()).PairAsync(_pc1.Link, default));
        Assert.Null((await OpenAsync()).PcName);

        await (await OpenAsync()).PairAsync(_pc1.Link, default);

        Assert.Single(_pc1.PhoneIds);
    }

    [Fact]
    public async Task SecretLost_KeepsDataAndAsksToPairAgain()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        _secrets.Values.Clear();

        sync = await OpenAsync();

        Assert.Equal(SyncRefusal.WrongToken, (await Assert.ThrowsAsync<SyncException>(() => sync.SyncAsync(default))).Refusal);
        Assert.Equal(1, sync.UnsentCount);
        await sync.PairAsync(_pc1.Link, default);
        Assert.Equal([1L], _pc1.Checked);
    }

    [Fact]
    public async Task BrokenFiles_DoNotCrash()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        File.WriteAllText(Path.Combine(PcDir(_pc1), "snapshot.json"), "{ こわれた");

        sync = await OpenAsync();
        Assert.Null(sync.View);
        Assert.Equal(1, sync.UnsentCount);
        await sync.SyncAsync(default); // 写しは取り直せる
        Assert.Equal([1L], _pc1.Checked);
        Assert.NotNull(sync.View);

        File.WriteAllText(Path.Combine(_dir, "sync", "pairing.json"), "{ こわれた");
        Assert.Null((await OpenAsync()).PcName);
    }

    [Fact]
    public async Task HostOrder_LastSucceededFirst()
    {
        var sync = await OpenAsync();
        await sync.PairAsync(_pc1.Link with { Hosts = ["192.168.1.5", "PC1.local", "192.168.1.6"] }, default);
        Assert.Equal(["PC1.local", "192.168.1.5", "192.168.1.6"], _pc1.LastPeer!.Hosts);

        _pc1.ConnectedHost = "192.168.1.6";
        await sync.SyncAsync(default);
        await (await OpenAsync()).SyncAsync(default);

        Assert.Equal(["192.168.1.6", "PC1.local", "192.168.1.5"], _pc1.LastPeer!.Hosts);
    }

    [Fact]
    public async Task 別のPCの曲への操作は足さない()
    {
        var sync = await PairedAsync();
        var old = sync.View!.PcId; // メニューを開いたまま、別の PC に切り替わった
        await sync.PairAsync(_pc2.Link, default);

        sync.SetChecked(old, Track(1), true);
        sync.Move(old, Track(8), "A", "B"); // キューの ID が同じでも、別の PC のもの

        Assert.Equal(0, sync.UnsentCount);
        await sync.SyncAsync(default);
        Assert.Empty(_pc2.Checked);
        Assert.Equal([8L], _pc2.Ids("A"));
    }

    [Fact]
    public async Task つながる前に取り消したチェックは送らない()
    {
        var sync = await PairedAsync();
        sync.SetChecked(Track(1), true);
        _pc1.Connecting = new TaskCompletionSource();
        var running = sync.SyncAsync(default);

        sync.SetChecked(Track(1), false);
        _pc1.Connecting.SetResult();
        await running;

        Assert.Empty(_pc1.Checked);
        Assert.Empty(sync.View!.CheckedIds);
        Assert.Equal(0, sync.UnsentCount);
    }

    [Theory]
    [InlineData(1)] // 番号が PC に追いつく前
    [InlineData(5)] // 追い越したあと
    public async Task 番号が戻っても操作を失わない(int count)
    {
        var sync = await PairedAsync();
        var file = Path.Combine(_dir, "sync", "pairing.json");
        var backup = File.ReadAllText(file);
        for (var i = 0; i < 3; i++)
        {
            sync.SetChecked(Track(1), i % 2 == 0);
            await sync.SyncAsync(default);
        }

        File.WriteAllText(file, backup); // iPhone をバックアップから戻した
        sync = await OpenAsync();
        sync.Move(Track(1), "A", "B");
        for (var i = 1; i < count; i++)
        {
            sync.SetChecked(Track(10 + i), true);
        }

        await sync.SyncAsync(default);

        Assert.Equal([2L], _pc1.Ids("A"));
        Assert.Equal(count, _pc1.Checked.Count); // 曲1 と、あとから付けたもの
        Assert.Equal(0, sync.UnsentCount);

        sync = await OpenAsync();
        sync.SetChecked(Track(1), false); // 直した番号は、開き直しても続きから
        await sync.SyncAsync(default);
        Assert.DoesNotContain(1L, _pc1.Checked);
    }

    [Fact]
    public async Task 前のPCのデータを消せなくても切り替わる()
    {
        var sync = await PairedAsync();
        using var held = new Undeletable(PcDir(_pc1));

        await sync.PairAsync(_pc2.Link, default);

        Assert.Equal("PC2", sync.PcName);
        Assert.Equal([8L], Ids(sync, 0));
        sync = await OpenAsync();
        Assert.Equal([8L], Ids(sync, 0));
    }

    /// <summary>中のファイルを消せないフォルダ。</summary>
    private sealed class Undeletable : IDisposable
    {
        private readonly string _dir;
        private readonly FileStream? _open;

        public Undeletable(string dir)
        {
            _dir = dir;
            if (OperatingSystem.IsWindows())
            {
                _open = File.Open(Directory.GetFiles(dir)[0], FileMode.Open, FileAccess.Read, FileShare.None);
            }
            else
            {
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }
        }

        public void Dispose()
        {
            _open?.Dispose();
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    private sealed class FakeSecrets : ISecretStore
    {
        public Dictionary<string, string> Values { get; } = [];

        public Task<string?> GetAsync(string key) => Task.FromResult(Values.GetValueOrDefault(key));

        public Task SetAsync(string key, string value)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }

        public void Remove(string key) => Values.Remove(key);
    }

    /// <summary>通信を省いた Windows 側。判断は本物と同じ部品を使う。</summary>
    private sealed class FakePc
    {
        private readonly LibrarySyncTarget _target;
        private long _lastSeq;

        public FakePc(string name, long[] a, long[] b)
        {
            Link = new SyncLink(
                Guid.NewGuid().ToString("N"), name, ["192.168.1.5"], 47824, Secret(), Secret());
            _target = new LibrarySyncTarget(
                new QueueLibrary
                {
                    Queues =
                    [
                        new SavedQueue { Id = "A", Name = "A", Tracks = [.. a.Select(Track)] },
                        new SavedQueue { Id = "B", Name = "B", Tracks = [.. b.Select(Track)] },
                    ],
                },
                []);
        }

        public SyncLink Link { get; }
        public QueueLibrary Library => _target.Library;
        public HashSet<long> Checked => _target.CheckedIds;
        public List<IReadOnlyList<SyncOperation>> Received { get; } = [];
        public HashSet<string> PhoneIds { get; } = [];
        public SyncPeer? LastPeer { get; private set; }
        public string ConnectedHost { get; set; } = "PC1.local";
        public bool Unreachable { get; set; }
        public bool ReplyLost { get; set; }
        public SyncRefusal? Refusal { get; set; }
        public Action? DuringSync { get; set; }
        public TaskCompletionSource? Gate { get; set; }

        /// <summary>つながるまでのあいだを作る。</summary>
        public TaskCompletionSource? Connecting { get; set; }

        public long[] Ids(string queueId) => [.. Library.Queues.Single(q => q.Id == queueId).Tracks.Select(t => t.TrackId)];

        public async Task<SyncClientResult> SyncAsync(SyncPeer peer, string phoneId, Func<long, IReadOnlyList<SyncOperation>> prepare)
        {
            LastPeer = peer;
            if (Unreachable)
            {
                throw new SyncException(SyncFailure.Unreachable);
            }

            if (Connecting is { } connecting)
            {
                await connecting.Task;
            }

            PhoneIds.Add(phoneId);
            var operations = await Task.Run(() => prepare(_lastSeq)); // 本物も、画面とは別のスレッドで呼ぶ
            Received.Add(operations);
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            if (Refusal is { } refusal)
            {
                throw new SyncException(SyncFailure.Refused, refusal);
            }

            var results = SyncApplier.Apply(_target, operations, _lastSeq);
            _lastSeq = operations.Select(o => o.Seq).Append(_lastSeq).Max();
            DuringSync?.Invoke();
            if (ReplyLost)
            {
                ReplyLost = false;
                throw new SyncException(SyncFailure.Broken);
            }

            return new SyncClientResult(
                new SyncResponse(null, results, new SyncSnapshot(Link.PcId, DateTimeOffset.Now, Library.Copy(), [.. Checked])), ConnectedHost);
        }

        private static string Secret() => Base64Url.EncodeToString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    }
}

internal static class PhoneSyncTestExtensions
{
    /// <summary>いま画面に出ている PC の曲への操作。</summary>
    public static void SetChecked(this PhoneSync sync, TrackInfo track, bool value) => sync.SetChecked(sync.View?.PcId ?? "", track, value);

    public static void Move(this PhoneSync sync, TrackInfo track, string from, string to) => sync.Move(sync.View?.PcId ?? "", track, from, to);
}
