using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using BandcampBenrify.Core.Sync;

namespace BandcampBenrify.Core.Tests;

public sealed class SyncConnectionTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "benrify-connection-" + Guid.NewGuid().ToString("N"));
    private readonly List<SyncServer> _servers = [];

    private sealed record Pc(SyncPairing Pairing, FakeDesk Desk, SyncServer Server)
    {
        public SyncPeer Peer(params string[] hosts)
        {
            var link = Pairing.CreateLink("テスト PC", hosts.Length > 0 ? hosts : ["127.0.0.1"], Server.Port);
            return new SyncPeer(link.PcId, link.Hosts, link.Port, link.Fingerprint, link.Token);
        }
    }

    private Pc StartPc(TimeSpan? helloTimeout = null)
    {
        var pairing = SyncPairing.Load(Path.Combine(_dir, Guid.NewGuid().ToString("N"), "sync.json"), new FakeProtector());
        pairing.Enable();
        var desk = new FakeDesk();
        var server = new SyncServer(
            pairing, new SyncHost(pairing, desk, TimeProvider.System), "テスト PC", f => Task.FromResult(f()), port: 0, IPAddress.Loopback);
        if (helloTimeout is { } timeout)
        {
            server.HelloTimeout = timeout;
        }

        server.Start();
        _servers.Add(server);
        return new Pc(pairing, desk, server);
    }

    private static SyncOperation Move(long seq, long trackId) =>
        new(seq, SyncKind.Move, SyncTrack.From(FakeDesk.Track(trackId)), DateTimeOffset.Now, "A", "B");

    private static Task<SyncClientResult> SyncAsync(SyncPeer peer, SyncOperation[]? operations = null, Action? beforeSend = null, string phoneId = "P1") =>
        SyncClient.SyncAsync(
            peer,
            phoneId,
            _ =>
            {
                beforeSend?.Invoke();
                return operations ?? [];
            },
            CancellationToken.None);

    private static async Task<SyncException> FailAsync(Task task) => await Assert.ThrowsAsync<SyncException>(() => task);

    private static async Task<Stream> ConnectAsync(int port)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        return client.GetStream();
    }

    /// <summary>決まりどおりでない相手のふりをするための、指紋を確かめない接続。</summary>
    private static async Task<SslStream> ConnectTlsAsync(int port)
    {
        var ssl = new SslStream(await ConnectAsync(port), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("test");
        return ssl;
    }

    [Fact]
    public async Task Sync_RoundTripsOperationsAndSnapshot()
    {
        var pc = StartPc();
        var sent = 0;
        SyncResponse? notified = null;
        pc.Server.Synced += r => notified = r;

        var result = await SyncAsync(pc.Peer(), [Move(1, 1)], () => sent++);

        Assert.Equal("127.0.0.1", result.Host);
        Assert.Equal(SyncOutcome.Applied, Assert.Single(result.Response.Results).Outcome);
        Assert.Equal(pc.Pairing.PcId, result.Response.Snapshot!.PcId);
        Assert.Equal([2L, 3L, 1L], result.Response.Snapshot.Library.Queues[1].Tracks.Select(t => t.TrackId));
        Assert.Equal(1, sent);
        Assert.NotNull(notified);
    }

    [Fact]
    public async Task Prepare_ReceivesLastSeqOfPc()
    {
        var pc = StartPc();
        var seen = new List<long>();

        for (var i = 0; i < 2; i++)
        {
            await SyncClient.SyncAsync(pc.Peer(), "P1", last => { seen.Add(last); return [Move(7, 1)]; }, CancellationToken.None);
        }

        Assert.Equal([0L, 7L], seen);
    }

    [Fact]
    public async Task WrongFingerprint_NeverSendsToken()
    {
        var mine = StartPc();
        var other = StartPc();
        var sent = 0;

        var ex = await FailAsync(SyncAsync(mine.Peer() with { Port = other.Server.Port }, [Move(1, 1)], () => sent++));

        Assert.Equal(SyncFailure.Unreachable, ex.Failure);
        Assert.Equal(0, sent);
        Assert.False(other.Pairing.HasPhone);
    }

    [Fact]
    public async Task TriesNextHost_WhenFirstIsAnotherDevice()
    {
        var mine = StartPc();
        var other = StartPc();

        // Mac では 127.0.0.2 を使えないので、名前ごとに別の受け口へつなぐ
        var result = await SyncClient.SyncAsync(
            mine.Peer("今は別の機器", "PC.local"),
            "P1",
            _ => [Move(1, 1)],
            (host, _, _) => ConnectAsync(host == "PC.local" ? mine.Server.Port : other.Server.Port),
            CancellationToken.None);

        Assert.Equal("PC.local", result.Host);
        Assert.False(other.Pairing.HasPhone);
    }

    [Fact]
    public async Task NothingListening_IsUnreachable()
    {
        var pc = StartPc();
        var peer = pc.Peer();
        await pc.Server.DisposeAsync();

        Assert.Equal(SyncFailure.Unreachable, (await FailAsync(SyncAsync(peer))).Failure);
    }

    [Fact]
    public async Task WrongToken_IsRefused()
    {
        var pc = StartPc();
        var oldToken = StartPc().Peer().Token;

        var ex = await FailAsync(SyncAsync(pc.Peer() with { Token = oldToken }));
        Assert.Equal(SyncFailure.Refused, ex.Failure);
        Assert.Equal(SyncRefusal.WrongToken, ex.Refusal);

        await using var ssl = await ConnectTlsAsync(pc.Server.Port);
        await SyncWire.WriteAsync(ssl, new SyncHello(SyncWire.Version, oldToken, "P1"), CancellationToken.None);
        var welcome = await SyncWire.ReadAsync<SyncWelcome>(ssl, SyncWire.HelloLimit, CancellationToken.None);
        Assert.Null(welcome.PcName); // 組でない相手に PC の名前を教えない
        Assert.Null(welcome.PcId);
    }

    [Fact]
    public async Task OtherPhone_IsRefused()
    {
        var pc = StartPc();
        await SyncAsync(pc.Peer());
        var sent = 0;

        var ex = await FailAsync(SyncAsync(pc.Peer(), [Move(1, 1)], () => sent++, phoneId: "P2"));

        Assert.Equal(SyncFailure.Refused, ex.Failure);
        Assert.Equal(SyncRefusal.OtherPhone, ex.Refusal);
        Assert.Equal(0, sent);
        Assert.Empty(pc.Desk.Calls);
    }

    [Fact]
    public async Task HostRefuses_IsRefusedWithReason()
    {
        var pc = StartPc();
        pc.Desk.Unavailable = SyncRefusal.Busy;

        var ex = await FailAsync(SyncAsync(pc.Peer(), [Move(1, 1)]));

        Assert.Equal(SyncFailure.Refused, ex.Failure);
        Assert.Equal(SyncRefusal.Busy, ex.Refusal);
    }

    [Theory]
    [InlineData(0, SyncRefusal.PhoneTooOld)]
    [InlineData(2, SyncRefusal.PhoneTooNew)]
    public async Task VersionMismatch_SaysWhichIsOld(int version, SyncRefusal expected)
    {
        var pc = StartPc();
        await using var ssl = await ConnectTlsAsync(pc.Server.Port);

        await SyncWire.WriteAsync(ssl, new SyncHello(version, pc.Peer().Token, "P1"), CancellationToken.None);

        Assert.Equal(expected, (await SyncWire.ReadAsync<SyncWelcome>(ssl, SyncWire.HelloLimit, CancellationToken.None)).Refusal);
        Assert.False(pc.Pairing.HasPhone);
    }

    [Fact]
    public async Task ReplyLost_OperationIsAppliedOnce()
    {
        var pc = StartPc();
        pc.Server.DropNextReply = true;

        Assert.Equal(SyncFailure.Broken, (await FailAsync(SyncAsync(pc.Peer(), [Move(1, 1), Move(2, 9)]))).Failure);
        var result = await SyncAsync(pc.Peer(), [Move(1, 1), Move(2, 9)]);

        Assert.Equal([SyncOutcome.Applied, SyncOutcome.TrackMissing], result.Response.Results.Select(r => r.Outcome));
        Assert.Single(pc.Desk.Calls, "Move");
        Assert.Equal([2L, 3L, 1L], pc.Desk.Ids("B"));
    }

    [Fact]
    public async Task BadFrames_DoNotStopServer()
    {
        var pc = StartPc();
        byte[][] frames =
        [
            [0x7F, 0xFF, 0xFF, 0xFF],       // 異常に長い
            [0xFF, 0xFF, 0xFF, 0xFF],       // 負の長さに見える
            [0, 0, 0, 10],                  // 長さだけで切れる
            [0, 0, 0, 3, (byte)'a', (byte)'b', (byte)'c'],
            [0, 0, 0, 4, (byte)'n', (byte)'u', (byte)'l', (byte)'l'],
            [0, 0, 0, 2, (byte)'{', (byte)'}'],
        ];

        foreach (var frame in frames)
        {
            await using (var ssl = await ConnectTlsAsync(pc.Server.Port))
            {
                await ssl.WriteAsync(frame);
                await ssl.FlushAsync();
            }

            Assert.NotNull((await SyncAsync(pc.Peer())).Response.Snapshot);
        }
    }

    [Fact]
    public async Task NotTls_DoesNotStopServer()
    {
        var pc = StartPc();
        await using (var plain = await ConnectAsync(pc.Server.Port))
        {
            await plain.WriteAsync("GET / HTTP/1.1\r\n\r\n"u8.ToArray());
        }

        Assert.NotNull((await SyncAsync(pc.Peer())).Response.Snapshot);
    }

    [Fact]
    public async Task SilentClient_IsDroppedAfterTimeout()
    {
        Assert.Equal(TimeSpan.FromSeconds(5), StartPc().Server.HelloTimeout);
        var pc = StartPc(helloTimeout: TimeSpan.FromMilliseconds(200));
        await using var silent = await ConnectAsync(pc.Server.Port);
        await using var silentAfterTls = new SslStream(await ConnectAsync(pc.Server.Port), false, (_, _, _, _) => true);
        var handshake = silentAfterTls.AuthenticateAsClientAsync("test");

        Assert.NotNull((await SyncAsync(pc.Peer())).Response.Snapshot);
        await handshake;
    }

    [Fact]
    public async Task WrongPcId_IsBroken()
    {
        var pc = StartPc();
        var sent = 0;

        var ex = await FailAsync(SyncAsync(pc.Peer() with { PcId = Guid.NewGuid().ToString("N") }, [Move(1, 1)], () => sent++));

        Assert.Equal(SyncFailure.Broken, ex.Failure);
        Assert.Equal(0, sent); // 別の PC のための操作を渡さない
        Assert.Empty(pc.Desk.Calls);
    }

    [Fact]
    public async Task Cancel_IsNotReportedAsFailure()
    {
        var pc = StartPc();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SyncClient.SyncAsync(pc.Peer(), "P1", _ => [], cts.Token));
    }

    [Fact]
    public void Start_PortInUse_Throws()
    {
        var pc = StartPc();
        var second = new SyncServer(
            pc.Pairing, new SyncHost(pc.Pairing, pc.Desk, TimeProvider.System), "PC", f => Task.FromResult(f()), pc.Server.Port, IPAddress.Loopback);

        Assert.Equal(SocketError.AddressAlreadyInUse, Assert.Throws<SocketException>(second.Start).SocketErrorCode);
    }

    [Theory]
    [InlineData("192.168.1.5", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("169.254.3.4", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("::ffff:10.0.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("172.15.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("2001:db8::1", false)]
    public void IsPrivate(string address, bool expected) => Assert.Equal(expected, SyncNetwork.IsPrivate(IPAddress.Parse(address)));

    [Fact]
    public void LocalHosts_HasNameAndPrivateAddresses()
    {
        var hosts = SyncNetwork.LocalHosts();

        Assert.EndsWith(".local", hosts[0]);
        Assert.DoesNotContain(".local.local", hosts[0]);
        Assert.All(hosts.Skip(1), h => Assert.True(SyncNetwork.IsPrivate(IPAddress.Parse(h))));
        Assert.DoesNotContain("127.0.0.1", hosts);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var server in _servers)
        {
            await server.DisposeAsync();
        }

        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
