using BandcampBenrify.Core;
using BandcampBenrify.Core.Sync;

namespace BandcampBenrify.Phone.Sync;

/// <summary><see cref="SyncClient.SyncAsync(SyncPeer, string, Func{long, IReadOnlyList{SyncOperation}}, CancellationToken)"/> の形。</summary>
public delegate Task<SyncClientResult> SyncCall(
    SyncPeer peer, string phoneId, Func<long, IReadOnlyList<SyncOperation>> prepare, CancellationToken ct);

public enum PairKind
{
    New,

    /// <summary>いま組の PC の QR。つなぐ先を新しくするだけで、何も消さない。</summary>
    SamePc,

    /// <summary>別の PC。いまのキューと、まだ送っていない操作を消すことになる。</summary>
    OtherPc,
}

/// <summary>画面に出すキューとチェック。最後に受け取った写しに、まだ届いていない操作を重ねたもの。</summary>
/// <param name="PcId">どの PC のものか。操作するときに渡す。</param>
public sealed record PhoneView(string PcId, QueueLibrary Library, HashSet<long> CheckedIds);

/// <summary>
/// iPhone 側の同期。操作を溜め、つないだときに送り、最新の写しを受け取る。
/// 受け取った写しそのものは書き換えない。UI スレッドから使うこと。
/// </summary>
public sealed class PhoneSync
{
    private readonly SyncStore _store;
    private readonly ISecretStore _secrets;
    private readonly SyncCall _call;
    private readonly TimeProvider _time;

    /// <summary>「送ろうとした」の印は通信のスレッドで付けるので、操作の一覧とファイルを守る。</summary>
    private readonly Lock _gate = new();

    private PhonePairing _pairing;
    private SyncSnapshot? _snapshot;
    private List<PendingOperation> _pending = [];
    private Task<SyncReport>? _running;

    private PhoneSync(SyncStore store, ISecretStore secrets, SyncCall call, TimeProvider time)
    {
        _store = store;
        _secrets = secrets;
        _call = call;
        _time = time;
        _pairing = store.LoadPairing();
        if (_pairing.Pc is { } pc)
        {
            _snapshot = store.LoadSnapshot(pc.Id);
            _pending = store.LoadOperations(pc.Id);
            View = CreateView();
        }
    }

    public event Action? Changed;

    /// <summary>組にした PC の名前。組にしていなければ null。</summary>
    public string? PcName => _pairing.Pc?.Name;

    /// <summary>一度も同期していなければ null。null のあいだは操作できない。</summary>
    public PhoneView? View { get; private set; }

    public int UnsentCount => _pending.Count;

    /// <summary>まだ送っていない操作を、チェック (付ける / 外す) と移動に分けて数える。同期の前の確認に使う。</summary>
    public (int Checks, int Moves) UnsentByKind()
    {
        lock (_gate)
        {
            var moves = _pending.Count(p => p.Operation.Kind == SyncKind.Move);
            return (_pending.Count - moves, moves);
        }
    }

    public SyncReport? LastReport => _pairing.Pc?.LastReport;

    /// <param name="dir">この下の sync フォルダを使う。</param>
    public static Task<PhoneSync> OpenAsync(string dir, ISecretStore secrets, SyncCall call, TimeProvider time) =>
        Task.Run(() => new PhoneSync(new SyncStore(Path.Combine(dir, "sync")), secrets, call, time));

    /// <param name="pcId">曲を出していた画面の <see cref="PhoneView.PcId"/>。いまの PC のものでなければ、混ざらないよう何もしない。</param>
    public void SetChecked(string pcId, TrackInfo track, bool value)
    {
        if ((View ?? throw NotReady()).PcId != pcId)
        {
            return;
        }

        lock (_gate)
        {
            // まだ送っていない操作は無かったことにする (残すと、そのあいだに Windows で付けたチェックを外してしまう)
            var remaining = _pending
                .Where(p => p.Attempted || p.Operation.Kind == SyncKind.Move || p.Operation.Track.TrackId != track.TrackId)
                .ToList();
            var last = remaining.LastOrDefault(p => p.Operation.Kind != SyncKind.Move && p.Operation.Track.TrackId == track.TrackId);
            var isChecked = last is null ? _snapshot!.CheckedIds.Contains(track.TrackId) : last.Operation.Kind == SyncKind.Check;
            if (isChecked == value && remaining.Count == _pending.Count)
            {
                return;
            }

            if (isChecked != value)
            {
                remaining.Add(Create(value ? SyncKind.Check : SyncKind.Uncheck, track));
            }

            Replace(remaining);
        }

        Refresh();
    }

