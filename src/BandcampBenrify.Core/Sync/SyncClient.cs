using System.Buffers.Text;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;

namespace BandcampBenrify.Core.Sync;

/// <summary>組にした PC へのつなぎ方。<see cref="SyncLink"/> の中身のうち、つなぐのに要るもの。</summary>
public sealed record SyncPeer(string PcId, IReadOnlyList<string> Hosts, int Port, string Fingerprint, string Token);

public enum SyncFailure
{
    /// <summary>組にした PC が見つからない。操作は送っていない。</summary>
    Unreachable,

    /// <summary>PC が断った。</summary>
    Refused,

    /// <summary>途中で切れた。操作が届いたかどうかは分からない。</summary>
    Broken,
}

public sealed class SyncException(SyncFailure failure, SyncRefusal? refusal = null, Exception? inner = null)
    : Exception(refusal is null ? $"同期できませんでした ({failure})" : $"同期を断られました ({refusal})", inner)
{
    public SyncFailure Failure { get; } = failure;

    public SyncRefusal? Refusal { get; } = refusal;
}

/// <param name="Host">つながった先。次はここから試す。</param>
public sealed record SyncClientResult(SyncResponse Response, string Host);

/// <summary>iPhone 側の 1 回の同期。指紋の合う相手にだけ合言葉を送り、合言葉が通ってから操作を送る。</summary>
public static class SyncClient
{
    private static readonly TimeSpan HostTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(30);

    /// <summary>失敗したら <see cref="SyncException"/>。</summary>
    /// <param name="prepare">
    /// 相手を確かめたあと、送る直前に 1 回呼び、返した操作を送る。渡すのは、PC が反映し終えた最後の番号。
    /// 返した操作は、ここから先は届いたかもしれないものとして扱う。
    /// </param>
    public static Task<SyncClientResult> SyncAsync(
        SyncPeer peer, string phoneId, Func<long, IReadOnlyList<SyncOperation>> prepare, CancellationToken ct) =>
        SyncAsync(peer, phoneId, prepare, ConnectAsync, ct);

    internal static async Task<SyncClientResult> SyncAsync(
        SyncPeer peer,
        string phoneId,
        Func<long, IReadOnlyList<SyncOperation>> prepare,
        Func<string, int, CancellationToken, Task<Stream>> connect,
        CancellationToken ct)
    {
        using var total = CancellationTokenSource.CreateLinkedTokenSource(ct);
        total.CancelAfter(TotalTimeout);

        Exception? last = null;
        foreach (var host in peer.Hosts)
        {
            SslStream ssl;
            try
            {
                ssl = await OpenAsync(peer, host, connect, total.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or IOException or AuthenticationException or OperationCanceledException)
            {
                // 番地が別の機器に変わっていることもあるので、指紋が合わなくても次を試す
                ct.ThrowIfCancellationRequested();
                last = ex;
                continue;
            }

            await using (ssl)
            {
                try
                {
                    var response = await ExchangeAsync(ssl, peer, phoneId, prepare, total.Token).ConfigureAwait(false);
                    return new SyncClientResult(response, host);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or OperationCanceledException)
                {
                    ct.ThrowIfCancellationRequested();
                    throw new SyncException(SyncFailure.Broken, inner: ex);
                }
            }
        }

        throw new SyncException(SyncFailure.Unreachable, inner: last);
    }

    private static async Task<SslStream> OpenAsync(
        SyncPeer peer, string host, Func<string, int, CancellationToken, Task<Stream>> connect, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HostTimeout);

        var expected = Base64Url.DecodeFromChars(peer.Fingerprint);
        var stream = await connect(host, peer.Port, timeout.Token).ConfigureAwait(false);
        var ssl = new SslStream(stream);
        try
        {
            await ssl.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = "benrify-sync",

                    // 自己署名なので、発行元や名前ではなく、QR で受け取った指紋だけで決める
                    RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                        certificate is not null
                        && CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256), expected),
                },
                timeout.Token).ConfigureAwait(false);
            return ssl;
        }
        catch
        {
            await ssl.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<SyncResponse> ExchangeAsync(
        SslStream ssl, SyncPeer peer, string phoneId, Func<long, IReadOnlyList<SyncOperation>> prepare, CancellationToken ct)
    {
        await SyncWire.WriteAsync(ssl, new SyncHello(SyncWire.Version, peer.Token, phoneId), ct).ConfigureAwait(false);
        var welcome = await SyncWire.ReadAsync<SyncWelcome>(ssl, SyncWire.HelloLimit, ct).ConfigureAwait(false);
        ThrowIfRefused(welcome.Refusal);
        if (welcome.PcId != peer.PcId)
        {
            throw new InvalidDataException("組にした PC と違います");
        }

        await SyncWire.WriteAsync(ssl, new SyncRequest([.. prepare(welcome.LastSeq)]), ct).ConfigureAwait(false);
        var response = await SyncWire.ReadAsync<SyncResponse>(ssl, SyncWire.BodyLimit, ct).ConfigureAwait(false);
        ThrowIfRefused(response.Refusal);
        if (response.Snapshot?.PcId != peer.PcId)
        {
            throw new InvalidDataException("組にした PC と違うキューが届きました");
        }

        return response;
    }

    private static void ThrowIfRefused(SyncRefusal? refusal)
    {
        if (refusal is not null)
        {
            throw new SyncException(SyncFailure.Refused, refusal);
        }
    }

    private static async Task<Stream> ConnectAsync(string host, int port, CancellationToken ct)
    {
        // 受け口は IPv4 だけ。IPv6 を先に試して時間を使わないよう、型を決めておく
        var client = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            await client.ConnectAsync(host, port, ct).ConfigureAwait(false);
            return client.GetStream();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
