using System.Net;
using BandcampBenrify.Core;
using BandcampBenrify.Phone.Playback;

namespace BandcampBenrify.Phone.Tests;

public sealed class ArtLoaderTests
{
    private readonly FakeHandler _handler = new();
    private readonly ArtLoader _loader;

    public ArtLoaderTests() => _loader = new ArtLoader(new HttpClient(_handler));

    [Fact]
    public async Task 同じジャケットは1回だけ取得する()
    {
        var first = await _loader.GetAsync(5);
        var second = await _loader.GetAsync(5);

        Assert.Equal([1, 2, 3], first);
        Assert.Equal(first, second);
        Assert.Equal([BandcampUrls.ArtUrl(5, ArtSize.Large)], _handler.Urls);
    }

    [Fact]
    public async Task 別のジャケットに替わったら取り直す()
    {
        await _loader.GetAsync(5);
        await _loader.GetAsync(6);
        await _loader.GetAsync(5);

        Assert.Equal(3, _handler.Urls.Count); // 覚えておくのは最後の 1 つだけ
    }

    [Fact]
    public async Task ジャケットが無い曲は取得しない()
    {
        Assert.Null(await _loader.GetAsync(null));
        Assert.Empty(_handler.Urls);
    }

    [Fact]
    public async Task 取得に失敗したら次に頼まれたとき取り直す()
    {
        _handler.Status = HttpStatusCode.InternalServerError;
        Assert.Null(await _loader.GetAsync(5));

        _handler.Status = HttpStatusCode.OK;
        Assert.Equal([1, 2, 3], await _loader.GetAsync(5));
        Assert.Equal(2, _handler.Urls.Count);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new ByteArrayContent([1, 2, 3]) });
        }
    }
}