    /// <param name="pcId"><see cref="SetChecked"/> と同じ。</param>
    public void Move(string pcId, TrackInfo track, string fromQueueId, string toQueueId)
    {
        var view = View ?? throw NotReady();
        if (view.PcId != pcId
            || fromQueueId == toQueueId
            || view.Library.Queues.All(q => q.Id != toQueueId)
            || view.Library.Queues.FirstOrDefault(q => q.Id == fromQueueId)?.Tracks.Any(t => t.TrackId == track.TrackId) != true)
        {
            return;
        }

        lock (_gate)
        {
            Replace([.. _pending, Create(SyncKind.Move, track, fromQueueId, toQueueId)]);
        }

        Refresh();
    }

    public PairKind Evaluate(SyncLink link) =>
        _pairing.Pc is not { } pc ? PairKind.New
        : pc.Id == link.PcId && pc.Fingerprint == link.Fingerprint ? PairKind.SamePc
        : PairKind.OtherPc;

    /// <summary>
    /// 組にして最初の同期をする。別の PC なら、最初の同期が済んでから切り替え、前の PC のデータを消す。
    /// 失敗したら <see cref="SyncException"/> を投げ、前の組のまま残す。
    /// </summary>
    public async Task<SyncReport> PairAsync(SyncLink link, CancellationToken ct)
    {
        while (_running is { } running)
        {
            try
            {
                await running;
            }
            catch (Exception ex) when (ex is SyncException or OperationCanceledException)
            {
                // 前の同期の失敗は、組にし直すこととは関係ない
            }
        }

        if (Evaluate(link) != PairKind.SamePc)
        {
            return await RunAsync(() => SwitchAsync(link, ct));
        }

        await _secrets.SetAsync(TokenKey(link.PcId), link.Token);
        lock (_gate)
        {
            SavePairing(_pairing with { Pc = _pairing.Pc! with { Name = link.PcName, Hosts = [.. link.Hosts], Port = link.Port } });
        }

        return await SyncAsync(ct);
    }

    /// <summary>溜めた操作を送り、最新のキューとチェックを受け取る。同期中にもう一度呼んだら、動いている方の結果を返す。</summary>
    public Task<SyncReport> SyncAsync(CancellationToken ct) => RunAsync(() => SyncCoreAsync(ct));

    private static InvalidOperationException NotReady() => new("同期する前は操作できません");

    private static string TokenKey(string pcId) => "sync-token-" + pcId;

    private async Task<SyncReport> RunAsync(Func<Task<SyncReport>> action)
    {
        if (_running is { } running)
        {
            return await running;
        }

        try
        {
            return await (_running = action());
        }
        finally
        {
            _running = null;
        }
    }

    private async Task<SyncReport> SyncCoreAsync(CancellationToken ct)
    {
        var pc = _pairing.Pc ?? throw NotReady();
        var token = await _secrets.GetAsync(TokenKey(pc.Id)) ?? throw new SyncException(SyncFailure.Refused, SyncRefusal.WrongToken);
        IReadOnlyList<SyncOperation> operations = [];
        var result = await _call(CreatePeer(pc, token), _pairing.PhoneId, lastSeq => operations = Prepare(lastSeq), ct);

        var report = CreateReport(result.Response);
        lock (_gate)
        {
            // 写しを保存してから操作を消す。あいだで落ちても、次に同じ操作を送るだけで済む
            var snapshot = result.Response.Snapshot!;
            _store.Save(snapshot);
            _snapshot = snapshot;
            var sent = operations.Select(o => o.Seq).ToHashSet();
            Replace([.. _pending.Where(p => !sent.Contains(p.Operation.Seq))]);
            SavePairing(_pairing with { Pc = _pairing.Pc! with { LastHost = result.Host, LastReport = report } });
        }

        Refresh();
        return report;
    }

