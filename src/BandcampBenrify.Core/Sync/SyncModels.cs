using System.Text.Json.Serialization;

namespace BandcampBenrify.Core.Sync;

/// <summary>iPhone でした操作の種類。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SyncKind>))]
public enum SyncKind
{
    Check,
    Uncheck,
    Move,
}

/// <summary>操作に付ける曲の情報。どのキューにも無くなった曲でも、チェックの記録を作れるだけの項目を持つ。</summary>
public sealed record SyncTrack(long TrackId, string Title, string Artist, string AlbumTitle, string TrackUrl)
{
    public static SyncTrack From(TrackInfo track) => new(track.TrackId, track.Title, track.Artist, track.AlbumTitle, track.TrackUrl);

    public TrackInfo ToTrackInfo() => new()
    {
        TrackId = TrackId,
        Title = Title,
        Artist = Artist,
        AlbumTitle = AlbumTitle,
        TrackUrl = TrackUrl,
    };
}

/// <summary>iPhone でした操作 1 件。</summary>
/// <param name="Seq">iPhone の中で増え続ける番号。二重に反映しないために使い、再利用しない。</param>
/// <param name="At">操作した時刻。チェックの日時として記録する。</param>
public sealed record SyncOperation(
    long Seq,
    SyncKind Kind,
    SyncTrack Track,
    DateTimeOffset At,
    string? FromQueueId = null,
    string? ToQueueId = null);

[JsonConverter(typeof(JsonStringEnumConverter<SyncOutcome>))]
public enum SyncOutcome
{
    Applied,
    AlreadyDone,
    SourceQueueMissing,
    TargetQueueMissing,
    TrackMissing,
}

/// <summary>操作 1 件の結果。</summary>
public sealed record SyncResult(long Seq, SyncKind Kind, string Title, SyncOutcome Outcome)
{
    /// <summary>Windows 側でキューや曲が無くなっていて、反映できなかった。</summary>
    [JsonIgnore]
    public bool IsSkipped => Outcome is SyncOutcome.SourceQueueMissing or SyncOutcome.TargetQueueMissing or SyncOutcome.TrackMissing;
}

/// <summary>ある時点の、すべてのキューとチェック済みの曲。どの PC のものかを必ず持つ。</summary>
public sealed record SyncSnapshot(string PcId, DateTimeOffset TakenAt, QueueLibrary Library, List<long> CheckedIds);
