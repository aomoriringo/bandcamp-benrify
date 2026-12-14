namespace BandcampBenrify.Core.Sync;

/// <summary>操作を反映する相手 (Windows の画面のキュー、または iPhone の写し)。</summary>
public interface ISyncTarget
{
    bool HasQueue(string queueId);

    bool HasTrack(string queueId, long trackId);

    /// <summary>移動先の末尾に移す。移動先に同じ曲があれば、元のキューから外すだけ。</summary>
    void Move(long trackId, string fromQueueId, string toQueueId);

    void SetChecked(SyncTrack track, bool value, DateTimeOffset at);
}

/// <summary>操作を反映するか見送るかの判断。iPhone の画面と Windows で同じものを使う。</summary>
public static class SyncApplier
{
    /// <summary>番号の順に、<paramref name="lastSeq"/> より新しいものだけを反映する。</summary>
    public static List<SyncResult> Apply(ISyncTarget target, IEnumerable<SyncOperation> operations, long lastSeq) =>
    [
        .. operations
            .Where(o => o.Seq > lastSeq)
            .OrderBy(o => o.Seq)
            .Select(o => new SyncResult(o.Seq, o.Kind, o.Track.Title, Apply(target, o))),
    ];

    private static SyncOutcome Apply(ISyncTarget target, SyncOperation operation)
    {
        if (operation.Kind != SyncKind.Move)
        {
            target.SetChecked(operation.Track, operation.Kind == SyncKind.Check, operation.At);
            return SyncOutcome.Applied;
        }

        var (trackId, from, to) = (operation.Track.TrackId, operation.FromQueueId ?? "", operation.ToQueueId ?? "");
        if (from == to)
        {
            return SyncOutcome.AlreadyDone;
        }

        if (!target.HasQueue(to))
        {
            return SyncOutcome.TargetQueueMissing;
        }

        if (!target.HasQueue(from))
        {
            return SyncOutcome.SourceQueueMissing;
        }

        if (target.HasTrack(from, trackId))
        {
            target.Move(trackId, from, to);
            return SyncOutcome.Applied;
        }

        // 元に無くても移動先にあれば、望みどおりになっている。どちらにも無い曲は Windows で消されたので戻さない
        return target.HasTrack(to, trackId) ? SyncOutcome.AlreadyDone : SyncOutcome.TrackMissing;
    }
}