    /// <summary>
    /// 送る操作を決め、送ろうとした印を付ける。つながるまでのあいだに取り消した操作を送らないよう、送る直前に決める。
    /// </summary>
    private List<SyncOperation> Prepare(long lastSeq)
    {
        lock (_gate)
        {
            var pending = _pending;
            if (pending.Any(p => !p.Attempted && p.Operation.Seq <= lastSeq))
            {
                // まだ送っていないのに反映済みの番号なのは、iPhone をバックアップから戻すなどして番号が戻ったとき。
                // このまま送ると「反映済み」と見なされて消えるので、番号を振り直す
                var next = Math.Max(_pairing.NextSeq, lastSeq + 1);
                SavePairing(_pairing with { NextSeq = next + pending.Count(p => !p.Attempted) });
                pending = [.. pending.Where(p => p.Attempted), .. pending.Where(p => !p.Attempted).Select(p => p with { Operation = p.Operation with { Seq = next++ } })];
            }

            Replace([.. pending.Select(p => p with { Attempted = true })]);
            return [.. _pending.Select(p => p.Operation)];
        }
    }

    private async Task<SyncReport> SwitchAsync(SyncLink link, CancellationToken ct)
    {
        // PC が覚えたのに返事だけ届かないこともあるので、先にこの iPhone の ID を残す
        lock (_gate)
        {
            SavePairing(_pairing);
        }

        var pc = new PairedPc(link.PcId, link.PcName, [.. link.Hosts], link.Port, link.Fingerprint);
        var result = await _call(CreatePeer(pc, link.Token), _pairing.PhoneId, _ => [], ct);

        var report = CreateReport(result.Response);
        var old = _pairing.Pc;
        await _secrets.SetAsync(TokenKey(link.PcId), link.Token);
        lock (_gate)
        {
            var snapshot = result.Response.Snapshot!;
            _store.Save(snapshot);
            _store.Save(pc.Id, []);
            SavePairing(_pairing with { Pc = pc with { LastHost = result.Host, LastReport = report } }); // ここで切り替わる
            _snapshot = snapshot;
            _pending = [];
        }

        // 消せなくても、もう切り替わっている。残ったものは PC の ID が違うので使われず、次に切り替えたときにまた消す
        try
        {
            _store.RemoveOthers(pc.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        if (old is not null && old.Id != pc.Id)
        {
            _secrets.Remove(TokenKey(old.Id));
        }

        Refresh();
        return report;
    }

    /// <summary>最後につながった先 → PC の名前 → QR にあった番地の順に試す。</summary>
    private static SyncPeer CreatePeer(PairedPc pc, string token) => new(
        pc.Id,
        [.. pc.Hosts.OrderBy(h => h == pc.LastHost ? 0 : h.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ? 1 : 2).Distinct()],
        pc.Port,
        pc.Fingerprint,
        token);

    private SyncReport CreateReport(SyncResponse response)
    {
        var applied = response.Results.Where(r => !r.IsSkipped).ToList();
        var moves = applied.Count(r => r.Kind == SyncKind.Move);
        return new SyncReport(_time.GetLocalNow(), applied.Count - moves, moves, [.. response.Results.Where(r => r.IsSkipped)]);
    }

    private PendingOperation Create(SyncKind kind, TrackInfo track, string? from = null, string? to = null)
    {
        // 番号は使う前に保存し、途中で落ちても同じ番号を 2 度使わない
        var seq = _pairing.NextSeq;
        SavePairing(_pairing with { NextSeq = seq + 1 });
        return new PendingOperation(new SyncOperation(seq, kind, SyncTrack.From(track), _time.GetLocalNow(), from, to));
    }

    private void SavePairing(PhonePairing pairing)
    {
        _store.Save(pairing);
        _pairing = pairing;
    }

    private void Replace(List<PendingOperation> pending)
    {
        _store.Save(_pairing.Pc!.Id, pending);
        _pending = pending;
    }

    private void Refresh()
    {
        View = CreateView();
        Changed?.Invoke();
    }

    private PhoneView? CreateView()
    {
        if (_snapshot is null)
        {
            return null;
        }

        var target = new LibrarySyncTarget(_snapshot.Library.Copy(), _snapshot.CheckedIds);
        SyncApplier.Apply(target, _pending.Select(p => p.Operation), 0);
        return new PhoneView(_snapshot.PcId, target.Library, target.CheckedIds);
    }
}
