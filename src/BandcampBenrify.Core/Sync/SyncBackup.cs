using System.Globalization;

namespace BandcampBenrify.Core.Sync;

/// <summary>同期で反映する前の、キューとチェックのファイルの写し。</summary>
public static class SyncBackup
{
    private const string NameFormat = "yyyyMMdd-HHmmss";

    /// <summary>「日時」のフォルダに写しを作り、新しい <paramref name="keep"/> 回分だけ残す。無いファイルは飛ばす。</summary>
    public static void Create(string folder, IEnumerable<string> files, DateTime now, int keep = 10)
    {
        var name = now.ToString(NameFormat, CultureInfo.InvariantCulture);
        var target = Path.Combine(folder, name);
        for (var n = 2; Directory.Exists(target); n++)
        {
            target = Path.Combine(folder, $"{name}-{n}");
        }

        Directory.CreateDirectory(target);
        foreach (var file in files.Where(File.Exists))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        // 自分で作った名前のフォルダだけを片付ける
        foreach (var old in Directory.GetDirectories(folder)
            .Where(IsBackup)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Skip(keep))
        {
            try
            {
                Directory.Delete(old, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // ほかのアプリが開いているなど。新しい写しはできているので、次の同期で片付ければよい
            }
        }
    }

    private static bool IsBackup(string path)
    {
        var name = Path.GetFileName(path);
        return name.Length >= NameFormat.Length
            && DateTime.TryParseExact(name[..NameFormat.Length], NameFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }
}
