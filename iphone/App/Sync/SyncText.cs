using BandcampBenrify.Core.Sync;

namespace BandcampBenrify.Phone.Sync;

/// <summary>同期の画面に出す文。</summary>
public static class SyncText
{
    /// <summary>つながらないときに確かめてもらうこと。よくある順。</summary>
    public static IReadOnlyList<string> Checklist { get; } =
    [
        "PC で Benrify を開いていますか",
        "iPhone と PC は同じ Wi-Fi につながっていますか",
        "iPhone の「設定」→「プライバシーとセキュリティ」→「ローカルネットワーク」で、Benrify が許可されていますか",
        "Windows のファイアウォールで、Benrify の「プライベート ネットワーク」が許可されていますか",
        "どれもよさそうなら、PC で QR を出して、iPhone の「カメラ」で読み直してください",
    ];

    public static string Summary(SyncReport report)
    {
        string[] applied =
        [
            .. report.Checks > 0 ? [$"チェック {report.Checks}"] : Array.Empty<string>(),
            .. report.Moves > 0 ? [$"移動 {report.Moves}"] : Array.Empty<string>(),
        ];
        string[] parts =
        [
            .. applied.Length > 0 ? [string.Join("、", applied) + " を反映"] : Array.Empty<string>(),
            .. report.Skipped.Count > 0 ? [$"見送り {report.Skipped.Count}"] : Array.Empty<string>(),
        ];
        return parts.Length > 0 ? string.Join("。", parts) : "最新のキューを受け取りました";
    }

    /// <summary>同期の前に、PC を変える内容を確かめる文。</summary>
    public static string ConfirmSync(string pcName, int checks, int moves)
    {
        string[] parts =
        [
            .. checks > 0 ? [$"チェック {checks} 件"] : Array.Empty<string>(),
            .. moves > 0 ? [$"移動 {moves} 件"] : Array.Empty<string>(),
        ];
        return $"まだ送っていない{string.Join("、", parts)}を「{pcName}」に反映します。";
    }

    public static string Failure(SyncException ex) => (ex.Failure, ex.Refusal) switch
    {
        (SyncFailure.Unreachable, _) => "PC につながりませんでした",
        (SyncFailure.Broken, _) => "途中で切れました。操作は残っているので、もう一度同期してください",
        (_, SyncRefusal.WrongToken) => "PC との連携が解除されています。PC で QR を出して、iPhone の「カメラ」で読んでください",
        (_, SyncRefusal.OtherPhone) => "この PC は別の iPhone と連携しています。PC の「設定」→「iPhone と同期」で「連携を解除」を押してください",
        (_, SyncRefusal.PhoneTooOld) => "iPhone のアプリを新しくしてください",
        (_, SyncRefusal.PhoneTooNew) => "Windows の Benrify を新しくしてください",
        (_, SyncRefusal.DataUnavailable) => "PC の Benrify がキューを読み込めていません。PC で Benrify を開き直してください",
        (_, SyncRefusal.Busy) => "PC でキューの削除を確認しているところです。PC の確認を閉じてから、もう一度同期してください",
        (_, SyncRefusal.SaveFailed) => "PC で保存できませんでした。操作は残っているので、PC の空き容量などを確かめて、もう一度同期してください",
        _ => "同期できませんでした",
    };

    public static string SkipReason(SyncResult result) => result.Outcome switch
    {
        SyncOutcome.SourceQueueMissing => "元のキューが PC で消されていました",
        SyncOutcome.TargetQueueMissing => "移動先のキューが PC で消されていました",
        _ => "曲が PC で消されていました",
    };

    /// <summary>選択肢に出す名前。同じ名前には番号を付けて、選んだものを見分けられるようにする。</summary>
    public static List<string> UniqueLabels(IEnumerable<string> names)
    {
        var labels = new List<string>();
        foreach (var name in names)
        {
            var label = name;
            for (var n = 2; labels.Contains(label); n++)
            {
                label = $"{name} ({n})";
            }

            labels.Add(label);
        }

        return labels;
    }
}
