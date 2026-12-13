using System.Text.Json;
using BandcampBenrify.Core;

namespace BandcampBenrify.Phone.Playback;

/// <summary>
/// 再生の進行。いまの曲が始まったらすぐ次の曲の URL を用意して渡しておく。
/// Bandcamp へのリクエストは Core の ThrottledHttpClient (同時に 1 件・間隔つき) を通り、
/// 送るのは URL の期限が切れている作品のページだけ。UI スレッドから使うこと。
/// </summary>
public sealed class PlaybackController
{
    /// <summary>続けてこの曲数だけ失敗したら止まる (失敗のたびにページを取りに行き続けないように)。</summary>
    public const int MaxConsecutiveFailures = 3;

    private readonly IAudioQueue _audio;
    private readonly Func<TrackInfo, CancellationToken, Task<string?>> _resolve;
    private readonly Journal _journal;
    private readonly Random _rng;
    private List<TrackInfo> _source = [];
    private List<TrackInfo> _order = [];
    private CancellationTokenSource _cts = new();
    private PlayItem? _next;
    private bool _shuffle;
    private bool _waitingForNext;
    private int _failures;
    private long? _retried;

    /// <param name="resolve">音声の URL を得る (期限内のものがあればリクエストは送らない)。再生できない曲は null。</param>
    public PlaybackController(
        IAudioQueue audio,
        Func<TrackInfo, CancellationToken, Task<string?>> resolve,
        Journal journal,
        Random? rng = null)
    {
        _audio = audio;
        _resolve = resolve;
        _journal = journal;
        _rng = rng ?? new Random();

        _audio.Advanced += OnAdvanced;
        _audio.Ended += OnEnded;
        _audio.Failed += (item, message) => _ = OnFailedAsync(item, message);
        _audio.PlayingChanged += playing =>
        {
            IsPlaying = playing;
            Changed?.Invoke();
        };
        _audio.NextRequested += () => _ = NextAsync();
        _audio.PreviousRequested += () => _ = PreviousAsync();
    }

    public event Action? Changed;

    public TrackInfo? Current { get; private set; }

    public bool IsPlaying { get; private set; }

    public string Status { get; private set; } = "";

    public double Position => _audio.Position;

    public bool Shuffle
    {
        get => _shuffle;
        set
        {
            if (_shuffle == value)
            {
                return;
            }

            _shuffle = value;
            BuildOrder();
            if (Current is not null)
            {
                // 次の曲が変わるので用意し直す (URL の期限内ならリクエストは送らない)
                CancelNext();
                _ = PrepareNextAsync(_cts.Token);
            }
        }
    }

    public void SetTracks(IEnumerable<TrackInfo> tracks)
    {
        _source = [.. tracks];
        BuildOrder();
        if (Current is not null)
        {
            CancelNext();
            _ = PrepareNextAsync(_cts.Token);
        }
    }

    public async Task PlayAsync(TrackInfo track)
    {
        _failures = 0;
        _retried = null;
        await StartAsync(track);
    }

    public async Task TogglePlayAsync()
    {
        if (Current is null)
        {
            if (_order.Count > 0)
            {
                await PlayAsync(_order[0]);
            }
        }
        else if (IsPlaying)
        {
            _audio.Pause();
        }
        else
        {
            _audio.Play();
        }
    }

    public async Task NextAsync()
    {
        if (Following(Current, 1) is { } track)
        {
            await PlayAsync(track);
        }
    }

    public async Task PreviousAsync()
    {
        if (Current is not null && _audio.Position > 3)
        {
            _audio.Seek(0);
        }
        else if (Following(Current, -1) is { } track)
        {
            await PlayAsync(track);
        }
    }

    public void Seek(double seconds) => _audio.Seek(seconds);

