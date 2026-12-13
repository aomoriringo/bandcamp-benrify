using Windows.Media.Core;
using Windows.Media.Playback;

namespace BandcampBenrify.Phone.Playback;

/// <summary>PC 上で画面と再生の流れを確かめるための簡単な実装 (配るものではない)。</summary>
public sealed class WindowsAudioQueue : IAudioQueue
{
    private readonly MediaPlayer _player = new() { AudioCategory = MediaPlayerAudioCategory.Media };
    private PlayItem? _current;
    private PlayItem? _next;

    public WindowsAudioQueue()
    {
        _player.IsMuted = Environment.GetEnvironmentVariable("BENRIFY_MUTE") == "1";
        _player.MediaEnded += (_, _) => MainThread.BeginInvokeOnMainThread(OnEnded);
        _player.MediaFailed += (_, e) =>
        {
            var message = $"{e.Error} {e.ErrorMessage}".Trim();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_current is { } item)
                {
                    Failed?.Invoke(item, message);
                }
            });
        };
        _player.PlaybackSession.PlaybackStateChanged += (s, _) =>
        {
            var playing = s.PlaybackState is MediaPlaybackState.Playing or MediaPlaybackState.Opening or MediaPlaybackState.Buffering;
            MainThread.BeginInvokeOnMainThread(() => PlayingChanged?.Invoke(playing));
        };

        // 同じ PC で使っている Windows 版のメディアキー操作を横取りしない
        _player.CommandManager.IsEnabled = false;
    }

    public event Action<PlayItem>? Advanced;

    public event Action? Ended;

    public event Action<PlayItem, string>? Failed;

    public event Action<bool>? PlayingChanged;

    public event Action? NextRequested { add { } remove { } }

    public event Action? PreviousRequested { add { } remove { } }

    public double Position => _player.PlaybackSession.Position.TotalSeconds;

    public void Start(PlayItem item)
    {
        _next = null;
        Open(item);
    }

    public void SetNext(PlayItem? item) => _next = item;

    public void Play() => _player.Play();

    public void Pause() => _player.Pause();

    public void Stop()
    {
        _current = null;
        _next = null;
        _player.Pause();
        _player.Source = null;
    }

    public void Seek(double seconds) => _player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);

    private void OnEnded()
    {
        if (_next is { } next)
        {
            _next = null;
            Open(next);
            Advanced?.Invoke(next);
        }
        else
        {
            Ended?.Invoke();
        }
    }

    private void Open(PlayItem item)
    {
        _current = item;
        _player.Source = MediaSource.CreateFromUri(new Uri(item.Url));
        _player.Play();
    }
}
