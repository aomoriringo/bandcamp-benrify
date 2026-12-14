using System.Collections.ObjectModel;
using BandcampBenrify.Core;
using BandcampBenrify.Core.Sync;
using BandcampBenrify.Phone.Playback;
using BandcampBenrify.Phone.Sync;

namespace BandcampBenrify.Phone;

public partial class MainPage : ContentPage
{
    private const string SelectedQueueKey = "selected-queue";
    private const string HideCheckedKey = "hide-checked";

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
    private bool _seeking;

    public MainPage()
    {
        InitializeComponent();
        _player.Changed += Refresh;
        _sync.Changed += () => ShowLibrary();
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(500), () =>
        {
            RefreshPosition();
            return true;
        });

        HideCheckedSwitch.IsToggled = Preferences.Default.Get(HideCheckedKey, false);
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

        SyncBar.IsVisible = view is not null;
        EditBar.IsVisible = view is not null;
        SyncButton.Text = _sync.UnsentCount > 0 ? $"同期 {_sync.UnsentCount}" : "同期";
        SyncResultLabel.Text = _sync.LastReport is { } report ? SyncText.Summary(report) : "";
        EmptyLabel.Text = view is not null
            ? "出す曲がありません"
            : _sync.PcName is not null
                ? "「同期」を押すと、PC のキューを受け取ります"
                : "右上の「PC」で PC と組にするか、「読み込む」で Windows 版の queues.json を選んでください";

        var previousId = _queue?.Id;
        _queue = _library is null ? null : SelectQueue(_library);

        _updatingPicker = true;
        QueuePicker.ItemsSource = _library?.Queues.Select(q => $"{q.Name} ({q.Tracks.Count} 曲)").ToList();
        QueuePicker.SelectedIndex = _queue is null ? -1 : _library!.Queues.IndexOf(_queue);
        _updatingPicker = false;

        var hidden = view is not null && HideCheckedSwitch.IsToggled ? view.CheckedIds : [];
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

    private void OnHideCheckedToggled(object? sender, ToggledEventArgs e)
    {
        Preferences.Default.Set(HideCheckedKey, e.Value);
        ShowLibrary();
    }

    private async void OnSyncDetailsClicked(object? sender, EventArgs e) => await Navigation.PushAsync(new SyncPage());

