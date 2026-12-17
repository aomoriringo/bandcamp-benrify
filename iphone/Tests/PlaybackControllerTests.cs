using BandcampBenrify.Core;
using BandcampBenrify.Phone.Playback;

namespace BandcampBenrify.Phone.Tests;

public sealed class PlaybackControllerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("benrify-phone").FullName;
    private readonly FakeAudio _audio = new();
    private readonly List<long> _fetched = [];
    private readonly HashSet<long> _broken = [];
    private readonly Journal _journal;
    private readonly PlaybackController _player;

    public PlaybackControllerTests()
    {
        _journal = new Journal(Path.Combine(_dir, "journal.txt"), () => true);
        _player = new PlaybackController(_audio, (t, _) =>
        {
            _fetched.Add(t.TrackId);
            return _broken.Contains(t.TrackId) ? throw new HttpRequestException("だめ") : Task.FromResult<string?>($"page{t.TrackId}");
        }, _journal, new Random(1));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static TrackInfo Track(long id) => new() { TrackId = id, Title = $"曲{id}" };

    [Fact]
    public async Task 始まったらすぐ次の曲だけを用意する()
    {
        var tracks = Enumerable.Range(1, 10).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);

        Assert.Equal("page1", _audio.Current!.Url);
        Assert.Equal("page2", _audio.Next!.Url);
        Assert.Equal([1, 2], _fetched); // 先の曲までまとめて取りに行かない
    }

    [Fact]
    public async Task 次の曲が自動で始まったらそのまた次を用意して記録する()
    {
        var tracks = Enumerable.Range(1, 3).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);
        _audio.FinishCurrent();

        Assert.Equal(2, _player.Current!.TrackId);
        Assert.Equal(3, _audio.Next!.Track.TrackId);
        Assert.Equal(1, _journal.BackgroundAdvances);
    }

    [Fact]
    public async Task 再生できなければ1回だけやり直して次へ進む()
    {
        var tracks = new[] { Track(1), Track(2) };
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);
        _audio.FailCurrent();

        Assert.Equal(1, _audio.Current!.Track.TrackId);
        _audio.FailCurrent();
        Assert.Equal(2, _audio.Current!.Track.TrackId);
    }

    [Fact]
    public async Task 取得できない曲は飛ばし続けて失敗したら止まる()
    {
        var tracks = Enumerable.Range(1, 20).Select(i => Track(i)).ToList();
        _broken.Add(2);
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);
        Assert.Equal(3, _audio.Next!.Track.TrackId);

        _fetched.Clear();
        _broken.UnionWith(Enumerable.Range(1, 20).Select(i => (long)i));
        await _player.PlayAsync(tracks[4]);
        Assert.Null(_audio.Current);
        Assert.Equal(PlaybackController.MaxConsecutiveFailures, _fetched.Count);
    }

    [Fact]
    public async Task 再生が失敗し続けても無限に次へ進まない()
    {
        var tracks = Enumerable.Range(1, 50).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);
        for (var i = 0; i < 20 && _audio.Current is not null; i++)
        {
            _audio.FailCurrent();
        }

        Assert.Null(_audio.Current);
        Assert.True(_fetched.Count <= 12, $"{_fetched.Count} 回");
    }

    [Fact]
    public async Task 取り消した用意の失敗は回数に数えない()
    {
        // 曲2 は URL があるのに再生できず、曲3 はページが取れない。失敗は 2 曲だけなので曲4 へ進む
        var pending = new List<TaskCompletionSource<string?>>();
        var player = new PlaybackController(_audio, (t, _) =>
        {
            if (t.TrackId != 3)
            {
                return Task.FromResult<string?>($"page{t.TrackId}");
            }

            pending.Add(new TaskCompletionSource<string?>());
            return pending[^1].Task;
        }, _journal);
        var tracks = Enumerable.Range(1, 5).Select(i => Track(i)).ToList();
        player.SetTracks(tracks);
        await player.PlayAsync(tracks[0]);
        _audio.FinishCurrent();
        _audio.FailCurrent(); // 同じ曲をやり直す
        _audio.FailCurrent(); // あきらめて曲3 へ
        Assert.Equal(3, pending.Count); // 前の 2 回は取り消し済み

        foreach (var p in pending)
        {
            p.SetException(new HttpRequestException("だめ"));
        }

        for (var i = 0; i < 100 && _audio.Current is null; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(4, _audio.Current?.Track.TrackId);
        Assert.Single(_journal.Lines, l => l.Contains("取得できない: 曲3"));
    }

    [Fact]
    public async Task 先読みで失敗した曲は取り直さずに飛ばす()
    {
        // 曲2 は URL があるのに再生できず、曲3 はページが取れない。失敗は 2 曲だけなので曲4 へ進む
        _broken.Add(3);
        var tracks = Enumerable.Range(1, 5).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);
        _audio.FinishCurrent();
        _audio.FailCurrent(); // 同じ曲をやり直す
        _audio.FailCurrent(); // あきらめて次へ

        Assert.Equal(4, _audio.Current?.Track.TrackId);
        Assert.Single(_fetched, id => id == 3);
    }

    [Fact]
    public async Task 全部の曲が失敗したら曲数が少なくても止まる()
    {
        _broken.UnionWith([1, 2]);
        var tracks = new[] { Track(1), Track(2), Track(1) }; // 同じ曲が 2 回入っていても
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);

        Assert.Null(_audio.Current);
        Assert.Equal([1, 2], _fetched);
        Assert.NotEqual("", _player.Status);
    }

    [Fact]
    public async Task ランダムは一周するまで同じ曲を流さない()
    {
        var tracks = Enumerable.Range(1, 12).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[5]);
        _player.Shuffle = true;

        var heard = new List<long> { _player.Current!.TrackId };
        for (var i = 1; i < tracks.Count; i++)
        {
            _audio.FinishCurrent();
            heard.Add(_player.Current!.TrackId);
        }

        Assert.Equal(12, heard.Distinct().Count());
    }

    [Fact]
    public async Task 次の用意が間に合わなくても届いたら続ける()
    {
        var gate = new TaskCompletionSource<string?>();
        var player = new PlaybackController(_audio, (t, _) => t.TrackId == 2 ? gate.Task : Task.FromResult<string?>($"page{t.TrackId}"), _journal);
        var tracks = Enumerable.Range(1, 3).Select(i => Track(i)).ToList();
        player.SetTracks(tracks);
        var playing = player.PlayAsync(tracks[0]);
        _audio.FinishCurrent();
        gate.SetResult("page2");
        await playing;

        Assert.Equal(2, player.Current!.TrackId);
        Assert.Equal("page2", _audio.Current!.Url);
        Assert.Equal(3, _audio.Next!.Track.TrackId);
    }

    private static List<TrackInfo> Tracks(params long[] ids) => [.. ids.Select(Track)];

    /// <summary>[1, 2, 3, 4] の 2 を再生し、3 が用意された状態。</summary>
    private async Task PlaySecondOfFourAsync()
    {
        var tracks = Tracks(1, 2, 3, 4);
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[1]);
        Assert.Equal(3, _audio.Next!.Track.TrackId);
    }

    [Fact]
    public async Task 関係ない曲が減っても用意した曲はそのまま()
    {
        await PlaySecondOfFourAsync();
        var (fetched, next) = (_fetched.Count, _audio.Next);

        _player.UpdateTracks(Tracks(2, 3, 4));

        Assert.Equal(fetched, _fetched.Count);
        Assert.Same(next, _audio.Next);
        Assert.Equal(2, _player.Current!.TrackId);
    }

    [Fact]
    public async Task 外れた再生中の曲は流れ続け次はその後の曲で戻ってこない()
    {
        await PlaySecondOfFourAsync();

        _player.UpdateTracks(Tracks(1, 3, 4));

        Assert.Equal(2, _audio.Current!.Track.TrackId);
        Assert.Equal(2, _player.Current!.TrackId);
        var heard = new List<long>();
        for (var i = 0; i < 4; i++)
        {
            _audio.FinishCurrent();
            heard.Add(_player.Current!.TrackId);
        }

        Assert.Equal([3, 4, 1, 3], heard);
    }

    [Fact]
    public async Task 外れた再生中の曲のあとに前後の曲も外れても続きから流れる()
    {
        await PlaySecondOfFourAsync();

        _player.UpdateTracks(Tracks(1, 3, 4));
        _player.UpdateTracks(Tracks(1, 4));

        Assert.Equal(4, _audio.Next!.Track.TrackId);
    }

    [Fact]
    public async Task 先頭の再生中の曲が外れたら新しい先頭へ進む()
    {
        var tracks = Tracks(1, 2, 3);
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);

        _player.UpdateTracks(Tracks(2, 3));

        Assert.Equal(2, _audio.Next!.Track.TrackId);
        _audio.FinishCurrent();
        Assert.Equal(3, _audio.Next!.Track.TrackId);
    }

    [Fact]
    public async Task 用意した曲が外れたら次の曲を用意し直す()
    {
        await PlaySecondOfFourAsync();

        _player.UpdateTracks(Tracks(1, 2, 4));

        Assert.Equal(4, _audio.Next!.Track.TrackId);
    }

    [Fact]
    public async Task 外れた再生中の曲から次へと前へ()
    {
        await PlaySecondOfFourAsync();
        _player.UpdateTracks(Tracks(1, 3, 4));
        await _player.NextAsync();
        Assert.Equal(3, _player.Current!.TrackId);

        await PlaySecondOfFourAsync();
        _player.UpdateTracks(Tracks(1, 3, 4));
        await _player.PreviousAsync();
        Assert.Equal(1, _player.Current!.TrackId);
        Assert.Equal(3, _audio.Next!.Track.TrackId);
    }

    [Fact]
    public async Task ランダムでも残った曲の順番は変わらない()
    {
        async Task<List<long>> PlayAsync(Action<PlaybackController, List<long>>? change, int count)
        {
            var player = new PlaybackController(_audio, (t, _) => Task.FromResult<string?>($"page{t.TrackId}"), _journal, new Random(7));
            var tracks = Tracks([.. Enumerable.Range(1, 10).Select(i => (long)i)]);
            player.SetTracks(tracks);
            await player.PlayAsync(tracks[4]);
            player.Shuffle = true;
            var heard = new List<long> { player.Current!.TrackId };
            while (heard.Count < count)
            {
                if (heard.Count == 4)
                {
                    change?.Invoke(player, heard);
                }

                var item = _audio.Next!;
                _audio.FinishCurrent();
                Assert.Same(item.Track, player.Current);
                heard.Add(player.Current!.TrackId);
            }

            return heard;
        }

        var original = await PlayAsync(null, 10);
        var removed = original[6];

        var changed = await PlayAsync(
            (player, _) => player.UpdateTracks(Tracks([.. original.Order().Where(id => id != removed), 11])), 10);

        Assert.Equal(original.Where(id => id != removed), changed.Where(id => id != 11));
        Assert.True(changed.IndexOf(11) >= 4, "増えた曲は、まだ流れていない側に入る");
    }

    [Fact]
    public async Task 全部外れても再生中の曲は最後まで流れて止まる()
    {
        await PlaySecondOfFourAsync();

        _player.UpdateTracks([]);

        Assert.Equal(2, _audio.Current!.Track.TrackId);
        Assert.Null(_audio.Next);
        _audio.FinishCurrent();
        await _player.NextAsync();
        await _player.PreviousAsync();
        Assert.Equal(2, _player.Current!.TrackId);
        Assert.Contains("曲が終わって停止", _journal.Lines[^1]);
    }

    [Theory]
    [InlineData("更新")]
    [InlineData("別のキュー")]
    [InlineData("ランダム")]
    public async Task 読み込み中に一覧が変わっても選んだ曲は始まる(string change)
    {
        var gate = new TaskCompletionSource<string?>();
        var player = new PlaybackController(_audio, (t, _) => t.TrackId == 1 ? gate.Task : Task.FromResult<string?>($"page{t.TrackId}"), _journal);
        var tracks = Tracks(1, 2, 3);
        player.SetTracks(tracks);
        var playing = player.PlayAsync(tracks[0]);

        switch (change)
        {
            case "更新":
                player.UpdateTracks(Tracks(1, 3));
                break;
            case "別のキュー":
                player.SetTracks(Tracks(7, 8));
                break;
            default:
                player.Shuffle = true;
                break;
        }

        gate.SetResult("page1");
        await playing;

        Assert.Equal(1, _audio.Current?.Track.TrackId);
        Assert.NotNull(_audio.Next);
        Assert.Equal("", player.Status);
    }

    [Fact]
    public async Task キューを読み込んでも関係ないファイルでは前の内容を壊さない()
    {
        var stored = Path.Combine(_dir, "queues.json");
        var source = Path.Combine(_dir, "source.json");
        QueueLibraryStore.Save(source, QueueLibrary.CreateDefault([Track(1), Track(2)]));
        var before = File.ReadAllBytes(source);

        using (var s = File.OpenRead(source))
        {
            var library = await QueueFile.ImportAsync(s, stored);
            Assert.Equal(2, library.Queues[0].Tracks.Count);
        }

        Assert.Equal(before, File.ReadAllBytes(source));
        foreach (var bad in new[] { "[]", "{}", "こわれている" })
        {
            using var s = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(bad));
            await Assert.ThrowsAsync<InvalidDataException>(() => QueueFile.ImportAsync(s, stored));
        }

        Assert.Equal(2, QueueFile.Read(stored)!.Queues[0].Tracks.Count);
        Assert.Equal(3, Directory.GetFiles(_dir).Length + (File.Exists(Path.Combine(_dir, "journal.txt")) ? 0 : 1)); // 写しの残りが無い
    }

    [Fact]
    public async Task 空にすると止まって前の一覧の曲は流れない()
    {
        var tracks = new[] { Track(1), Track(2) };
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);

        _player.Clear();

        Assert.Null(_player.Current);
        Assert.Null(_audio.Current);
        Assert.Null(_audio.Next);
        await _player.NextAsync();
        await _player.TogglePlayAsync();
        Assert.Null(_player.Current);
    }

    [Fact]
    public async Task 読み込み中に空にしたら始まらない()
    {
        var url = new TaskCompletionSource<string?>();
        var player = new PlaybackController(_audio, (_, _) => url.Task, _journal);
        player.SetTracks([Track(1)]);
        var playing = player.PlayAsync(Track(1));

        player.Clear();
        url.SetResult("page1");
        await playing;

        Assert.Null(player.Current);
        Assert.Null(_audio.Current);
        Assert.Equal("", player.Status);
    }

    [Fact]
    public async Task 全部終わって止まったあとも再生で次の曲が始まる()
    {
        _player.SetTracks([Track(1)]);
        await _player.PlayAsync(Track(1));
        _player.UpdateTracks([]); // チェックして隠れ、流す曲が無くなった
        _audio.FinishCurrent();
        Assert.False(_player.IsPlaying); // ボタンは「再生」になる
        _fetched.Clear();

        _player.SetTracks([Track(5), Track(6)]);
        Assert.Empty(_fetched); // 止まっているあいだは取りに行かない
        await _player.TogglePlayAsync();

        Assert.Equal(5, _audio.Current!.Track.TrackId);
        Assert.Equal(6, _audio.Next!.Track.TrackId);
    }

    [Fact]
    public async Task 一曲リピートでは同じ曲を次に並べる()
    {
        var tracks = Enumerable.Range(1, 3).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        _player.RepeatOne = true;
        await _player.PlayAsync(tracks[0]);
        Assert.Equal(1, _audio.Next!.Track.TrackId);

        _audio.FinishCurrent();

        Assert.Equal(1, _player.Current!.TrackId);
        Assert.Equal(1, _audio.Next!.Track.TrackId);
        Assert.DoesNotContain(2L, _fetched);
    }

    [Fact]
    public async Task 一曲リピートでも次へと前へは別の曲に移る()
    {
        var tracks = Enumerable.Range(1, 3).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        _player.RepeatOne = true;
        await _player.PlayAsync(tracks[0]);

        await _player.NextAsync();
        Assert.Equal(2, _player.Current!.TrackId);
        Assert.Equal(2, _audio.Next!.Track.TrackId);

        await _player.PreviousAsync();
        Assert.Equal(1, _player.Current!.TrackId);
    }

    [Fact]
    public async Task 一曲リピートを切り替えると次の曲を並べ直す()
    {
        var tracks = Enumerable.Range(1, 3).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        await _player.PlayAsync(tracks[0]);
        Assert.Equal(2, _audio.Next!.Track.TrackId);

        _player.RepeatOne = true;
        await Task.Yield();
        Assert.Equal(1, _audio.Next!.Track.TrackId);

        _player.RepeatOne = false;
        await Task.Yield();
        Assert.Equal(2, _audio.Next!.Track.TrackId);
    }

    [Fact]
    public async Task 一曲リピートでも再生できない曲は繰り返さず次へ進む()
    {
        var tracks = Enumerable.Range(1, 3).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        _player.RepeatOne = true;
        await _player.PlayAsync(tracks[0]);

        _audio.FailCurrent(); // 1 回目はやり直す
        await Task.Yield();
        _audio.FailCurrent();
        await Task.Yield();

        Assert.Equal(2, _audio.Current!.Track.TrackId);
    }

    [Fact]
    public async Task 一覧から外れた曲も一曲リピートなら流し続ける()
    {
        var tracks = Enumerable.Range(1, 3).Select(i => Track(i)).ToList();
        _player.SetTracks(tracks);
        _player.RepeatOne = true;
        await _player.PlayAsync(tracks[0]);

        _player.UpdateTracks([tracks[1], tracks[2]]); // 別のキューへ移した / チェックして隠れた
        _audio.FinishCurrent();

        Assert.Equal(1, _player.Current!.TrackId);
        Assert.Equal(1, _audio.Next!.Track.TrackId);
    }

    private sealed class FakeAudio : IAudioQueue
    {
        private bool _paused;

        public event Action<PlayItem>? Advanced;
        public event Action? Ended;
        public event Action<PlayItem, string>? Failed;
        public event Action<bool>? PlayingChanged;
        public event Action? NextRequested { add { } remove { } }
        public event Action? PreviousRequested { add { } remove { } }

        public PlayItem? Current { get; private set; }
        public PlayItem? Next { get; private set; }
        public double Position => 0;

        public void Start(PlayItem item)
        {
            (Current, Next) = (item, null);
            PlayingChanged?.Invoke(true);
        }

        /// <summary>本物と同じで、曲が終わって止まったあとは並べられない。</summary>
        public void SetNext(PlayItem? item) => Next = Current is null ? null : item;
        public void Play() { }
        public void Pause()
        {
            _paused = true;
            PlayingChanged?.Invoke(false);
        }

        public void Stop() => (Current, Next) = (null, null);
        public void Seek(double seconds) { }

        public void FinishCurrent()
        {
            if (Next is { } next)
            {
                (Current, Next) = (next, null);
                Advanced?.Invoke(next);
            }
            else
            {
                Current = null;
                _paused = false;
                Ended?.Invoke();
                if (!_paused)
                {
                    PlayingChanged?.Invoke(true); // 本物の AVQueuePlayer は、流し終えても自分では止まらず、次を待つ
                }
            }
        }

        public void FailCurrent()
        {
            var item = Current!;
            Stop();
            Failed?.Invoke(item, "失敗");
        }
    }
}
