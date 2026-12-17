using BandcampBenrify.Core;
using BandcampBenrify.Core.Sync;
using BandcampBenrify.Phone.Sync;

namespace BandcampBenrify.Phone;

/// <summary>
/// 設定の画面。「同期」(連携した PC、前回の同期の結果、同期のボタン、つながらないときに確かめること) と「表示」。
/// 同期は Windows のデータを変えるので、この画面でだけ、送る内容を確かめてから行う。
/// </summary>
public partial class SettingsPage : ContentPage
{
    private readonly PhoneSync _sync = Services.Instance.Sync;
    private readonly Func<TrackInfo?> _sampleTrack;

    /// <param name="sampleTrack">「記録」の画面で試しに取る曲。</param>
    /// <param name="error">いま失敗した同期。無ければ null。</param>
    public SettingsPage(Func<TrackInfo?> sampleTrack, Exception? error = null)
    {
        InitializeComponent();
        _sampleTrack = sampleTrack;
        HideCheckedSwitch.IsToggled = Preferences.Default.Get(AppSettings.HideCheckedKey, false);
        Render(error);
    }

    private void Render(Exception? error)
    {
        StateLabel.Text = _sync.PcName is not { } pc
            ? "まだ PC と連携していません。\n\nWindows の Benrify で「設定」→「iPhone と同期」を開き、出てきた QR をこの iPhone の「カメラ」で読んでください。"
            : _sync.LastReport is not { } report
                ? $"「{pc}」と連携しています。\nまだ送っていない操作: {_sync.UnsentCount} 件"
                : $"「{pc}」と連携しています。\n最後の同期: {report.At.LocalDateTime:M月d日 H:mm}\n{SyncText.Summary(report)}\nまだ送っていない操作: {_sync.UnsentCount} 件";
        SyncButton.IsVisible = _sync.PcName is not null;

        ErrorLabel.IsVisible = error is not null;
        ErrorLabel.Text = error is null ? "" : SyncRunner.Describe(error);
        ChecklistPanel.IsVisible = error is SyncException { Failure: SyncFailure.Unreachable };
        ChecklistLabel.Text = string.Join("\n", SyncText.Checklist.Select((text, i) => $"{i + 1}. {text}"));

        var skipped = _sync.LastReport?.Skipped ?? [];
        SkippedPanel.IsVisible = skipped.Count > 0;
        SkippedLabel.Text = string.Join("\n", skipped.Select(r => $"・{r.Title}: {SyncText.SkipReason(r)}"));
    }

    private async void OnSyncClicked(object? sender, EventArgs e)
    {
        if (_sync.PcName is not { } pc)
        {
            return;
        }

        // 押した時点の件数で確かめる。送る操作が無ければ、PC のキューを受け取るだけなので確かめない
        var (checks, moves) = _sync.UnsentByKind();
        if (checks + moves > 0 && !await DisplayAlertAsync("同期", SyncText.ConfirmSync(pc, checks, moves), "反映する", "やめる"))
        {
            return;
        }

        SyncButton.IsEnabled = false;
        SyncButton.Opacity = 0.4; // 色を指定したボタンは、押せなくても見た目が変わらない
        SyncButton.Text = "同期中…";
        var error = await SyncRunner.RunAsync(() => _sync.SyncAsync(CancellationToken.None));
        SyncButton.IsEnabled = true;
        SyncButton.Opacity = 1;
        SyncButton.Text = "同期";
        Render(error);
    }

    private async void OnJournalTapped(object? sender, TappedEventArgs e) =>
        await Navigation.PushAsync(new JournalPage(_sampleTrack));

    private void OnHideCheckedToggled(object? sender, ToggledEventArgs e) =>
        Preferences.Default.Set(AppSettings.HideCheckedKey, e.Value);
}
