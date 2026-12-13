using BandcampBenrify.Core;
using BandcampBenrify.Phone.Playback;

namespace BandcampBenrify.Phone;

public partial class MainPage : ContentPage
{
    private readonly Services _services = Services.Instance;
    private readonly PlaybackController _player = Services.Instance.Player;
    private QueueLibrary? _library;
    private List<TrackRow> _rows = [];
    private bool _seeking;

    public MainPage()
    {
        InitializeComponent();
        _player.Changed += Refresh;
        Dispatcher.StartTimer(TimeSpan.FromMilliseconds(500), () =>
        {
            RefreshPosition();
            return true;
        });

        if (File.Exists(_services.QueuesPath) && QueueFile.Read(_services.QueuesPath) is { } saved)
        {
            Show(saved);
        }
    }

    private void Show(QueueLibrary library)
    {
        _library = library;
        QueuePicker.ItemsSource = library.Queues.Select(q => $"{q.Name} ({q.Tracks.Count} 曲)").ToList();
        QueuePicker.SelectedIndex = library.Queues.IndexOf(library.Selected);
    }

    private void OnQueueSelected(object? sender, EventArgs e)
    {
        if (_library is null || QueuePicker.SelectedIndex < 0)
        {
            return;
        }

        var tracks = _library.Queues[QueuePicker.SelectedIndex].Tracks;
        _rows = tracks.Select(t => new TrackRow(t)).ToList();
        TrackList.ItemsSource = _rows;
        _player.SetTracks(tracks);
        Refresh();
    }

    private async void OnImportClicked(object? sender, EventArgs e)
    {
        try
        {
            if (await FilePicker.Default.PickAsync() is not { } file)
            {
                return;
            }

            await using var stream = await file.OpenReadAsync();
            var library = await QueueFile.ImportAsync(stream, _services.QueuesPath);
            _services.Journal.Add($"キューを読み込み: {library.Queues.Count} 個、{library.Queues.Sum(q => q.Tracks.Count)} 曲");
            Show(library);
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
