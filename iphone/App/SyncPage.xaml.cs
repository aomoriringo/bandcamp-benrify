using BandcampBenrify.Core.Sync;
using BandcampBenrify.Phone.Sync;

namespace BandcampBenrify.Phone;

/// <summary>組にした PC、前回の同期の結果、つながらないときに確かめること。</summary>
public partial class SyncPage : ContentPage
{
    /// <param name="error">いま失敗した同期。無ければ null。</param>
    public SyncPage(SyncException? error = null)
    {
        InitializeComponent();
        var sync = Services.Instance.Sync;
        StateLabel.Text = sync.PcName is not { } pc
            ? "まだ PC と組になっていません。\n\nWindows の Benrify で「設定」→「iPhone と同期」を開き、出てきた QR をこの iPhone の「カメラ」で読んでください。"
            : sync.LastReport is not { } report
                ? $"「{pc}」と組になっています。"
                : $"「{pc}」と組になっています。\n最後の同期: {report.At.LocalDateTime:M月d日 H:mm}\n{SyncText.Summary(report)}\nまだ送っていない操作: {sync.UnsentCount} 件";

        if (error is not null)
        {
            ErrorLabel.Text = SyncText.Failure(error);
            ErrorLabel.IsVisible = true;
            ChecklistPanel.IsVisible = error.Failure == SyncFailure.Unreachable;
            ChecklistLabel.Text = string.Join("\n", SyncText.Checklist.Select((text, i) => $"{i + 1}. {text}"));
        }

        if (sync.LastReport is { Skipped: { Count: > 0 } skipped })
        {
            SkippedPanel.IsVisible = true;
            SkippedLabel.Text = string.Join("\n", skipped.Select(r => $"・{r.Title}: {SyncText.SkipReason(r)}"));
        }
    }
}
