using BandcampBenrify.Core;

namespace BandcampBenrify.Core.Tests;

public sealed class CheckedTrackStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "benrify-checked-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_dir, "checked.json");

    private static TrackInfo Track(long id) => new()
    {
        TrackId = id,
        Title = $"Song {id}",
        Artist = "Artist",
        AlbumTitle = "Album",
        TrackUrl = $"https://x.bandcamp.com/track/song-{id}",
    };

    [Fact]
    public void CheckAndUncheck_PersistAcrossInstances()
    {
        var store = new CheckedTrackStore(FilePath);
        Assert.Equal(2, store.Set([Track(1), Track(2)], true, DateTimeOffset.Now));
        Assert.Equal(0, store.Set([Track(1)], true, DateTimeOffset.Now)); // 既にチェック済みなら変化なし

        var reloaded = new CheckedTrackStore(FilePath);
        Assert.True(reloaded.Contains(1));
        Assert.True(reloaded.Contains(2));
        Assert.Equal("Song 1", reloaded.Items.Single(i => i.TrackId == 1).Title);

        Assert.Equal(1, reloaded.Set([Track(1)], false, DateTimeOffset.Now));
        Assert.False(new CheckedTrackStore(FilePath).Contains(1));
        Assert.True(new CheckedTrackStore(FilePath).Contains(2));
    }

    [Fact]
    public void NoFile_StartsEmpty_AndDoesNotCreateFileUntilChanged()
    {
        var store = new CheckedTrackStore(FilePath);
        Assert.Equal(0, store.Count);
        Assert.Equal(0, store.Set([Track(1)], false, DateTimeOffset.Now));
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void BrokenFile_IsBackedUpInsteadOfOverwritten()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ not json");

        var store = new CheckedTrackStore(FilePath);

        Assert.Equal(0, store.Count);
        Assert.NotNull(store.LoadError);
        var backup = Assert.Single(Directory.GetFiles(_dir, "checked.json.broken-*"));
        Assert.Equal("{ not json", File.ReadAllText(backup));
    }

    [Fact]
    public void Apply_RecordsTimeOfEachChange()
    {
        var first = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(9));
        var second = first.AddMinutes(5);
        var store = new CheckedTrackStore(FilePath);
        store.Set([Track(3)], true, first);

        Assert.Equal(3, store.Apply([(Track(1), true, first), (Track(2), true, second), (Track(3), false, second)]));

        foreach (var opened in new[] { store, new CheckedTrackStore(FilePath) })
        {
            Assert.Equal(first, opened.Items.Single(i => i.TrackId == 1).CheckedAt);
            Assert.Equal(second, opened.Items.Single(i => i.TrackId == 2).CheckedAt);
            Assert.False(opened.Contains(3));
        }
    }

    [Fact]
    public void Apply_SaveFails_RestoresMemory()
    {
        var now = DateTimeOffset.Now;
        var store = new CheckedTrackStore(FilePath);
        store.Set([Track(2)], true, now);
        Directory.CreateDirectory(FilePath + ".tmp"); // 一時ファイルに書けなくする

        Assert.ThrowsAny<Exception>(() => store.Apply([(Track(1), true, now), (Track(2), false, now)]));

        Assert.False(store.Contains(1));
        Assert.True(store.Contains(2));

        Directory.Delete(FilePath + ".tmp");
        Assert.Equal(1, store.Apply([(Track(1), true, now)]));
        Assert.True(new CheckedTrackStore(FilePath).Contains(1));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
