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

    private sealed class FakeAudio : IAudioQueue
    {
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

        public void SetNext(PlayItem? item) => Next = item;
        public void Play() { }
        public void Pause() { }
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
                Ended?.Invoke();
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
