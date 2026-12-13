namespace BandcampBenrify.Phone.Playback;

/// <summary>
/// 試作品で確かめたいことの記録。アプリが途中で止められても残るよう、1 行ごとにファイルへ書く。
/// </summary>
public sealed class Journal
{
    private const int MaxLines = 2000;
    private readonly string _path;
    private readonly Func<bool> _isBackground;
    private readonly List<string> _lines = [];

    public Journal(string path, Func<bool> isBackground)
    {
        _path = path;
        _isBackground = isBackground;
        if (File.Exists(path))
        {
            _lines.AddRange(File.ReadLines(path).TakeLast(MaxLines));
        }
    }

    public event Action? Changed;

    public string FilePath => _path;

    public IReadOnlyList<string> Lines => _lines;

    /// <summary>画面を閉じたまま次の曲へ進んだ回数。</summary>
    public int BackgroundAdvances => Count("[裏] 次の曲へ");

    public int PageFetched => Count("ページ取得 成功");

    public int PageFailed => Count("ページ取得 失敗");

    public void Add(string message)
    {
        var line = $"{DateTime.Now:MM-dd HH:mm:ss} [{(_isBackground() ? "裏" : "表")}] {message}";
        _lines.Add(line);
        try
        {
            File.AppendAllText(_path, line + Environment.NewLine);
        }
        catch (IOException)
        {
        }

        Changed?.Invoke();
    }

    public void Clear()
    {
        _lines.Clear();
        File.Delete(_path);
        Changed?.Invoke();
    }

    private int Count(string text) => _lines.Count(l => l.Contains(text, StringComparison.Ordinal));
}
