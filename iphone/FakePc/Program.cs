using System.Net;
using BandcampBenrify.Core;
using BandcampBenrify.Core.Sync;
using BandcampBenrify.FakePc;

// Windows の Benrify の代わりに、シミュレータの同期の相手をする確認用プログラム。
// 判断と通信は本物と同じ Core の部品を使う。Bandcamp には何も送らない。

if (args is not ["--dir", { Length: > 0 } dir, .. var options] || options is not ([] or ["--lan"]) || !File.Exists(Path.Combine(dir, "queues.json")))
{
    // 普段のデータを書き換えないよう、場所は必ず指定してもらう
    Console.Error.WriteLine("使い方: dotnet run --project FakePc -- --dir devdata/pc [--lan]  (queues.json のあるフォルダ。--lan は実機を相手にするとき)");
    return 1;
}

var lan = options.Length > 0; // 指定が無ければ、この Mac の中からしかつなげない
var screen = new Lock(); // 本物の画面のスレッドの代わり
var desk = new Desk(dir);
var pairing = SyncPairing.Load(Path.Combine(dir, "sync.json"), new NoProtection());
pairing.Enable();
await using var server = new SyncServer(
    pairing,
    new SyncHost(pairing, desk, TimeProvider.System),
    "確認用の PC",
    action =>
    {
        lock (screen)
        {
            return Task.FromResult(action());
        }
    },
    address: lan ? IPAddress.Any : IPAddress.Loopback);
server.Synced += response =>
{
    Console.WriteLine(response.Refusal is { } reason
        ? $"同期を断った: {reason}"
        : $"同期した: 操作 {response.Results.Count} 件、最後の番号 {pairing.LastSeq}");
    foreach (var result in response.Results)
    {
        Console.WriteLine($"  {result.Seq} {result.Kind} {result.Title}: {result.Outcome}");
    }
};
server.Failed += ex => Console.WriteLine($"接続が切れた: {ex.GetType().Name} {ex.Message}");
server.Start();
PrintLink();

while (Console.ReadLine() is { } line)
{
    lock (screen)
    {
        switch (line.Trim())
        {
            case "show":
                Show();
                break;
            case "unpair":
                pairing.Unpair();
                pairing.Enable();
                PrintLink();
                break;
            case "fail":
                desk.FailNextSave = true;
                Console.WriteLine("次の保存を失敗させます");
                break;
            case "drop":
                server.DropNextReply = true;
                Console.WriteLine("次の返事を送らずに切ります");
                break;
            case "quit":
                return 0;
            default:
                Console.WriteLine("命令: show / unpair / fail / drop / quit");
                break;
        }
    }
}

return 0;

void PrintLink() => Console.WriteLine(pairing.CreateLink("確認用の PC", lan ? SyncNetwork.LocalHosts() : ["127.0.0.1"], server.Port).ToUri());

void Show()
{
    foreach (var queue in desk.Library.Queues)
    {
        Console.WriteLine($"{queue.Name}: {queue.Tracks.Count} 曲 [{string.Join(", ", queue.Tracks.Select(t => t.TrackId))}]");
    }

    Console.WriteLine($"チェック済み: {desk.CheckedIds.Count} 曲 [{string.Join(", ", desk.CheckedIds.Order())}]");
}

namespace BandcampBenrify.FakePc
{
    /// <summary>フォルダの queues.json と checked.json を、Windows 版と同じ部品で読み書きする。</summary>
    internal sealed class Desk : LibrarySyncTarget, ISyncDesk
    {
        private readonly string _dir;
        private readonly CheckedTrackStore _checked;
        private readonly List<(TrackInfo Track, bool IsChecked, DateTimeOffset At)> _changes = [];

        public Desk(string dir)
            : this(dir, new CheckedTrackStore(Path.Combine(dir, "checked.json")))
        {
        }

        private Desk(string dir, CheckedTrackStore store)
            : base(
                QueueLibraryStore.Load(Path.Combine(dir, "queues.json"), Path.Combine(dir, "queue.json"), DateTime.Now).Library,
                store.Items.Select(i => i.TrackId))
        {
            _dir = dir;
            _checked = store;
        }

        public bool FailNextSave { get; set; }

        public SyncRefusal? Unavailable => null;

        IReadOnlyCollection<long> ISyncDesk.CheckedIds => CheckedIds;

        public override void SetChecked(SyncTrack track, bool value, DateTimeOffset at)
        {
            base.SetChecked(track, value, at);
            _changes.Add((track.ToTrackInfo(), value, at));
        }

        public void Backup() =>
            SyncBackup.Create(
                Path.Combine(_dir, "sync-backup"),
                [Path.Combine(_dir, "queues.json"), Path.Combine(_dir, "checked.json")],
                DateTime.Now);

        public void Save()
        {
            if (FailNextSave)
            {
                FailNextSave = false;
                _changes.Clear();
                throw new IOException("確認のために失敗させた");
            }

            QueueLibraryStore.Save(Path.Combine(_dir, "queues.json"), Library);
            _checked.Apply(_changes);
            _changes.Clear();
        }
    }

    /// <summary>確認用のデータしか扱わないので、合言葉をそのまま置く。本物は DPAPI で守る。</summary>
    internal sealed class NoProtection : ISecretProtector
    {
        public byte[] Protect(byte[] data) => data;

        public byte[] Unprotect(byte[] data) => data;
    }
}
