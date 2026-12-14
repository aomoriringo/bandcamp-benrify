using System.Text.Json;
using BandcampBenrify.Core;
using BandcampBenrify.Core.Sync;

namespace BandcampBenrify.Phone.Sync;

/// <summary>合言葉を置く所 (iPhone ではキーチェーン)。</summary>
public interface ISecretStore
{
    Task<string?> GetAsync(string key);

    Task SetAsync(string key, string value);

    void Remove(string key);
}

/// <summary>1 回の同期の結果。</summary>
/// <param name="Checks">反映されたチェックの操作の数 (もう済んでいたものを含む)。</param>
/// <param name="Skipped">Windows 側でキューや曲が無くなっていて、反映されなかったもの。</param>
public sealed record SyncReport(DateTimeOffset At, int Checks, int Moves, IReadOnlyList<SyncResult> Skipped);

/// <summary>組の記録。合言葉は入れない。</summary>
internal sealed record PhonePairing
{
    /// <summary>この iPhone の ID。PC は最初に来たものを覚える。</summary>
    public string PhoneId { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>次の操作の番号。PC を替えても戻さない (戻すと、元の PC に「反映済み」と見なされて消える)。</summary>
    public long NextSeq { get; init; } = 1;

    /// <summary>組にした PC。無ければ null。</summary>
    public PairedPc? Pc { get; init; }
}

internal sealed record PairedPc(string Id, string Name, List<string> Hosts, int Port, string Fingerprint)
{
    /// <summary>最後につながった先。</summary>
    public string? LastHost { get; init; }

    public SyncReport? LastReport { get; init; }
}

/// <param name="Attempted">一度でも送ろうとした。届いたかもしれないので、取り消すときも消さずに逆の操作を足す。</param>
internal sealed record PendingOperation(SyncOperation Operation, bool Attempted = false);

/// <summary>
/// iPhone の同期のファイル。写しと溜めた操作は PC の ID ごとのフォルダに置き、別の PC のものと重ならないようにする。
/// </summary>
internal sealed class SyncStore(string dir)
{
    private string PairingFile => Path.Combine(dir, "pairing.json");

    private string SnapshotFile(string pcId) => Path.Combine(dir, pcId, "snapshot.json");

    private string OperationsFile(string pcId) => Path.Combine(dir, pcId, "operations.json");

    public PhonePairing LoadPairing() => Load<PhonePairing>(PairingFile) ?? new PhonePairing();

    public SyncSnapshot? LoadSnapshot(string pcId) =>
        Load<SyncSnapshot>(SnapshotFile(pcId)) is { Library: not null, CheckedIds: not null } s && s.PcId == pcId ? s : null;

    public List<PendingOperation> LoadOperations(string pcId) => Load<List<PendingOperation>>(OperationsFile(pcId)) ?? [];

    public void Save(PhonePairing pairing) => Write(PairingFile, pairing);

    public void Save(SyncSnapshot snapshot) => Write(SnapshotFile(snapshot.PcId), snapshot);

    public void Save(string pcId, List<PendingOperation> operations) => Write(OperationsFile(pcId), operations);

    /// <summary>組でなくなった PC のデータを消す。</summary>
    public void RemoveOthers(string pcId)
    {
        foreach (var other in Directory.GetDirectories(dir).Where(d => Path.GetFileName(d) != pcId))
        {
            Directory.Delete(other, recursive: true);
        }
    }

    private static T? Load<T>(string path)
        where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path));
        }
        catch (JsonException)
        {
            SafeFile.MoveAside(path, DateTime.Now); // 上書きして失わないように残しておく
            return null;
        }
    }

    private static void Write<T>(string path, T value) => SafeFile.WriteAllTextAtomic(path, JsonSerializer.Serialize(value));
}
