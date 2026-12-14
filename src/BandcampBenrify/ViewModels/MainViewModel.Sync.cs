using BandcampBenrify.Core;
using BandcampBenrify.Core.Sync;
using BandcampBenrify.Infrastructure;

namespace BandcampBenrify.ViewModels;

// iPhone との同期で、画面のキューとチェックを読み書きするところ
public sealed partial class MainViewModel
{
    /// <summary>キューの削除を確認している。</summary>
    private bool _confirmingDeletion;

    private ISyncDesk? _syncDesk;

    /// <summary>iPhone の操作を反映する相手。画面のスレッドで使うこと。</summary>
    internal ISyncDesk SyncDesk => _syncDesk ??= new Desk(this);

    private sealed class Desk(MainViewModel vm) : ISyncDesk
    {
        /// <summary>まだ記録していないチェック。<see cref="Save"/> でまとめて書く。</summary>
        private readonly List<(TrackInfo Track, bool IsChecked, DateTimeOffset At)> _checks = [];

        public SyncRefusal? Unavailable =>
            vm._queueLoadError is not null || vm._queueSaveBlocked || vm._checked.LoadError is not null ? SyncRefusal.DataUnavailable
            : vm._confirmingDeletion ? SyncRefusal.Busy
            : null;

        public QueueLibrary Library
        {
            get
            {
                vm.StoreShownTracks();
                return vm._library;
            }
        }

        public IReadOnlyCollection<long> CheckedIds => [.. vm._checked.Items.Select(i => i.TrackId)];

        public bool HasQueue(string queueId) => vm._library.Queues.Any(q => q.Id == queueId);

        /// <summary>表示しているキューは画面の方を見る (保存する中身は、次に保存するまで古いことがある)。</summary>
        public bool HasTrack(string queueId, long trackId) =>
            Find(queueId) is var queue && IsShown(queue)
                ? vm._queuedTrackIds.Contains(trackId)
                : queue.Saved.Tracks.Any(t => t.TrackId == trackId);

        public void Move(long trackId, string fromQueueId, string toQueueId)
        {
            var from = Find(fromQueueId);
            var to = Find(toQueueId).Saved;
            if (IsShown(from))
            {
                // 「別のキューへ移動」と同じ (再生中の曲なら止まる)
                var item = vm.Queue.First(q => q.Track.TrackId == trackId);
                vm.AddTracks([item.Track], to);
                vm.RemoveItemsWithoutSaving([item]);
                return;
            }

            vm.AddTracks([from.Saved.Tracks.First(t => t.TrackId == trackId)], to);
            from.Saved.Tracks.RemoveAll(t => t.TrackId == trackId);
            from.Count = from.Saved.Tracks.Count;
        }

        public void SetChecked(SyncTrack track, bool value, DateTimeOffset at) => _checks.Add((track.ToTrackInfo(), value, at));

        public void Backup()
        {
            _checks.Clear();
            vm.WriteQueue(); // 画面の今の中身を写しに残す
            SyncBackup.Create(AppPaths.SyncBackupDir, [AppPaths.QueuesFile, AppPaths.CheckedFile], DateTime.Now);
        }

        public void Save()
        {
            try
            {
                vm.WriteQueue();

                // 再生中の曲が隠れても、次はその続きから再生できるように位置を覚えておく
                vm.RememberCurrentIndex();
                vm._checked.Apply(_checks);
            }
            finally
            {
                _checks.Clear(); // 失敗したときは、次の同期で同じ操作がもう一度届く
            }

            vm.RefreshCheckedState();
        }

        private QueueListItemViewModel Find(string queueId) => vm.Queues.First(q => q.Saved.Id == queueId);

        private bool IsShown(QueueListItemViewModel queue) => ReferenceEquals(queue, vm._shownQueue);
    }
}