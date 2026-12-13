using BandcampBenrify.Core;

namespace BandcampBenrify.Phone;

public partial class JournalPage : ContentPage
{
    private readonly Services _services = Services.Instance;
    private readonly Func<TrackInfo?> _track;

    /// <param name="track">接続を試すのに使う曲。</param>
    public JournalPage(Func<TrackInfo?> track)
    {
        InitializeComponent();
        _track = track;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _services.Journal.Changed += Refresh;
        Refresh();
    }

    protected override void OnDisappearing()
    {
        _services.Journal.Changed -= Refresh;
        base.OnDisappearing();
    }

    private void Refresh()
    {
        var journal = _services.Journal;
        Summary.Text = $"""
            画面を閉じたまま次の曲へ進んだ: {journal.BackgroundAdvances} 回
            Bandcamp のページ取得: 成功 {journal.PageFetched} / 失敗 {journal.PageFailed}
            """;
        LineList.ItemsSource = journal.Lines.Reverse().Take(300).ToList();
    }

    /// <summary>URL の期限に関係なく、作品のページを 1 回だけ取りに行く。</summary>
    private async void OnTestClicked(object? sender, EventArgs e)
    {
        if (_track() is not { } track)
        {
            await DisplayAlertAsync("曲がありません", "先にキューを読み込んでください", "閉じる");
            return;
        }

        TestButton.IsEnabled = false;
        try
        {
            await _services.FetchStreamUrlAsync(track, CancellationToken.None, force: true);
        }
        catch (Exception)
        {
            // 失敗の内容は記録に出ている
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private async void OnCopyClicked(object? sender, EventArgs e)
    {
        await Clipboard.Default.SetTextAsync(string.Join(Environment.NewLine, _services.Journal.Lines));
        await DisplayAlertAsync("コピーしました", "メモやメッセージに貼り付けられます", "閉じる");
    }
}
