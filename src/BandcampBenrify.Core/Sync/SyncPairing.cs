using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace BandcampBenrify.Core.Sync;

/// <summary>合言葉と秘密鍵を、その PC のそのユーザーだけが読める形にする (Windows では DPAPI)。</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] data);

    /// <summary>別のユーザーや PC のものなら <see cref="CryptographicException"/>。</summary>
    byte[] Unprotect(byte[] data);
}

/// <summary>
/// Windows 側の組の記録 (sync.json)。どの iPhone と組か、どこまで反映したかを覚える。
/// 無い、壊れている、別の場所に写された、解読できないときは、組にしていないものとして新しく作る。
/// 証明書は「iPhone と同期」を始めるまで作らない。
/// </summary>
public sealed class SyncPairing : IDisposable
{
    private const string CertificatePassword = ""; // 中身は ISecretProtector で守る

    private readonly string _path;
    private readonly ISecretProtector _protector;
    private byte[]? _pfx;
    private byte[] _token;
    private State _state;

    private SyncPairing(string path, ISecretProtector protector, State state, byte[]? pfx, byte[] token)
    {
        _path = path;
        _protector = protector;
        _state = state;
        _pfx = pfx;
        _token = token;
        if (state.Enabled)
        {
            OpenCertificate();
        }
    }

    public string PcId => _state.PcId;

    /// <summary>「iPhone と同期」を始めたか。始めるまで受け口は開かない。</summary>
    public bool IsEnabled => _state.Enabled;

    public bool HasPhone => _state.HasPhone;

    /// <summary>反映し終えた操作の最後の番号。</summary>
    public long LastSeq => _state.LastSeq;

    public DateTimeOffset? LastSyncAt => _state.LastSyncAt;

    /// <summary>前回の結果。返事が届かずに同じ操作がまた来たとき、同じ結果を返すために覚えておく。</summary>
    public IReadOnlyList<SyncResult> LastResults => _state.LastResults;

    /// <summary>受け口の証明書。始めるまでは null。</summary>
    public X509Certificate2? Certificate { get; private set; }

    /// <summary>
    /// 記録を読む。ファイルはあるのに読み取れないときは <see cref="IOException"/> か <see cref="UnauthorizedAccessException"/>
    /// (組にしていないことにすると、PC の ID が変わり、iPhone の未送信の操作が行き先を失うため)。
    /// </summary>
    public static SyncPairing Load(string path, ISecretProtector protector)
    {
        try
        {
            if (File.Exists(path)
                && JsonSerializer.Deserialize<State>(File.ReadAllText(path)) is { PcId.Length: > 0, Certificate: not null, Token: not null, LastResults: not null } state
                && string.Equals(state.Folder, FolderOf(path), StringComparison.OrdinalIgnoreCase))
            {
                return new SyncPairing(
                    path,
                    protector,
                    state,
                    protector.Unprotect(Convert.FromBase64String(state.Certificate)),
                    protector.Unprotect(Convert.FromBase64String(state.Token)));
            }
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException)
        {
            // 読めない記録は使わない。組にし直せば済む
        }

        return new SyncPairing(
            path,
            protector,
            new State { Folder = FolderOf(path), PcId = Guid.NewGuid().ToString("N") },
            null,
            NewToken());
    }

    public void Enable()
    {
        _pfx ??= CreateCertificate();
        OpenCertificate();
        Save(_state with { Enabled = true }, _token);
    }

    /// <summary>
    /// 合言葉を作り直し、前の iPhone がつながらないようにする。
    /// 同じ iPhone と組にし直したときに操作を二重に反映しないよう、最後の番号は残す。
    /// </summary>
    public void Unpair()
    {
        if (_pfx is not null)
        {
            Save(_state with { Enabled = false, HasPhone = false }, NewToken());
        }
    }

    /// <summary><see cref="Enable"/> のあとで呼ぶ。</summary>
    public SyncLink CreateLink(string pcName, IReadOnlyList<string> hosts, int port)
    {
        var certificate = Certificate ?? throw new InvalidOperationException("まだ始めていません");

        // 証明書の SHA-256。iPhone はこれで相手を確かめる
        var fingerprint = certificate.GetCertHash(HashAlgorithmName.SHA256);
        return new(PcId, pcName, hosts, port, Base64Url.EncodeToString(fingerprint), Base64Url.EncodeToString(_token));
    }

    /// <summary>Windows では、証明書を開いているあいだ秘密鍵のファイルができる。閉じないと、起動のたびに残る。</summary>
    public void Dispose()
    {
        Certificate?.Dispose();
        Certificate = null;
    }

    /// <summary>合言葉と iPhone の両方が合えば null。合言葉の合う最初の iPhone を覚える (保存は <see cref="Commit"/> で)。</summary>
    public SyncRefusal? Authorize(string token, string phoneId)
    {
        if (!IsEnabled || !CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(token),
            Encoding.UTF8.GetBytes(Base64Url.EncodeToString(_token))))
        {
            return SyncRefusal.WrongToken;
        }

        if (HasPhone)
        {
            return phoneId == _state.PhoneId ? null : SyncRefusal.OtherPhone;
        }

        _state = phoneId == _state.PhoneId
            ? _state with { HasPhone = true }
            : _state with { HasPhone = true, PhoneId = phoneId, LastSeq = 0, LastSyncAt = null, LastResults = [] };
        return null;
    }

    /// <summary>反映し終えたことを保存する。失敗したら例外を投げ、前の状態のままにする。</summary>
    public void Commit(long lastSeq, IReadOnlyList<SyncResult> results, DateTimeOffset now) =>
        Save(_state with { LastSeq = lastSeq, LastResults = [.. results], LastSyncAt = now }, _token);

    private void OpenCertificate() => Certificate ??= X509CertificateLoader.LoadPkcs12(_pfx!, CertificatePassword);

    private void Save(State state, byte[] token)
    {
        state = state with
        {
            Certificate = Convert.ToBase64String(_protector.Protect(_pfx!)),
            Token = Convert.ToBase64String(_protector.Protect(token)),
        };
        SafeFile.WriteAllTextAtomic(_path, JsonSerializer.Serialize(state));
        _state = state;
        _token = token;
    }

    private static string FolderOf(string path) => Path.GetDirectoryName(Path.GetFullPath(path))!;

    private static byte[] NewToken() => RandomNumberGenerator.GetBytes(SyncLink.SecretLength);

    private static byte[] CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Benrify Sync", key, HashAlgorithmName.SHA256);
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(20));
        return certificate.Export(X509ContentType.Pkcs12, CertificatePassword);
    }

    private sealed record State
    {
        /// <summary>この記録を作ったフォルダ。データごと別の場所に写されたとき、同じ組が 2 つできないようにする。</summary>
        public string Folder { get; init; } = "";

        public string PcId { get; init; } = "";

        public bool Enabled { get; init; }

        public string? Certificate { get; init; }

        public string? Token { get; init; }

        public bool HasPhone { get; init; }

        public string? PhoneId { get; init; }

        public long LastSeq { get; init; }

        public DateTimeOffset? LastSyncAt { get; init; }

        public List<SyncResult> LastResults { get; init; } = [];
    }
}
