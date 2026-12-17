using System.Collections.ObjectModel;
using BandcampBenrify.Core;
using BandcampBenrify.Core.Sync;
using BandcampBenrify.Phone.Playback;
using BandcampBenrify.Phone.Sync;

namespace BandcampBenrify.Phone;

public partial class MainPage : ContentPage
{
    private const string SelectedQueueKey = "selected-queue";

    private readonly Services _services = Services.Instance;
    private readonly PlaybackController _player = Services.Instance.Player;
    private readonly PhoneSync _sync = Services.Instance.Sync;

    /// <summary>「読み込む」で入れたキュー。PC と組にする前だけ使う。</summary>
    private QueueLibrary? _imported;

    private QueueLibrary? _library;

    /// <summary>いま出しているキューがどの PC のものか。「読み込む」で入れたものなら null。</summary>
    private string? _pcId;

    private SavedQueue? _queue;
    private ObservableCollection<TrackRow> _rows = [];
    private bool _updatingPicker;
    private bool _pairing;
    private string? _miniArtUrl;

    public MainPage()
    {
        InitializeComponent();
        _player.Changed += Refresh;
        _player.RepeatOne = Preferences.Default.Get(AppSettings.RepeatOneKey, false);
        _sync.Changed += () => ShowLibrary();
        SettingsItem.IconImageSource = Icons.Bar("gearshape", Icons.Off, 17); // iOS 以外では文字の「設定」のまま
        PreviousButton.Source = Icons.Get("backward.fill", Icons.Off, 20);
        NextButton.Source = Icons.Get("forward.fill", Icons.Off, 20);

        if (_sync.PcName is null && File.Exists(_services.QueuesPath))
        {
            _imported = QueueFile.Read(_services.QueuesPath);
        }

        ShowLibrary();
        Loaded += (_, _) => IncomingLinks.Subscribe(uri => Dispatcher.Dispatch(() => _ = PairAsync(uri)));
    }

    /// <summary>
    /// いまのキューとチェックを画面に出す。同じキューを出し続けるときは、
    /// 一覧の位置と再生の順番を保つため、変わった所だけを直す。
    /// </summary>
    private void ShowLibrary(bool reload = false)
    {
        var view = _sync.View;
        _library = view?.Library ?? (_sync.PcName is null ? _imported : null);
        if (_pcId != view?.PcId)
        {
            // 前の PC (や、読み込んだキュー) の曲を流したまま操作して、新しい PC に混ざらないようにする
            _pcId = view?.PcId;
            _player.Clear();
            reload = true;
        }

        if (_sync.PcName is not null)
        {
            ToolbarItems.Remove(ImportItem);
        }

        EmptyLabel.Text = view is not null
            ? "出す曲がありません"
            : _sync.PcName is not null
                ? "右上の「設定」の「同期」で、PC のキューを受け取ります"
                : "右上の「設定」で PC と連携するか、「読み込む」で Windows 版の queues.json を選んでください";

        var previousId = _queue?.Id;
        _queue = _library is null ? null : SelectQueue(_library);

        _updatingPicker = true;
        QueuePicker.ItemsSource = _library?.Queues.Select(q => $"{q.Name} ({q.Tracks.Count} 曲)").ToList();
        QueuePicker.SelectedIndex = _queue is null ? -1 : _library!.Queues.IndexOf(_queue);
        _updatingPicker = false;

        var hidden = view is not null && Preferences.Default.Get(AppSettings.HideCheckedKey, false) ? view.CheckedIds : [];
        var tracks = _queue?.Tracks.Where(t => !hidden.Contains(t.TrackId)).ToList() ?? [];
        if (reload || _queue?.Id != previousId)
        {
            ReplaceRows(tracks);
            _player.SetTracks(tracks);
        }
        else
        {
            UpdateRows(tracks);
            _player.UpdateTracks(tracks);
        }

        foreach (var row in _rows)
        {
            row.IsChecked = view?.CheckedIds.Contains(row.Track.TrackId) == true;
        }

        Refresh();
    }

    /// <summary>iPhone で選んだキュー。選んでいなければ PC で表示していたもの、消えていたら先頭。</summary>
    private static SavedQueue SelectQueue(QueueLibrary library) =>
        Preferences.Default.Get<string?>(SelectedQueueKey, null) is { } id
            ? library.Queues.FirstOrDefault(q => q.Id == id) ?? library.Queues[0]
            : library.Selected;

    private void ReplaceRows(List<TrackInfo> tracks)
    {
        _rows = new ObservableCollection<TrackRow>(tracks.Select(CreateRow));
        TrackList.ItemsSource = _rows;
    }

