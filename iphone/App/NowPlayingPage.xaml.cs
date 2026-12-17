using BandcampBenrify.Core;
using BandcampBenrify.Phone.Playback;

namespace BandcampBenrify.Phone;

/// <summary>再生中の画面から使う、一覧の画面の操作。移動先の選択肢は、渡した画面に出す。</summary>
public sealed record NowPlayingActions(Func<Page, Task> CheckNext, Func<Page, Task> Move, Func<bool> CanEdit, Func<bool> CanMove);

/// <summary>
/// 再生中の画面。一覧の上に重なって開き、閉じても再生は続く。ジャケットを大きく見せるだけで、音に合わせて動くものは無い。
/// 再生していない状態 (別の PC に切り替わったなど) になったら閉じる。
/// </summary>
public partial class NowPlayingPage : ContentPage
{
    private readonly PlaybackController _player = Services.Instance.Player;
    private readonly NowPlayingActions _actions;
    private readonly IDispatcherTimer _timer;
    private static readonly TimeSpan ArtDelay = TimeSpan.FromSeconds(1);
    private long? _shownTrackId;
    private bool _seeking;
    private bool _closing;

    public NowPlayingPage(NowPlayingActions actions)
    {
        InitializeComponent();
        _actions = actions;
        CloseButton.Source = Icons.Get("chevron.down", Icons.Off, 20);
        PreviousButton.Source = Icons.Get("backward.fill", Icons.Off, 26);
        NextButton.Source = Icons.Get("forward.fill", Icons.Off, 26);
        CheckNextIcon.Source = Icons.Get("checkmark", Icons.Off, 14);
        MoveIcon.Source = Icons.Get("arrow.right.arrow.left", Icons.Off, 14);
        _timer = Dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(500);
        _timer.Tick += (_, _) => RefreshPosition();
    }

    /// <summary>ジャケットは正方形。幅いっぱいにするが、下の操作が隠れないよう高さの半分までにする。</summary>
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        var side = Math.Max(0, Math.Min(width - 48, height * 0.5));
        ArtFrame.WidthRequest = side;
        ArtFrame.HeightRequest = side;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _player.Changed += Refresh;
        _timer.Start();
        Refresh();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _player.Changed -= Refresh;
        _timer.Stop();
    }

    private void Refresh()
    {
        if (_player.Current is not { } current)
        {
            _ = CloseAsync();
            return;
        }

        TitleLabel.Text = current.Title;
        ArtistLabel.Text = current.Artist;
        Icons.Set(PlayButton, _player.IsPlaying ? "pause.fill" : "play.fill", Icons.Off, 40);
        SemanticProperties.SetDescription(PlayButton, _player.IsPlaying ? "一時停止" : "再生");
        Icons.Set(ShuffleButton, "shuffle", _player.Shuffle ? Icons.On : Icons.Off, 20);
        Icons.Set(RepeatButton, "repeat.1", _player.RepeatOne ? Icons.On : Icons.Off, 20);
        StatusLabel.Text = _player.Status;
        StatusLabel.IsVisible = _player.Status.Length > 0;

        EditBar.IsVisible = _actions.CanEdit();
        MoveButton.IsEnabled = _actions.CanMove();
        MoveButton.Opacity = MoveButton.IsEnabled ? 1 : 0.4; // 色を指定したボタンは、押せなくても見た目が変わらない

        PositionSlider.Maximum = Math.Max(1, current.DurationSeconds);
        DurationLabel.Text = TrackRow.FormatTime(current.DurationSeconds);
        RefreshPosition();

        if (current.TrackId != _shownTrackId)
        {
            _shownTrackId = current.TrackId;
            _ = ShowArtAsync(current);
        }
    }

    private void RefreshPosition()
    {
        if (!_seeking)
        {
            PositionSlider.Value = Math.Min(_player.Position, PositionSlider.Maximum);
        }

        PositionLabel.Text = TrackRow.FormatTime(_seeking ? PositionSlider.Value : _player.Position);
    }

    /// <summary>
    /// ジャケットと背景を出す。届くまでに曲が替わっていたら、前の曲のものは出さない。
    /// 「次へ」を続けて押して飛ばした曲の分まで取らないよう、少し待ってから、まだ同じ曲なら取る。
    /// </summary>
    private async Task ShowArtAsync(TrackInfo track)
    {
        ArtImage.Source = null;
        BackgroundArt.Source = null;
        Shade.IsVisible = false;
        await Task.Delay(ArtDelay);
        if (_shownTrackId != track.TrackId
            || await Services.Instance.Art.GetAsync(track.ArtId) is not { } bytes
            || _shownTrackId != track.TrackId)
        {
            return;
        }

        ArtImage.Source = ImageSource.FromStream(() => new MemoryStream(bytes));
#if IOS
        var blurred = await Task.Run(() => ArtImages.Blurred(bytes));
        if (_shownTrackId == track.TrackId && blurred is not null)
        {
            BackgroundArt.Source = ImageSource.FromStream(() => new MemoryStream(blurred)); // 画面の部品は UI スレッドで作る
            Shade.IsVisible = true;
        }
#endif
    }

    private async Task CloseAsync()
    {
        if (_closing || !Navigation.ModalStack.Contains(this))
        {
            return;
        }

        _closing = true;
        await Navigation.PopModalAsync();
    }

    private async void OnCloseClicked(object? sender, EventArgs e) => await CloseAsync();

    private async void OnPlayClicked(object? sender, EventArgs e) => await _player.TogglePlayAsync();

    private async void OnNextClicked(object? sender, EventArgs e) => await _player.NextAsync();

    private async void OnPreviousClicked(object? sender, EventArgs e) => await _player.PreviousAsync();

    private void OnShuffleClicked(object? sender, EventArgs e)
    {
        _player.Shuffle = !_player.Shuffle;
        Refresh();
    }

    private void OnRepeatClicked(object? sender, EventArgs e)
    {
        _player.RepeatOne = !_player.RepeatOne;
        Preferences.Default.Set(AppSettings.RepeatOneKey, _player.RepeatOne);
        Refresh();
    }

    private async void OnCheckNextClicked(object? sender, TappedEventArgs e) => await _actions.CheckNext(this);

    private async void OnMoveClicked(object? sender, TappedEventArgs e)
    {
        if (_actions.CanMove())
        {
            await _actions.Move(this);
        }
    }

    private void OnSeekStarted(object? sender, EventArgs e) => _seeking = true;

    private void OnSeekCompleted(object? sender, EventArgs e)
    {
        _seeking = false;
        _player.Seek(PositionSlider.Value);
    }
}
