namespace BandcampBenrify.Phone;

/// <summary>QR から届いたリンク。画面ができる前に届いたものは、できるまで取っておく。</summary>
public static class IncomingLinks
{
    private static string? _waiting;
    private static Action<string>? _handler;

    public static void Receive(string uri)
    {
        if (_handler is null)
        {
            _waiting = uri;
        }
        else
        {
            _handler(uri);
        }
    }

    public static void Subscribe(Action<string> handler)
    {
        _handler = handler;
        if (_waiting is { } uri)
        {
            _waiting = null;
            handler(uri);
        }
    }
}
