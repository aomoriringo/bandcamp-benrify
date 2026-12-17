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

    /// <summary>最後にちゃんと進んでから失敗した曲。取り直さずに飛ばす。</summary>
    private readonly HashSet<long> _failed = [];

    private List<TrackInfo> _source = [];
    private List<TrackInfo> _order = [];
    private CancellationTokenSource _cts = new();
    private PlayItem? _next;
    private bool _shuffle;
    private bool _repeatOne;
    private bool _waitingForNext;

    /// <summary>選んだ曲を読み込んでいる途中。次の曲は、始まったあとに用意する。</summary>
    private bool _loading;

    /// <summary>流す曲が無くなって止まった。続きからは再生できないので、「再生」で次の曲を始める。</summary>
    private bool _finished;

    /// <summary>一覧から外れたが、まだ再生している曲。続きの位置が分かるように、次の曲へ移るまで順番に残す。</summary>
    private long? _departed;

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
            RenewNext();
        }
    }

    /// <summary>
    /// 1 曲リピート (Windows 版の RepeatOne と同じ)。曲が終わったら同じ曲を頭から流す。
    /// 「次へ」「前へ」では別の曲に移る。再生できない曲は繰り返さない。
    /// </summary>
    public bool RepeatOne
    {
        get => _repeatOne;
        set
        {
            if (_repeatOne == value)
            {
                return;
            }

            _repeatOne = value;
            RenewNext();
        }
    }

    /// <summary>別のキューに替える。同じキューの中身が変わったときは <see cref="UpdateTracks"/>。</summary>
    public void SetTracks(IEnumerable<TrackInfo> tracks)
    {
        _source = [.. tracks];
        BuildOrder();
        RenewNext();
    }

    /// <summary>止めて、一覧も再生中の曲も空にする。</summary>
    public void Clear()
    {
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        (_source, _order) = ([], []);
        (_next, _departed, _retried) = (null, null, null);
        (_waitingForNext, _loading, _finished) = (false, false, false);
        _failed.Clear();
        Current = null;
        _audio.Stop();
        SetStatus("");
    }

    /// <summary>
    /// 同じキューの中身が変わった。残った曲の順番は変えず (ランダムも混ぜ直さない)、
    /// 次の曲が変わらなければ用意済みのものをそのまま使う。再生中の曲は、外れても最後まで流す。
    /// </summary>
    public void UpdateTracks(IReadOnlyList<TrackInfo> tracks)
    {
        var before = Upcoming(Current)?.TrackId;
        var old = _order;
        _source = [.. tracks];
        var ids = tracks.Select(t => t.TrackId).ToHashSet();
        _departed = Current is { } c && !ids.Contains(c.TrackId) && old.Any(t => t.TrackId == c.TrackId) ? c.TrackId : null;

        if (_shuffle)
        {
            var known = old.Select(t => t.TrackId).ToHashSet();
            _order = [.. old.Where(t => ids.Contains(t.TrackId) || t.TrackId == _departed)];
            var played = _order.FindIndex(t => t.TrackId == Current?.TrackId) + 1;
            foreach (var added in tracks.Where(t => !known.Contains(t.TrackId)))
            {
                _order.Insert(_rng.Next(played, _order.Count + 1), added);
            }
        }
        else
        {
            _order = [.. tracks];
            if (_departed is not null)
            {
                // 元の並びでいちばん近い、前の曲のすぐ後ろに置く
                var previous = old.TakeWhile(t => t.TrackId != _departed).LastOrDefault(t => ids.Contains(t.TrackId));
                _order.Insert(previous is null ? 0 : _order.FindIndex(t => t.TrackId == previous.TrackId) + 1, Current!);
            }
        }

        if (Upcoming(Current)?.TrackId != before)
        {
            RenewNext();
        }
    }

    public async Task PlayAsync(TrackInfo track)
    {
        _failed.Clear();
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
        else if (_finished)
        {
            await PlayAsync(Following(Current, 1) ?? Current);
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
        _finished = false;
        _loading = true;
        _audio.Stop();
        MoveTo(track);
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
                _loading = false;
                MoveTo(candidate);
                _audio.Start(item);
                _journal.Add($"再生: {item.Track.Title}");
                SetStatus("");
                await PrepareNextAsync(ct);
                return;
            }

            if (NextAfterFailure(candidate) is not { } following)
            {
                _loading = false;
                return;
            }

            candidate = following;
        }
    }

    /// <summary>次の曲の URL を用意して渡しておく。再生できない曲は飛ばす。</summary>
    private async Task PrepareNextAsync(CancellationToken ct)
    {
        for (var candidate = Upcoming(Current); candidate is not null; candidate = NextAfterFailure(candidate))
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
        }
    }

    private async Task<PlayItem?> ResolveAsync(TrackInfo track, CancellationToken ct)
    {
        try
        {
            var url = await _resolve(track, ct);
            ct.ThrowIfCancellationRequested();
            if (url is not null)
            {
                return new PlayItem(track, url);
            }

            _journal.Add($"再生できない曲: {track.Title}");
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            // 取り消した用意の失敗は数えない (そのあと選び直した曲が飛ばされてしまう)
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or BandcampParseException or JsonException or OperationCanceledException or ArgumentException)
        {
            _journal.Add($"取得できない: {track.Title} ({ex.Message})");
            SetStatus(ex.Message);
        }

        _failed.Add(track.TrackId);
        return null;
    }

    private void OnAdvanced(PlayItem item)
    {
        _failed.Clear();
        _retried = null;
        MoveTo(item.Track);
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

        _waitingForNext = _next is null && _failed.Count < MaxConsecutiveFailures && Upcoming(Current) is not null;
        _finished = !_waitingForNext;
        if (_finished)
        {
            _audio.Pause(); // 流し終えても iOS は次を待ち続け、「再生中」のままになる
        }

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

        _failed.Add(item.Track.TrackId);
        if (NextAfterFailure(item.Track) is { } track)
        {
            await StartAsync(track);
        }
    }

    /// <summary>失敗した曲の次に試す曲。失敗が続いたときと、試せる曲が残っていないときは null (止まる)。</summary>
    private TrackInfo? NextAfterFailure(TrackInfo track)
    {
        if (_failed.Count >= MaxConsecutiveFailures)
        {
            _journal.Add($"{MaxConsecutiveFailures} 曲続けて失敗したので停止");
            SetStatus($"{MaxConsecutiveFailures} 曲続けて失敗したので止めました。「設定」の「ログ」を見てください");
            return null;
        }

        if (NextPlayable(track) is { } next)
        {
            return next;
        }

        _journal.Add("どの曲も失敗したので停止");
        SetStatus("どの曲も再生できなかったので止めました。「設定」の「ログ」を見てください");
        return null;
    }

    /// <summary>いまの曲のあとに並べる曲。1 曲リピートならいまの曲 (再生できなかった曲は繰り返さない)。</summary>
    private TrackInfo? Upcoming(TrackInfo? from) =>
        _repeatOne && from is not null && !_failed.Contains(from.TrackId) ? from : NextPlayable(from);

    /// <summary>次の曲。失敗したばかりの曲は飛ばす。</summary>
    private TrackInfo? NextPlayable(TrackInfo? from) => After(from, 1).FirstOrDefault(t => !_failed.Contains(t.TrackId));

    private TrackInfo? Following(TrackInfo? from, int step) => After(from, step).FirstOrDefault();

    /// <summary>その曲のあと (step が -1 なら前) に流す曲を、一周分。一覧から外れた曲は含めない。</summary>
    private IEnumerable<TrackInfo> After(TrackInfo? from, int step)
    {
        var (order, count) = (_order, _order.Count);
        var index = from is null ? -1 : order.FindIndex(t => t.TrackId == from.TrackId);
        if (index < 0 && step < 0)
        {
            index = 1; // 位置の分からない曲の「前」は先頭にする
        }

        return Enumerable.Range(1, count)
            .Select(n => order[(((index + (n * step)) % count) + count) % count])
            .Where(t => t.TrackId != _departed);
    }

    /// <summary>いまの曲を替える。一覧から外れていた曲は、離れたら順番からも除く。</summary>
    private void MoveTo(TrackInfo track)
    {
        Current = track;
        if (_departed is { } departed && departed != track.TrackId)
        {
            _order.RemoveAll(t => t.TrackId == departed);
            _departed = null;
        }
    }

    /// <summary>
    /// 次の曲が変わったので用意し直す (URL の期限内ならリクエストは送らない)。
    /// 選んだ曲の読み込み中なら何もしない。ここで取り消すと、その曲が始まらなくなる。
    /// 流し終えて止まっているときも何もしない。「再生」を押したときに取りに行く。
    /// </summary>
    private void RenewNext()
    {
        if (Current is null || _loading || _finished)
        {
            return;
        }

        _cts.Cancel();
        _cts = new CancellationTokenSource();
        _next = null;
        _audio.SetNext(null);
        _ = PrepareNextAsync(_cts.Token);
    }

    private void BuildOrder()
    {
        _departed = null;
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

    private void SetStatus(string text)
    {
        Status = text;
        Changed?.Invoke();
    }
}
