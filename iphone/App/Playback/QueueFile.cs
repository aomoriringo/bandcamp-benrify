using BandcampBenrify.Core;

namespace BandcampBenrify.Phone.Playback;

/// <summary>
/// Windows 版の queues.json を読む。選んだファイルは写しを取って読むだけで、書き換えない。
/// </summary>
public static class QueueFile
{
    public static async Task<QueueLibrary> ImportAsync(Stream source, string storedPath)
    {
        var incoming = storedPath + ".incoming";
        await using (var file = File.Create(incoming))
        {
            await source.CopyToAsync(file);
        }

        try
        {
            // 読めなかったファイルの退避も写しに対して行われる
            var library = Read(incoming) ?? throw new InvalidDataException("Windows 版の queues.json として読めませんでした");
            if (library.Queues.All(q => q.Tracks.Count == 0))
            {
                throw new InvalidDataException("曲の入ったキューがありません (Windows 版の queues.json を選んでください)");
            }

            File.Move(incoming, storedPath, overwrite: true);
            return library;
        }
        finally
        {
            foreach (var leftover in Directory.GetFiles(Path.GetDirectoryName(incoming)!, Path.GetFileName(incoming) + "*"))
            {
                File.Delete(leftover);
            }
        }
    }

    public static QueueLibrary? Read(string path)
    {
        var result = QueueLibraryStore.Load(path, path + ".none", DateTime.Now);
        return result.Error is null ? result.Library : null;
    }
}
