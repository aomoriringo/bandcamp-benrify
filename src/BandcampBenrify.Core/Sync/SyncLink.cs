using System.Buffers.Text;
using System.Globalization;

namespace BandcampBenrify.Core.Sync;

/// <summary>QR に入れる、組にするためのリンク。iPhone の「カメラ」で読むとアプリが開く。</summary>
/// <param name="Hosts">つなぐ先。PC の名前と番地。</param>
/// <param name="Fingerprint">PC の証明書の SHA-256 (Base64Url)。</param>
/// <param name="Token">合言葉 (Base64Url)。</param>
public sealed record SyncLink(string PcId, string PcName, IReadOnlyList<string> Hosts, int Port, string Fingerprint, string Token)
{
    public const string Scheme = "benrify-sync";

    /// <summary>指紋と合言葉の長さ (バイト)。</summary>
    internal const int SecretLength = 32;

    private const string Version = "1";

    public string ToUri()
    {
        var query = new List<string> { "v=" + Version, "id=" + PcId, "name=" + Uri.EscapeDataString(PcName) };
        query.AddRange(Hosts.Select(h => "host=" + Uri.EscapeDataString(h)));
        query.Add("port=" + Port.ToString(CultureInfo.InvariantCulture));
        query.Add("fp=" + Fingerprint);
        query.Add("token=" + Token);
        return $"{Scheme}://pair?{string.Join('&', query)}";
    }

    /// <summary>読めないリンクは null。</summary>
    public static SyncLink? TryParse(string? uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || parsed.Scheme != Scheme || parsed.Host != "pair")
        {
            return null;
        }

        var query = parsed.Query.TrimStart('?').Split('&')
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .ToLookup(p => p[0], p => Uri.UnescapeDataString(p[1]));
        string Value(string key) => query[key].FirstOrDefault() ?? "";

        var hosts = query["host"].Where(h => !string.IsNullOrWhiteSpace(h)).ToList();
        if (Value("v") != Version
            || !Guid.TryParseExact(Value("id"), "N", out _) // iPhone でフォルダの名前に使うので、形を確かめる
            || Value("name") == ""
            || hosts.Count == 0
            || !int.TryParse(Value("port"), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535
            || !IsSecret(Value("fp"))
            || !IsSecret(Value("token")))
        {
            return null;
        }

        return new SyncLink(Value("id"), Value("name"), hosts, port, Value("fp"), Value("token"));
    }

    private static bool IsSecret(string value)
    {
        try
        {
            return Base64Url.DecodeFromChars(value).Length == SecretLength;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
