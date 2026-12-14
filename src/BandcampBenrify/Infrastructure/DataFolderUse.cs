using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BandcampBenrify.Infrastructure;

/// <summary>
/// 同じデータのフォルダを、ほかの Benrify も開いているか。
/// 2 つ開いていると、あとから保存した方の古いキューで、iPhone から届いた操作が消えてしまう。
/// </summary>
public sealed class DataFolderUse : IDisposable
{
    private readonly string _name;
    private Mutex? _mark;

    public DataFolderUse(string folder)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).ToUpperInvariant();
        _name = @"Local\BandcampBenrify-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        Mark();
    }

    /// <summary>自分の印を外して付け直す。それでも印が残っていれば、ほかの Benrify が付けている。</summary>
    public bool HasOthers()
    {
        Dispose();
        return !Mark();
    }

    public void Dispose()
    {
        _mark?.Dispose();
        _mark = null;
    }

    /// <summary>印を付ける。自分が最初なら true。落ちたときの印は Windows が外す。</summary>
    private bool Mark()
    {
        try
        {
            _mark = new Mutex(false, _name, out var first);
            return first;
        }
        catch (UnauthorizedAccessException)
        {
            return false; // 管理者として開いた Benrify の印
        }
    }
}