    private async Task StartAsync(TrackInfo track)
    {
        _cts.Cancel();
        var ct = (_cts = new CancellationTokenSource()).Token;
        _next = null;
        _waitingForNext = false;
        _audio.Stop();
        Current = track;
        SetStatus($"読み込み中: {track.Title}");

        for (var candidate = track; ;)
        {
            var item = await ResolveAsync(candidate, ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (item is not null)
            {
                Current = candidate;
                _audio.Start(item);
                _journal.Add($"再生: {item.Track.Title}");
                SetStatus("");
                await PrepareNextAsync(ct);
                return;
            }

            if (TooManyFailures() || Following(candidate, 1) is not { } following)
            {
                return;
            }

            candidate = following;
        }
    }

    /// <summary>次の曲の URL を用意して渡しておく。再生できない曲は飛ばす。</summary>
    private async Task PrepareNextAsync(CancellationToken ct)
    {
        for (var candidate = Following(Current, 1); candidate is not null; candidate = Following(candidate, 1))
        {
            var item = await ResolveAsync(candidate, ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (item is not null)
            {
                _next = item;
                if (_waitingForNext)
                {
                    // 用意が間に合わず、先に曲が終わっていた
                    _waitingForNext = false;
                    _audio.Start(item);
                    OnAdvanced(item);
                }
                else
                {
                    _audio.SetNext(item);
                }

                return;
            }

            if (TooManyFailures())
            {
                return;
            }
        }
    }

    private async Task<PlayItem?> ResolveAsync(TrackInfo track, CancellationToken ct)
    {
        try
        {
            var url = await _resolve(track, ct);
            if (url is not null)
            {
                return new PlayItem(track, url);
            }

            _journal.Add($"再生できない曲: {track.Title}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or BandcampParseException or JsonException or OperationCanceledException or ArgumentException)
        {
            _journal.Add($"取得できない: {track.Title} ({ex.Message})");
            SetStatus(ex.Message);
        }

        _failures++;
        return null;
    }

    private void OnAdvanced(PlayItem item)
    {
        _failures = 0;
        _retried = null;
        Current = item.Track;
        _next = null;
        _journal.Add($"次の曲へ: {item.Track.Title}");
        SetStatus("");
        _ = PrepareNextAsync(_cts.Token);
    }

    private void OnEnded()
    {
        if (Current is null)
        {
            return;
        }

        _waitingForNext = _next is null && _failures < MaxConsecutiveFailures;
        _journal.Add(_waitingForNext ? "曲が終わったが、次の曲の用意がまだ" : "曲が終わって停止");
    }

    private async Task OnFailedAsync(PlayItem item, string message)
    {
        _journal.Add($"再生の失敗: {item.Track.Title} — {message}");
        if (_retried != item.Track.TrackId)
        {
            // 長く止めていて URL の期限が切れた場合など。1 回だけやり直す (期限内ならリクエストは送らない)
            _retried = item.Track.TrackId;
            await StartAsync(item.Track);
            return;
        }

        _failures++;
        if (!TooManyFailures() && Following(item.Track, 1) is { } track)
        {
            await StartAsync(track);
        }
    }

    private bool TooManyFailures()
    {
        if (_failures < MaxConsecutiveFailures)
        {
            return false;
        }

        _journal.Add($"{MaxConsecutiveFailures} 曲続けて失敗したので停止");
        SetStatus($"{MaxConsecutiveFailures} 曲続けて失敗したので止めました。「記録」を見てください");
        return true;
    }

    private void CancelNext()
    {
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        _next = null;
        _audio.SetNext(null);
    }

    private void BuildOrder()
    {
        _order = [.. _source];
        if (!_shuffle)
        {
            return;
        }

        for (var i = _order.Count - 1; i > 0; i--)
        {
            var j = _rng.Next(i + 1);
            (_order[i], _order[j]) = (_order[j], _order[i]);
        }

        // 再生中の曲を先頭にして、残り全部がこのあとに流れるようにする
        if (Current is { } current && _order.FindIndex(t => t.TrackId == current.TrackId) is var at and > 0)
        {
            (_order[0], _order[at]) = (_order[at], _order[0]);
        }
    }

    private TrackInfo? Following(TrackInfo? from, int step)
    {
        if (_order.Count == 0)
        {
            return null;
        }

        var index = from is null ? -1 : _order.FindIndex(t => t.TrackId == from.TrackId);
        return index < 0 ? _order[0] : _order[(index + step + _order.Count) % _order.Count];
    }

    private void SetStatus(string text)
    {
        Status = text;
        Changed?.Invoke();
    }
}
