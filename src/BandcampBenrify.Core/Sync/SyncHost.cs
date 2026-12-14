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
    /// <summary>
    /// 画面のキューには反映したが、まだ保存し終えていない移動。やり直しのときに、もう一度移さないために覚えておく
    /// (A → B のあとに C → A と移した曲は、A → B を 2 度すると A から消えてしまう)。
    /// </summary>
    private readonly Dictionary<SyncOperation, SyncResult> _unsavedMoves = [];

    /// <summary>直前の同期で保存に失敗した理由。失敗していなければ null。</summary>
    public Exception? LastError { get; private set; }

    public SyncResponse Sync(IReadOnlyList<SyncOperation> operations)
    {
        LastError = null;

        // 合言葉を確かめてから操作が届くまでのあいだに、組を解除していることがある
        if (!pairing.IsEnabled || !pairing.HasPhone)
        {
            return SyncResponse.Refuse(SyncRefusal.WrongToken);
        }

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
                foreach (var operation in operations.Where(o => o.Seq > lastSeq).OrderBy(o => o.Seq))
                {
                    if (!_unsavedMoves.TryGetValue(operation, out var result))
                    {
                        result = SyncApplier.Apply(desk, [operation], lastSeq).Single();
                        if (operation.Kind == SyncKind.Move)
                        {
                            _unsavedMoves[operation] = result;
                        }
                    }

                    known[operation.Seq] = result;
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
            _unsavedMoves.Clear();
            return new SyncResponse(null, results, TakeSnapshot());
        }
        catch (Exception ex)
        {
            // 書き込みのほかに、合言葉を守る処理 (DPAPI) なども失敗する。どれでも番号は進んでいないので、iPhone は操作を残す
            LastError = ex;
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
