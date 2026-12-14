using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace BandcampBenrify.Core.Sync;

/// <summary>
/// 同期の受け口 (Windows 側)。1 回の接続で 1 回の同期をし、同時に 1 台だけ受ける。
/// 家のネットワークの番地以外からの接続は、何も読まずに切る。
/// </summary>
public sealed class SyncServer : IAsyncDisposable
{
    public const int DefaultPort = 47824;

    private static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(30);

    private readonly SyncPairing _pairing;
    private readonly SyncHost _host;
    private readonly string _pcName;
    private readonly Func<Func<object>, Task<object>> _run;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private Task _loop = Task.CompletedTask;

    /// <param name="run">
    /// 渡した処理を画面のスレッドで動かす。組の確認と反映は必ずこれを通し、画面の操作と混ざらないようにする。
    /// </param>
    public SyncServer(
        SyncPairing pairing,
        SyncHost host,
        string pcName,
        Func<Func<object>, Task<object>> run,
        int port = DefaultPort,
        IPAddress? address = null)
    {
        _pairing = pairing;
        _host = host;
        _pcName = pcName;
        _run = run;
        _listener = new TcpListener(address ?? IPAddress.Any, port);
    }

    /// <summary>1 回の同期が終わった (断ったときも)。画面のスレッドで呼ぶ。</summary>
    public event Action<SyncResponse>? Synced;

    /// <summary>接続が途中でだめになった。つながらない原因を調べるため。どのスレッドで呼ぶかは決まっていない。</summary>
    public event Action<Exception>? Failed;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>合言葉を確かめるまでに待つ時間。黙っている相手が、ほかの接続をふさぎ続けないように短くする。</summary>
    internal TimeSpan HelloTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>次の同期を、反映したあと返事を送らずに切る (返事が届かなかった場合を試すため)。</summary>
    internal bool DropNextReply { get; set; }

    /// <summary>受け口を開く。番号が使われていたら <see cref="SocketException"/>。</summary>
    public void Start()
    {
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Stop();
        await _loop.ConfigureAwait(false);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                if (client.Client.RemoteEndPoint is IPEndPoint remote && SyncNetwork.IsPrivate(remote.Address))
                {
                    await HandleAsync(client).ConfigureAwait(false);
                }
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // 1 つの接続の失敗で、受け口を閉じない
                Failed?.Invoke(ex);
            }
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using var total = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        total.CancelAfter(TotalTimeout);
        await using var ssl = new SslStream(client.GetStream());

        using (var hello = CancellationTokenSource.CreateLinkedTokenSource(total.Token))
        {
            hello.CancelAfter(HelloTimeout);
            await ssl.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions { ServerCertificate = _pairing.Certificate }, hello.Token).ConfigureAwait(false);
            var message = await SyncWire.ReadAsync<SyncHello>(ssl, SyncWire.HelloLimit, hello.Token).ConfigureAwait(false);
            var welcome = await RunAsync(() => Greet(message), hello.Token).ConfigureAwait(false);
            await SyncWire.WriteAsync(ssl, welcome, hello.Token).ConfigureAwait(false);
            if (welcome.Refusal is not null)
            {
                await ssl.ShutdownAsync().WaitAsync(hello.Token).ConfigureAwait(false);
                return;
            }
        }

        var request = await SyncWire.ReadAsync<SyncRequest>(ssl, SyncWire.BodyLimit, total.Token).ConfigureAwait(false);
        var response = await RunAsync(
            () =>
            {
                var result = _host.Sync(request.Operations);
                Synced?.Invoke(result);
                return result;
            },
            total.Token).ConfigureAwait(false);
        if (DropNextReply)
        {
            DropNextReply = false;
            return;
        }

        await SyncWire.WriteAsync(ssl, response, total.Token).ConfigureAwait(false);
        await ssl.ShutdownAsync().WaitAsync(total.Token).ConfigureAwait(false);
    }

    private SyncWelcome Greet(SyncHello hello)
    {
        var refusal = hello.Version switch
        {
            < SyncWire.Version => SyncRefusal.PhoneTooOld,
            > SyncWire.Version => SyncRefusal.PhoneTooNew,
            _ => _pairing.Authorize(hello.Token, hello.PhoneId),
        };
        return refusal is null ? new SyncWelcome(null, _pairing.PcId, _pcName, _pairing.LastSeq) : new SyncWelcome(refusal, null, null);
    }

    /// <summary>受け口を閉じるときに画面のスレッドを待ち続けて固まらないよう、待つのは途中でやめられるようにする。</summary>
    private async Task<T> RunAsync<T>(Func<T> action, CancellationToken ct)
        where T : notnull =>
        (T)await _run(() => action()).WaitAsync(ct).ConfigureAwait(false);
}
