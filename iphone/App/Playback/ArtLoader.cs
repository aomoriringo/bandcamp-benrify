using BandcampBenrify.Core;

namespace BandcampBenrify.Phone.Playback;

/// <summary>
/// 再生中の曲のジャケット (700px) を取得する。ロック画面と再生中の画面で同じものを使い、1 曲に 1 回だけ取得する。
/// 覚えておくのは最後に頼まれた 1 枚だけ。失敗したら覚えず、次に頼まれたら取り直す。
/// </summary>
public sealed class ArtLoader(HttpClient http)
{
    private readonly Lock _gate = new();
    private long? _artId;
    private Task<byte[]?>? _task;

    /// <summary>ジャケットの中身。ジャケットが無い・取得できないときは null。</summary>
    public Task<byte[]?> GetAsync(long? artId)
    {
        var url = BandcampUrls.ArtUrl(artId, ArtSize.Large);
        if (url.Length == 0)
        {
            return Task.FromResult<byte[]?>(null);
        }

        lock (_gate)
        {
            // 失敗した (null で終わった) ものは覚えておかず、取り直す
            if (_artId != artId || _task is null or { IsCompleted: true, Result: null })
            {
                _artId = artId;
                _task = FetchAsync(url);
            }

            return _task;
        }
    }

    private async Task<byte[]?> FetchAsync(string url)
    {
        try
        {
            return await http.GetByteArrayAsync(url).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return null;
        }
    }
}
