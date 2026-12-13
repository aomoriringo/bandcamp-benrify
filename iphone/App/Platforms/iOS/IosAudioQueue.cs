using AVFoundation;
using BandcampBenrify.Core;
using CoreMedia;
using Foundation;
using MediaPlayer;
using UIKit;

namespace BandcampBenrify.Phone.Playback;

/// <summary>
/// AVQueuePlayer で再生する。次の曲を先に並べておくので、画面を閉じていても iOS が続けて再生する。
/// ロック画面の曲名・ジャケット・操作ボタンもここで出す。
/// </summary>
public sealed class IosAudioQueue : IAudioQueue
{
    private static readonly HttpClient ArtHttp = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly AVQueuePlayer _player = new() { ActionAtItemEnd = AVPlayerActionAtItemEnd.Advance };
    private readonly Dictionary<AVPlayerItem, PlayItem> _items = [];
    private readonly Dictionary<AVPlayerItem, IDisposable> _statusObservers = [];
    private readonly List<IDisposable> _observers = [];
    private AVPlayerItem? _currentItem;
    private AVPlayerItem? _nextItem;
    private MPMediaItemArtwork? _artwork;
    private bool _pausedByInterruption;

    public IosAudioQueue()
    {
        AVAudioSession.SharedInstance().SetCategory(AVAudioSessionCategory.Playback);

        _observers.Add(_player.AddObserver("currentItem", NSKeyValueObservingOptions.New, _ => MainThread.BeginInvokeOnMainThread(OnCurrentItemChanged)));
        _observers.Add(_player.AddObserver("timeControlStatus", NSKeyValueObservingOptions.New, _ => MainThread.BeginInvokeOnMainThread(OnPlayingChanged)));
        _observers.Add(AVPlayerItem.Notifications.ObserveDidPlayToEndTime((_, e) => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_currentItem is not null && _nextItem is null && ReferenceEquals(Find(e.Notification.Object), _currentItem))
            {
                Ended?.Invoke();
            }
        })));
        _observers.Add(AVPlayerItem.Notifications.ObserveItemFailedToPlayToEndTime((_, e) => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (Find(e.Notification.Object) is { } item)
            {
                Fail(item, e.Error?.LocalizedDescription ?? "最後まで再生できませんでした");
            }
        })));
        _observers.Add(AVAudioSession.Notifications.ObserveInterruption((_, e) =>
        {
            var (type, option) = (e.InterruptionType, e.Option);
            MainThread.BeginInvokeOnMainThread(() => OnInterruption(type, option));
        }));

        // ロック画面・コントロールセンター・イヤホンのボタン
        var commands = MPRemoteCommandCenter.Shared;
        commands.PlayCommand.AddTarget(_ => Handle(Play));
        commands.PauseCommand.AddTarget(_ => Handle(Pause));
        commands.TogglePlayPauseCommand.AddTarget(_ => Handle(() =>
        {
            if (_player.TimeControlStatus == AVPlayerTimeControlStatus.Paused)
            {
                Play();
            }
            else
            {
                Pause();
            }
        }));
        commands.NextTrackCommand.AddTarget(_ => Handle(() => NextRequested?.Invoke()));
        commands.PreviousTrackCommand.AddTarget(_ => Handle(() => PreviousRequested?.Invoke()));
        commands.ChangePlaybackPositionCommand.AddTarget(e =>
        {
            var seconds = ((MPChangePlaybackPositionCommandEvent)e).PositionTime;
            return Handle(() => Seek(seconds));
        });
    }

    public event Action<PlayItem>? Advanced;

    public event Action? Ended;

    public event Action<PlayItem, string>? Failed;

    public event Action<bool>? PlayingChanged;

    public event Action? NextRequested;

    public event Action? PreviousRequested;

    public double Position => _player.CurrentTime is { IsIndefinite: false, IsInvalid: false } t ? t.Seconds : 0;

    public void Start(PlayItem item)
    {
        Clear();
        _currentItem = Create(item);
        _player.InsertItem(_currentItem, null);
        AVAudioSession.SharedInstance().SetActive(true, out _);
        _player.Play();
        ShowNowPlaying(item);
    }

    public void SetNext(PlayItem? item)
    {
        if (_nextItem is { } old)
        {
            _nextItem = null;
            _player.RemoveItem(old);
            Forget(old);
        }

        if (item is not null && _currentItem is not null)
        {
            _nextItem = Create(item);
            _player.InsertItem(_nextItem, _currentItem);
        }
    }

    public void Play()
    {
        AVAudioSession.SharedInstance().SetActive(true, out _);
        _player.Play();
        UpdatePosition();
    }

    public void Pause()
    {
        _pausedByInterruption = false;
        _player.Pause();
        UpdatePosition();
    }

    public void Stop() => Clear();

    public void Seek(double seconds) =>
        _player.Seek(CMTime.FromSeconds(seconds, 1000), _ => MainThread.BeginInvokeOnMainThread(UpdatePosition));

    private static MPRemoteCommandHandlerStatus Handle(Action action)
    {
        MainThread.BeginInvokeOnMainThread(action);
        return MPRemoteCommandHandlerStatus.Success;
    }

    private AVPlayerItem Create(PlayItem item)
    {
        var native = new AVPlayerItem(new NSUrl(item.Url));
        _items[native] = item;
        _statusObservers[native] = native.AddObserver("status", NSKeyValueObservingOptions.New, _ => MainThread.BeginInvokeOnMainThread(() =>
        {
            // 次の曲が先読みで失敗しても、順番が来るまでは何もしない
            if (native.Status == AVPlayerItemStatus.Failed && ReferenceEquals(native, _currentItem))
            {
                Fail(native, native.Error?.LocalizedDescription ?? "再生できませんでした");
            }
        }));
        return native;
    }

    private void Fail(AVPlayerItem native, string message)
    {
        if (_items.TryGetValue(native, out var item))
        {
            Clear();
            Failed?.Invoke(item, message);
        }
    }

    private void OnCurrentItemChanged()
    {
        var now = Find(_player.CurrentItem);
        if (now is null || !ReferenceEquals(now, _nextItem))
        {
            return;
        }

        var finished = _currentItem;
        _currentItem = now;
        _nextItem = null;
        if (finished is not null)
        {
            Forget(finished);
        }

        if (now.Status == AVPlayerItemStatus.Failed)
        {
            Fail(now, now.Error?.LocalizedDescription ?? "再生できませんでした");
            return;
        }

        var item = _items[now];
        ShowNowPlaying(item);
        Advanced?.Invoke(item);
    }

    private void OnPlayingChanged()
    {
        PlayingChanged?.Invoke(_player.TimeControlStatus != AVPlayerTimeControlStatus.Paused);
        UpdatePosition();
    }

    /// <summary>電話などで中断されたら止まり、終わって iOS が再開してよいと言ったら続きから再生する。</summary>
    private void OnInterruption(AVAudioSessionInterruptionType type, AVAudioSessionInterruptionOptions option)
    {
        if (type == AVAudioSessionInterruptionType.Began)
        {
            // この知らせが届いたときには、もう止まっていることがある
            _pausedByInterruption = _currentItem is not null;
        }
        else if (_pausedByInterruption)
        {
            _pausedByInterruption = false;
            if (option.HasFlag(AVAudioSessionInterruptionOptions.ShouldResume))
            {
                Play();
            }
        }
    }

    private void Clear()
    {
        _currentItem = null;
        _nextItem = null;
        _player.Pause();
        _player.RemoveAllItems();
        foreach (var native in _items.Keys.ToList())
        {
            Forget(native);
        }
    }

    private void Forget(AVPlayerItem native)
    {
        if (_statusObservers.Remove(native, out var observer))
        {
            observer.Dispose();
        }

        _items.Remove(native);
    }

    private AVPlayerItem? Find(NSObject? native) => native is AVPlayerItem item && _items.ContainsKey(item) ? item : null;

    private void ShowNowPlaying(PlayItem item)
    {
        _artwork = null;
        UpdateInfo(item, 0);
        _ = LoadArtworkAsync(item);
    }

    private async Task LoadArtworkAsync(PlayItem item)
    {
        var url = BandcampUrls.ArtUrl(item.Track.ArtId, ArtSize.Medium);
        if (url.Length == 0)
        {
            return;
        }

        try
        {
            var bytes = await ArtHttp.GetByteArrayAsync(url);
            if (UIImage.LoadFromData(NSData.FromArray(bytes)) is { } image && IsCurrent(item))
            {
                _artwork = new MPMediaItemArtwork(image.Size, _ => image);
                UpdateInfo(item, Position);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // ジャケットは無くても再生には困らない
        }
    }

    private bool IsCurrent(PlayItem item) =>
        _currentItem is { } c && _items.TryGetValue(c, out var current) && ReferenceEquals(current, item);

    private void UpdatePosition()
    {
        if (_currentItem is { } c && _items.TryGetValue(c, out var item))
        {
            UpdateInfo(item, Position);
        }
    }

    private void UpdateInfo(PlayItem item, double position)
    {
        var info = new MPNowPlayingInfo
        {
            Title = item.Track.Title,
            Artist = item.Track.Artist,
            AlbumTitle = item.Track.AlbumTitle,
            PlaybackDuration = item.Track.DurationSeconds,
            ElapsedPlaybackTime = position,
            PlaybackRate = _player.TimeControlStatus == AVPlayerTimeControlStatus.Paused ? 0 : 1,
        };
        if (_artwork is { } artwork)
        {
            info.Artwork = artwork;
        }

        MPNowPlayingInfoCenter.DefaultCenter.NowPlaying = info;
    }
}
