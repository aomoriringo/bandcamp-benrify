using System.Buffers.Binary;
using System.Text.Json;

namespace BandcampBenrify.Core.Sync;

/// <summary>やり取りの形。4 バイトの長さ (ビッグエンディアン) と UTF-8 の JSON。</summary>
internal static class SyncWire
{
    /// <summary>やり取りの版。形を変えたら増やす。</summary>
    public const int Version = 1;

    /// <summary>合言葉を確かめるまでに受け取る大きさ。</summary>
    public const int HelloLimit = 4 * 1024;

    public const int BodyLimit = 64 * 1024 * 1024;

    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken ct)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, body.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>大きすぎる、途中で切れた、読めないときは <see cref="InvalidDataException"/>。</summary>
    public static async Task<T> ReadAsync<T>(Stream stream, int limit, CancellationToken ct)
    {
        try
        {
            var header = new byte[4];
            await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadInt32BigEndian(header);
            if (length < 0 || length > limit)
            {
                throw new InvalidDataException("大きさが決まりを超えています");
            }

            var body = new byte[length];
            await stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<T>(body) ?? throw new InvalidDataException("中身がありません");
        }
        catch (Exception ex) when (ex is EndOfStreamException or JsonException)
        {
            throw new InvalidDataException("やり取りの形が正しくありません", ex);
        }
    }
}

/// <summary>iPhone が最初に送る。操作はまだ送らない。</summary>
internal sealed record SyncHello(int Version, string Token, string PhoneId);

/// <summary>断るときは理由だけを返し、PC の ID と名前は教えない。</summary>
/// <param name="LastSeq">反映し終えた操作の最後の番号。iPhone の番号が戻っていないかを確かめるため。</param>
internal sealed record SyncWelcome(SyncRefusal? Refusal, string? PcId, string? PcName, long LastSeq = 0);

internal sealed record SyncRequest(List<SyncOperation> Operations);
