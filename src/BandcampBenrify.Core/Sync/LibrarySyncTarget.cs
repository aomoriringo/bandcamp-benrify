namespace BandcampBenrify.Core.Sync;

/// <summary>メモリ上のキューとチェックに操作を反映する。渡した <see cref="QueueLibrary"/> を書き換える。</summary>
public class LibrarySyncTarget(QueueLibrary library, IEnumerable<long> checkedIds) : ISyncTarget
{
    public QueueLibrary Library { get; } = library;

    public HashSet<long> CheckedIds { get; } = [.. checkedIds];

    public bool HasQueue(string queueId) => Library.Queues.Any(q => q.Id == queueId);

    public bool HasTrack(string queueId, long trackId) => Find(queueId).Tracks.Any(t => t.TrackId == trackId);

    public virtual void Move(long trackId, string fromQueueId, string toQueueId)
    {
        var from = Find(fromQueueId).Tracks;
        var to = Find(toQueueId).Tracks;
        if (to.All(t => t.TrackId != trackId))
        {
            to.Add(from.First(t => t.TrackId == trackId));
        }

        from.RemoveAll(t => t.TrackId == trackId);
    }

    public virtual void SetChecked(SyncTrack track, bool value, DateTimeOffset at)
    {
        if (value)
        {
            CheckedIds.Add(track.TrackId);
        }
        else
        {
            CheckedIds.Remove(track.TrackId);
        }
    }

    private SavedQueue Find(string queueId) => Library.Queues.First(q => q.Id == queueId);
}
