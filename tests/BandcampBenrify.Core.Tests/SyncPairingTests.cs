using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BandcampBenrify.Core.Sync;

namespace BandcampBenrify.Core.Tests;

/// <summary>DPAPI の代わり。元の値がそのままファイルに出ないことだけを真似る。</summary>
internal sealed class FakeProtector : ISecretProtector
{
    public bool Fails { get; set; }

    public byte[] Protect(byte[] data) => [.. data.Select(b => (byte)(b ^ 0x5A))];

    public byte[] Unprotect(byte[] data) => Fails ? throw new CryptographicException("別のユーザー") : Protect(data);
}

public sealed class SyncPairingTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(9));

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "benrify-pairing-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_dir, "sync.json");

    private SyncPairing Open() => SyncPairing.Load(FilePath, new FakeProtector());

    private SyncPairing OpenEnabled()
    {
        var pairing = Open();
        pairing.Enable();
        return pairing;
    }

    private static SyncLink Link(SyncPairing pairing) => pairing.CreateLink("PC", ["192.168.1.5"], 47824);

    [Fact]
    public void NotEnabled_WritesNothing()
    {
        var pairing = Open();

        Assert.False(pairing.IsEnabled);
        Assert.False(pairing.HasPhone);
        Assert.False(File.Exists(FilePath));
        Assert.Null(pairing.Certificate); // 同期を使わない人の PC では、証明書も鍵も作らない
        Assert.Equal(SyncRefusal.WrongToken, pairing.Authorize("", "P1")); // 始めるまでは誰にも応じない
        pairing.Unpair();
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Unpaired_KeepsCertificateButDoesNotOpenIt()
    {
        var pairing = OpenEnabled();
        var link = Link(pairing);
        pairing.Unpair();

        var reloaded = Open();

        Assert.Null(reloaded.Certificate);
        Assert.Equal(SyncRefusal.WrongToken, reloaded.Authorize(link.Token, "P1"));
        reloaded.Enable();
        Assert.Equal(link.Fingerprint, Link(reloaded).Fingerprint);
    }

    [Fact]
    public void CannotReadFile_Throws()
    {
        var original = OpenEnabled();

        // 一時的に読めないだけで新しい PC の ID にすると、iPhone の未送信の操作が行き先を失う
        using (File.Open(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<IOException>(Open);
        }

        Assert.Equal(original.PcId, Open().PcId);
    }

    /// <summary>Windows では、証明書を開くと秘密鍵のファイルができる。起動のたびに残ると溜まっていく。</summary>
    [Fact]
    public void Dispose_RemovesPrivateKeyFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Crypto", "Keys");
        var pairing = OpenEnabled();
        string file;
        using (var key = (ECDsaCng)pairing.Certificate!.GetECDsaPrivateKey()!)
        {
            file = Path.Combine(folder, key.Key.UniqueName!);
        }

        Assert.True(File.Exists(file));
        pairing.Dispose();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Reload_KeepsIdTokenAndFingerprint()
    {
        var link = Link(OpenEnabled());

        var reloaded = Open();

        Assert.True(reloaded.IsEnabled);
        Assert.True(reloaded.Certificate!.HasPrivateKey);
        Assert.Equal(link.ToUri(), Link(reloaded).ToUri());
    }

    [Fact]
    public void CopiedToAnotherFolder_IsNotPaired()
    {
        var original = OpenEnabled();
        var copy = Path.Combine(_dir, "copy", "sync.json");
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(FilePath, copy);

        var opened = SyncPairing.Load(copy, new FakeProtector());

        Assert.False(opened.IsEnabled);
        Assert.NotEqual(original.PcId, opened.PcId);
        opened.Enable();
        Assert.NotEqual(Link(original).Token, Link(opened).Token);
    }

    [Fact]
    public void CannotUnprotect_IsNotPaired()
    {
        var original = OpenEnabled();

        var opened = SyncPairing.Load(FilePath, new FakeProtector { Fails = true });

        Assert.False(opened.IsEnabled);
        Assert.NotEqual(original.PcId, opened.PcId);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("{}")]
    public void BrokenFile_IsNotPaired(string contents)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, contents);

        Assert.False(Open().IsEnabled);
    }

    [Fact]
    public void File_DoesNotContainPlainToken()
    {
        var token = Link(OpenEnabled()).Token;

        var file = File.ReadAllText(FilePath);

        Assert.DoesNotContain(token, file);
        Assert.DoesNotContain(Convert.ToBase64String(Base64Url.DecodeFromChars(token)), file);
    }

    [Fact]
    public void Authorize_RemembersFirstPhone()
    {
        var pairing = OpenEnabled();
        var token = Link(pairing).Token;

        Assert.Equal(SyncRefusal.WrongToken, pairing.Authorize("違う", "P1"));
        Assert.False(pairing.HasPhone);
        Assert.Null(pairing.Authorize(token, "P1"));
        Assert.True(pairing.HasPhone);
        Assert.Null(pairing.Authorize(token, "P1"));
        Assert.Equal(SyncRefusal.OtherPhone, pairing.Authorize(token, "P2"));
        Assert.Equal(SyncRefusal.WrongToken, pairing.Authorize("違う", "P1"));
    }

    [Fact]
    public void Commit_PersistsPhoneSeqAndResults()
    {
        var pairing = OpenEnabled();
        pairing.Authorize(Link(pairing).Token, "P1");
        var result = new SyncResult(5, SyncKind.Move, "Song", SyncOutcome.TrackMissing);

        pairing.Commit(5, [result], Now);

        var reloaded = Open();
        Assert.True(reloaded.HasPhone);
        Assert.Equal(5, reloaded.LastSeq);
        Assert.Equal(Now, reloaded.LastSyncAt);
        Assert.Equal([result], reloaded.LastResults);
        Assert.Equal(SyncRefusal.OtherPhone, reloaded.Authorize(Link(reloaded).Token, "P2"));
    }

    [Fact]
    public void Commit_SaveFails_KeepsPreviousState()
    {
        var pairing = OpenEnabled();
        pairing.Authorize(Link(pairing).Token, "P1");
        pairing.Commit(5, [], Now);
        Directory.CreateDirectory(FilePath + ".tmp");

        Assert.ThrowsAny<Exception>(() => pairing.Commit(6, [new SyncResult(6, SyncKind.Check, "Song", SyncOutcome.Applied)], Now.AddDays(1)));

        Assert.Equal(5, pairing.LastSeq);
        Assert.Empty(pairing.LastResults);
        Assert.Equal(Now, pairing.LastSyncAt);
    }

    [Theory]
    [InlineData("P1", 5)] // 同じ iPhone の番号は増え続けるので、続きから
    [InlineData("P2", 0)] // 別の iPhone の番号は 1 から始まる
    public void Unpair_InvalidatesTokenButKeepsLastSeq(string phoneId, long expectedSeq)
    {
        var pairing = OpenEnabled();
        var oldToken = Link(pairing).Token;
        pairing.Authorize(oldToken, "P1");
        pairing.Commit(5, [new SyncResult(5, SyncKind.Check, "Song", SyncOutcome.Applied)], Now);

        pairing.Unpair();

        Assert.False(pairing.IsEnabled);
        Assert.False(pairing.HasPhone);
        Assert.False(Open().IsEnabled);

        pairing = Open();
        pairing.Enable();
        Assert.Equal(SyncRefusal.WrongToken, pairing.Authorize(oldToken, "P1"));
        Assert.Null(pairing.Authorize(Link(pairing).Token, phoneId));
        Assert.Equal(expectedSeq, pairing.LastSeq);
        Assert.Equal(expectedSeq == 0 ? 0 : 1, pairing.LastResults.Count);
    }

    [Fact]
    public void Link_RoundTrips()
    {
        var link = OpenEnabled().CreateLink("居間の PC&1", ["TEST-PC.local", "192.168.1.5"], 47824);

        var uri = link.ToUri();
        var parsed = SyncLink.TryParse(uri);

        Assert.StartsWith("benrify-sync://pair?v=1&", uri);
        Assert.NotNull(parsed);
        Assert.Equal(link.PcId, parsed.PcId);
        Assert.Equal("居間の PC&1", parsed.PcName);
        Assert.Equal(link.Hosts, parsed.Hosts);
        Assert.Equal(47824, parsed.Port);
        Assert.Equal(link.Fingerprint, parsed.Fingerprint);
        Assert.Equal(link.Token, parsed.Token);
    }

    [Fact]
    public void Link_RejectsBrokenOnes()
    {
        var link = Link(OpenEnabled());
        var uri = link.ToUri();
        var shortToken = Base64Url.EncodeToString(new byte[31]);

        Assert.Null(SyncLink.TryParse(null));
        Assert.Null(SyncLink.TryParse(""));
        Assert.Null(SyncLink.TryParse("https://example.com"));
        Assert.Null(SyncLink.TryParse(uri.Replace("benrify-sync://", "https://")));
        Assert.Null(SyncLink.TryParse(uri.Replace("v=1&", "v=2&")));
        Assert.Null(SyncLink.TryParse(uri.Replace("v=1&", "")));
        Assert.Null(SyncLink.TryParse(uri.Replace(link.Token, shortToken)));
        Assert.Null(SyncLink.TryParse(uri.Replace(link.Fingerprint, shortToken)));
        Assert.Null(SyncLink.TryParse(uri.Replace(link.Token, "***")));
        Assert.Null(SyncLink.TryParse(uri.Replace("=192.168.1.5", "=")));
        Assert.Null(SyncLink.TryParse(uri.Replace("47824", "0")));
        Assert.Null(SyncLink.TryParse(uri.Replace(link.PcId, "../../x"))); // iPhone でフォルダの名前に使う
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }
}
