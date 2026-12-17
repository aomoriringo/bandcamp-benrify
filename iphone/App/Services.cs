using BandcampBenrify.Core;
using BandcampBenrify.Core.Sync;
using BandcampBenrify.Phone.Playback;
using BandcampBenrify.Phone.Sync;

namespace BandcampBenrify.Phone;

/// <summary>アプリ全体で 1 つだけ持つもの。</summary>
public sealed class Services
{
    private static Services? _instance;

    private Services()
    {
        Directory.CreateDirectory(DataDir);
        Journal = new Journal(Path.Combine(DataDir, "journal.txt"), IsBackground);
        Http = new ThrottledHttpClient(TimeSpan.FromSeconds(5));
        Http.StatusChanged += message =>
        {
            if (message is not null)
            {
                MainThread.BeginInvokeOnMainThread(() => Journal.Add(message));
            }
        };
        Client = new BandcampClient(Http, new DiskCache(Path.Combine(DataDir, "cache")));
        Art = new ArtLoader(new HttpClient { Timeout = TimeSpan.FromSeconds(20) });
        Player = new PlaybackController(
#if IOS
            new IosAudioQueue(Art),
#else
            new WindowsAudioQueue(),
#endif
            (track, ct) => FetchStreamUrlAsync(track, ct),
            Journal);
        // 中身は別のスレッドで読むので、ここで待っても固まらない
        Sync = PhoneSync.OpenAsync(DataDir, new SecureSecretStore(), SyncClient.SyncAsync, TimeProvider.System).GetAwaiter().GetResult();
        Journal.Add("アプリを起動");
    }

    /// <summary>画面を作るとき (UI スレッド) に初めて作られる。</summary>
    public static Services Instance => _instance ??= new Services();

    public Journal Journal { get; }

    public ThrottledHttpClient Http { get; }

    public BandcampClient Client { get; }

    public PlaybackController Player { get; }

    /// <summary>再生中の曲のジャケット。ロック画面と再生中の画面で使い回す。</summary>
    public ArtLoader Art { get; }

    public PhoneSync Sync { get; }

    public string QueuesPath => Path.Combine(DataDir, "queues.json");

    private static string DataDir =>
        Environment.GetEnvironmentVariable("BENRIFY_DATA_DIR") is { Length: > 0 } dir ? dir : FileSystem.AppDataDirectory;

    /// <summary>作品のページから URL を得る。実際にリクエストを送ったときだけ、成功 / 失敗を記録する。</summary>
    public async Task<string?> FetchStreamUrlAsync(TrackInfo track, CancellationToken ct, bool force = false)
    {
        var before = Http.TotalRequests;
        var started = DateTime.UtcNow;
        try
        {
            var url = await Client.GetStreamUrlAsync(track, force, ct);
            if (Http.TotalRequests > before)
            {
                Journal.Add($"ページ取得 成功 ({(DateTime.UtcNow - started).TotalSeconds:0.0} 秒): {track.AlbumTitle}");
            }

            return url;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Journal.Add($"ページ取得 失敗: {ex.GetType().Name} {ex.Message}");
            throw;
        }
    }

    private static bool IsBackground()
    {
#if IOS
        return UIKit.UIApplication.SharedApplication.ApplicationState == UIKit.UIApplicationState.Background;
#else
        return false;
#endif
    }
}