    /// <summary>減った行を抜き、増えた行を差し込む。並びが変わっていたら全部入れ替える。</summary>
    private void UpdateRows(List<TrackInfo> tracks)
    {
        var canEdit = _sync.View is not null;
        var ids = tracks.Select(t => t.TrackId).ToHashSet();
        var removed = _rows.Count(r => !ids.Contains(r.Track.TrackId));
        var added = tracks.Count - (_rows.Count - removed);
        if (removed + Math.Abs(added) > 50 || _rows.Any(r => r.CanEdit != canEdit))
        {
            ReplaceRows(tracks);
            return;
        }

        for (var i = _rows.Count - 1; i >= 0; i--)
        {
            if (!ids.Contains(_rows[i].Track.TrackId))
            {
                _rows.RemoveAt(i);
            }
        }

        for (var i = 0; i < tracks.Count; i++)
        {
            if (i < _rows.Count && _rows[i].Track.TrackId == tracks[i].TrackId)
            {
                continue;
            }

            if (_rows.Count >= tracks.Count)
            {
                ReplaceRows(tracks);
                return;
            }

            _rows.Insert(i, CreateRow(tracks[i]));
        }
    }

    private TrackRow CreateRow(TrackInfo track) => new(track, canEdit: _sync.View is not null);

    private void OnQueueSelected(object? sender, EventArgs e)
    {
        if (_updatingPicker || _library is null || QueuePicker.SelectedIndex < 0)
        {
            return;
        }

        Preferences.Default.Set(SelectedQueueKey, _library.Queues[QueuePicker.SelectedIndex].Id);
        ShowLibrary();
    }