    private async void OnSyncClicked(object? sender, EventArgs e)
    {
        if (_sync.PcName is null)
        {
            await Navigation.PushAsync(new SyncPage());
            return;
        }

        await RunSyncAsync(() => _sync.SyncAsync(CancellationToken.None));
    }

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
                    ? $"いま組になっている「{_sync.PcName}」のキューと、まだ送っていない操作 {_sync.UnsentCount} 件を、この iPhone から消します。"
                    : _imported is not null ? "「読み込む」で入れたキューは、PC のキューに置き換わります。" : "PC のキューとチェックを受け取ります。";
                if (!await DisplayAlertAsync($"「{link.PcName}」と組にしますか", lost, "組にする", "やめる"))
                {
                    return;
                }
            }

            if (await RunSyncAsync(() => _sync.PairAsync(link, CancellationToken.None)))
            {
                _imported = null;
                File.Delete(_services.QueuesPath); // アプリの中の写しだけ。選んだ元のファイルは残る
                ShowLibrary();
            }
        }
        finally
        {
            _pairing = false;
        }
    }

    private async Task<bool> RunSyncAsync(Func<Task<SyncReport>> action)
    {
        SyncButton.IsEnabled = false;
        SyncButton.Text = "同期中…";
        try
        {
            var report = await action();
            _services.Journal.Add($"同期: {SyncText.Summary(report)}");
            return true;
        }
        catch (SyncException ex)
        {
            _services.Journal.Add($"同期の失敗: {ex.Failure} {ex.Refusal} {ex.InnerException?.GetType().Name}");
            if (ex.Failure == SyncFailure.Unreachable)
            {
                await Navigation.PushAsync(new SyncPage(ex));
            }
            else
            {
                await DisplayAlertAsync("同期できませんでした", SyncText.Failure(ex), "閉じる");
            }
        }
        catch (Exception ex)
        {
            _services.Journal.Add($"同期の失敗: {ex.GetType().Name} {ex.Message}");
            await DisplayAlertAsync("同期できませんでした", ex.Message, "閉じる");
        }
        finally
        {
            SyncButton.IsEnabled = true;
            ShowLibrary();
        }

        return false;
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
            await MoveAsync(view.PcId, row.Track, queue.Id);
        }
    }

    private async void OnCheckNextClicked(object? sender, EventArgs e)
    {
        if (_player.Current is { } current && _pcId is { } pcId)
        {
            _sync.SetChecked(pcId, current, true);
            await _player.NextAsync();
        }
    }

    private async void OnMoveClicked(object? sender, EventArgs e)
    {
        if (_player.Current is { } current && _queue is { } queue && _pcId is { } pcId)
        {
            await MoveAsync(pcId, current, queue.Id);
        }
    }

    private async Task MoveAsync(string pcId, TrackInfo track, string fromQueueId)
    {
        if (_sync.View is not { } view || view.PcId != pcId)
        {
            return;
        }

        const string Cancel = "やめる";
        var targets = view.Library.Queues.Where(q => q.Id != fromQueueId).ToList();
        var labels = SyncText.UniqueLabels(targets.Select(q => q.Name));
        var choice = await DisplayActionSheetAsync($"「{track.Title}」の移動先", Cancel, null, [.. labels]);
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

    private async void OnJournalClicked(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new JournalPage(() => _player.Current ?? _rows.FirstOrDefault()?.Track));

    private async void OnTrackTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as BindableObject)?.BindingContext is TrackRow row)
        {
            await _player.PlayAsync(row.Track);
        }
    }

    private async void OnPlayClicked(object? sender, EventArgs e) => await _player.TogglePlayAsync();

    private async void OnNextClicked(object? sender, EventArgs e) => await _player.NextAsync();

    private async void OnPreviousClicked(object? sender, EventArgs e) => await _player.PreviousAsync();

    private void OnShuffleClicked(object? sender, EventArgs e)
    {
        _player.Shuffle = !_player.Shuffle;
        ShuffleButton.Text = _player.Shuffle ? "ランダム" : "順番";
    }

    private void OnSeekStarted(object? sender, EventArgs e) => _seeking = true;

    private void OnSeekCompleted(object? sender, EventArgs e)
    {
        _seeking = false;
        _player.Seek(PositionSlider.Value);
    }

    private void Refresh()
    {
        var current = _player.Current;
        foreach (var row in _rows)
        {
            row.IsCurrent = current is not null && row.Track.TrackId == current.TrackId;
        }

        NowTitle.Text = current?.Title ?? "再生していません";
        NowArtist.Text = current?.Artist ?? "";
        PlayButton.Text = _player.IsPlaying ? "一時停止" : "再生";
        StatusLabel.Text = _player.Status;
        StatusLabel.IsVisible = _player.Status.Length > 0;
        CheckNextButton.IsEnabled = current is not null;
        MoveButton.IsVisible = _library?.Queues.Count > 1;
        MoveButton.IsEnabled = current is not null && _queue?.Tracks.Any(t => t.TrackId == current.TrackId) == true;
        foreach (var button in new[] { CheckNextButton, MoveButton })
        {
            button.Opacity = button.IsEnabled ? 1 : 0.4; // 色を指定したボタンは、押せなくても見た目が変わらない
        }

        PositionSlider.Maximum = Math.Max(1, current?.DurationSeconds ?? 1);
        DurationLabel.Text = TrackRow.FormatTime(current?.DurationSeconds ?? 0);
        RefreshPosition();
    }

    private void RefreshPosition()
    {
        if (!_seeking)
        {
            PositionSlider.Value = Math.Min(_player.Position, PositionSlider.Maximum);
        }

        PositionLabel.Text = TrackRow.FormatTime(_seeking ? PositionSlider.Value : _player.Position);
    }
}
