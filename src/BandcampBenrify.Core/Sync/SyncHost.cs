using System.Text.Json.Serialization;

namespace BandcampBenrify.Core.Sync;

/// <summary>同期を断る理由。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SyncRefusal>))]
public enum SyncRefusal
{
    WrongToken,
    OtherPhone,
    PhoneTooOld,
    PhoneTooNew,

    /// <summary>PC が起動時にキューかチェックを読み込めなかった。</summary>
    DataUnavailable,

    /// <summary>PC でキューの削除を確認している。</summary>
    Busy,
    SaveFailed,
}

/// <summary>1 回の同期の返事。断ったときは、結果は空で写しは null。</summary>
public sealed record SyncResponse(SyncRefusal? Refusal, List<SyncResult> Results, SyncSnapshot? Snapshot)
{
    public static SyncResponse Refuse(SyncRefusal reason) => new(reason, [], null);
}

/// <summary>同期で読み書きする、Windows の画面のキューとチェック。</summary>
public interface ISyncDesk : ISyncTarget
{
    /// <summary>いま同期できない理由。できるなら null。</summary>
    SyncRefusal? Unavailable { get; }

    /// <summary>反映する前のファイルの写しを残す。</summary>
    void Backup();

    /// <summary>キュー → チェックの順に保存する。失敗したら例外。</summary>
    void Save();

    QueueLibrary Library { get; }

    IReadOnlyCollection<long> CheckedIds { get; }
}

/// <summary>
/// Windows 側の 1 回の同期。写しを残す → 反映 → 保存 → 番号を進める、の順に行う。
/// 途中で落ちても、次の同期で同じ操作がもう一度来るだけで、操作は失われない。
/// </summary>
public sealed class SyncHost(SyncPairing pairing, ISyncDesk desk, TimeProvider time)
{
    public SyncResponse Sync(IReadOnlyList<SyncOperation> operations)
    {
        if (desk.Unavailable is { } reason)
        {
            return SyncResponse.Refuse(reason);
        }

        try
        {
            var lastSeq = pairing.LastSeq;
            var known = pairing.LastResults.DistinctBy(r => r.Seq).ToDictionary(r => r.Seq);
            if (operations.Any(o => o.Seq > lastSeq))
            {
                desk.Backup();
                foreach (var result in SyncApplier.Apply(desk, operations, lastSeq))
                {
                    known[result.Seq] = result;
                }

                desk.Save();
            }

            // もう反映した操作には前回の結果を返す。覚えていないほど古いものは、届いたことだけを伝える
            List<SyncResult> results =
            [
                .. operations.OrderBy(o => o.Seq).Select(o =>
                    known.GetValueOrDefault(o.Seq) ?? new SyncResult(o.Seq, o.Kind, o.Track.Title, SyncOutcome.AlreadyDone)),
            ];
            pairing.Commit(operations.Select(o => o.Seq).Append(lastSeq).Max(), results, time.GetLocalNow());
            return new SyncResponse(null, results, TakeSnapshot());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SyncResponse.Refuse(SyncRefusal.SaveFailed);
        }
    }

    /// <summary>送っているあいだに画面で変わっても混ざらないよう、一覧を複製する (曲そのものは変わらない)。</summary>
    private SyncSnapshot TakeSnapshot()
    {
        var library = desk.Library;
        return new SyncSnapshot(pairing.PcId, time.GetLocalNow(), library.Copy(), [.. desk.CheckedIds]);
    }
}