    /// <summary>「設定」の画面で「チェック済みを隠す」を変えて戻ってきたときに反映する。</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        ShowLibrary();
    }

    private async void OnSettingsClicked(object? sender, EventArgs e) => await Navigation.PushAsync(new SettingsPage(SampleTrack));

    /// <summary>QR から届いたリンクで組にする。Web ページのリンクで勝手に組にならないよう、必ず確かめる。</summary>
    private async Task PairAsync(string uri)
    {
        if (_pairing)
        {
            return;
        }

        _pairing = true;
        try
        {
            while (Navigation.ModalStack.Count > 0)
            {
                await Navigation.PopModalAsync(); // 再生中の画面を閉じてから確かめる
            }

            await Navigation.PopToRootAsync();
            if (SyncLink.TryParse(uri) is not { } link)
            {
                await DisplayAlertAsync("この QR は読めませんでした", "PC の Benrify の「iPhone と同期」で出した QR を読んでください", "閉じる");
                return;
            }

            var kind = _sync.Evaluate(link);
            if (kind != PairKind.SamePc)
            {
                var lost = kind == PairKind.OtherPc
                    ? $"いま連携している「{_sync.PcName}」のキューと、まだ送っていない操作 {_sync.UnsentCount} 件を、この iPhone から消します。"
                    : _imported is not null ? "「読み込む」で入れたキューは、PC のキューに置き換わります。" : "PC のキューとチェックを受け取ります。";
                if (!await DisplayAlertAsync($"「{link.PcName}」と連携しますか", lost, "連携する", "やめる"))
                {
                    return;
                }
            }

            var error = await SyncRunner.RunAsync(() => _sync.PairAsync(link, CancellationToken.None));
            if (error is null)
            {
                _imported = null;
                File.Delete(_services.QueuesPath); // アプリの中の写しだけ。選んだ元のファイルは残る
            }

            ShowLibrary();
            if (error is SyncException { Failure: SyncFailure.Unreachable })
            {
                await Navigation.PushAsync(new SettingsPage(SampleTrack, error));
            }
            else if (error is not null)
            {
                await DisplayAlertAsync("同期できませんでした", SyncRunner.Describe(error), "閉じる");
            }
        }
        catch (Exception ex)
        {
            // 画面の切り替えの途中などで失敗しても、黙って消さない (リンクを捨てたことが分かるように)
            _services.Journal.Add($"連携のリンクを扱えなかった: {ex.GetType().Name} {ex.Message}");
            await DisplayAlertAsync("連携できませんでした", "もう一度 QR を読んでください", "閉じる");
        }
        finally
        {
            _pairing = false;
        }
    }

    private async void OnMoreClicked(object? sender, EventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is not TrackRow row || _sync.View is not { } view || _queue is not { } queue)
        {
            return;
        }

        const string Move = "別のキューへ移す";
        var check = !row.IsChecked; // 選んでいるあいだに同期が終わって、変わることがある
        var toggle = check ? "チェックを付ける" : "チェックを外す";
        var choice = await DisplayActionSheetAsync(row.Track.Title, "やめる", null, view.Library.Queues.Count > 1 ? [toggle, Move] : [toggle]);
        if (choice == toggle)
        {
            _sync.SetChecked(view.PcId, row.Track, check);
        }
        else if (choice == Move)
        {
            await MoveAsync(this, view.PcId, row.Track, queue.Id);
        }
    }

    /// <summary>再生中の画面から使う操作。</summary>
    private NowPlayingActions CreateActions() => new(
        CheckNext: async _ =>
        {
            if (_player.Current is { } current && _pcId is { } pcId)
            {
                _sync.SetChecked(pcId, current, true);
                await _player.NextAsync();
            }
        },
        Move: async host =>
        {
            if (_player.Current is { } current && _queue is { } queue && _pcId is { } pcId)
            {
                await MoveAsync(host, pcId, current, queue.Id);
            }
        },
        CanEdit: () => _sync.View is not null,
        CanMove: () => _library?.Queues.Count > 1 && _player.Current is { } current && _queue?.Tracks.Any(t => t.TrackId == current.TrackId) == true);

    private async Task OpenNowPlayingAsync()
    {
        if (Navigation.ModalStack.OfType<NowPlayingPage>().Any())
        {
            return;
        }

        var page = new NowPlayingPage(CreateActions());
#if IOS
        Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.Page.SetModalPresentationStyle(
            page.On<Microsoft.Maui.Controls.PlatformConfiguration.iOS>(),
            Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.UIModalPresentationStyle.PageSheet);
#endif
        await Navigation.PushModalAsync(page);
    }

    private async void OnMiniPlayerTapped(object? sender, TappedEventArgs e) => await OpenNowPlayingAsync();

    /// <param name="host">移動先の選択肢を出す画面。</param>
    private async Task MoveAsync(Page host, string pcId, TrackInfo track, string fromQueueId)
    {
        if (_sync.View is not { } view || view.PcId != pcId)
        {
            return;
        }

        const string Cancel = "やめる";
        var targets = view.Library.Queues.Where(q => q.Id != fromQueueId).ToList();
        var labels = SyncText.UniqueLabels(targets.Select(q => q.Name));
        var choice = await host.DisplayActionSheetAsync($"「{track.Title}」の移動先", Cancel, null, [.. labels]);
        var index = choice is null or Cancel ? -1 : labels.IndexOf(choice);
        if (index >= 0)
        {
            _sync.Move(pcId, track, fromQueueId, targets[index].Id);
        }
    }

    private async void OnImportClicked(object? sender, EventArgs e)
    {
        try
        {
#if IOS
            var path = await JsonFilePicker.PickAsync();
#else
            var path = (await FilePicker.Default.PickAsync())?.FullPath;
#endif
            if (path is null)
            {
                return;
            }

            await using var stream = File.OpenRead(path);
            var library = await QueueFile.ImportAsync(stream, _services.QueuesPath);
            _services.Journal.Add($"キューを読み込み: {library.Queues.Count} 個、{library.Queues.Sum(q => q.Tracks.Count)} 曲");
            _imported = library;
            Preferences.Default.Remove(SelectedQueueKey);
            ShowLibrary(reload: true);
        }
        catch (Exception ex)
        {
            _services.Journal.Add($"読み込みの失敗: {ex.Message}");
            await DisplayAlertAsync("読み込めませんでした", ex.Message, "閉じる");
        }
    }

    /// <summary>「記録」の画面で試しに取る曲。</summary>
    private TrackInfo? SampleTrack() => _player.Current ?? _rows.FirstOrDefault()?.Track;

    private async void OnTrackTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is TrackRow row)
        {
            // 先に再生を始める (いまの曲がすぐ決まる)。再生中の画面は、再生していないと閉じてしまう
            var play = _player.PlayAsync(row.Track);
            await OpenNowPlayingAsync();
            await play;
        }
    }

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

    private void Refresh()
    {
        var current = _player.Current;
        foreach (var row in _rows)
        {
            row.IsCurrent = current is not null && row.Track.TrackId == current.TrackId;
        }

        MiniPlayer.IsVisible = current is not null;
        NowTitle.Text = current?.Title ?? "";
        NowArtist.Text = current?.Artist ?? "";
        var artUrl = current?.ArtUrl is { Length: > 0 } url ? url : null; // 一覧と同じ小さい画像 (取り直さない)
        if (artUrl != _miniArtUrl)
        {
            _miniArtUrl = artUrl;
            MiniArt.Source = artUrl is null ? null : ImageSource.FromUri(new Uri(artUrl));
        }

        Icons.Set(PlayButton, _player.IsPlaying ? "pause.fill" : "play.fill", Icons.Off, 22);
        Icons.Set(ShuffleButton, "shuffle", _player.Shuffle ? Icons.On : Icons.Off, 18);
        Icons.Set(RepeatButton, "repeat.1", _player.RepeatOne ? Icons.On : Icons.Off, 18);
        SemanticProperties.SetDescription(PlayButton, _player.IsPlaying ? "一時停止" : "再生");
        StatusLabel.Text = _player.Status;
        StatusLabel.IsVisible = _player.Status.Length > 0;
    }
}
