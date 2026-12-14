using System.Windows;
using System.Windows.Threading;
using BandcampBenrify.Infrastructure;
using BandcampBenrify.Services;
using BandcampBenrify.ViewModels;

namespace BandcampBenrify;

public partial class App : Application
{
    private readonly DataFolderUse _folder = new(AppPaths.DataDir);
    private MainViewModel? _vm;

    internal PhoneSyncService? PhoneSync { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        if (PhoneSyncService.WasStarted() && _folder.HasOthers())
        {
            MessageBox.Show(
                "Benrify はもう開いています。\niPhone と同期しているときは、2 つ同時に開けません (iPhone から届いた変更が、もう片方の古いキューで消えてしまうため)。",
                "Bandcamp Benrify", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        var settings = AppSettings.Load();
        Theme.Apply(Theme.Parse(settings.ThemeColor) ?? Theme.Parse(Theme.DefaultAccent)!.Value, settings.PlayerUsesArtColor);
        _vm = new MainViewModel(settings);

        var window = new MainWindow { DataContext = _vm };
        MainWindow = window;
        window.Show();

        PhoneSync = new PhoneSyncService(_vm, _folder);
        PhoneSync.Restore();

        // コマンドライン引数で URL を渡されたらキューに追加
        foreach (var arg in e.Args.Where(a => a.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
        {
            _ = _vm.AddUrlAsync(arg);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        PhoneSync?.Dispose(); // 終わりかけの画面に反映しないよう、先に受け口を閉じる
        _vm?.Dispose();
        _folder.Dispose(); // キューを保存し終えてから
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.DataDir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(AppPaths.DataDir, "error.log"), $"[{DateTimeOffset.Now:O}] {e.Exception}{Environment.NewLine}");
        }
        catch (System.IO.IOException)
        {
        }

        if (_vm is not null && MainWindow is { IsLoaded: true })
        {
            _vm.StatusText = "予期しないエラー: " + e.Exception.Message;
        }
        else
        {
            MessageBox.Show(e.Exception.ToString(), "Bandcamp Benrify", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        e.Handled = true;
    }
}
