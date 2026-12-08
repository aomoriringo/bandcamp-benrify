using System.Windows;
using System.Windows.Threading;
using BandcampBenrify.Infrastructure;
using BandcampBenrify.ViewModels;

namespace BandcampBenrify;

public partial class App : Application
{
    private MainViewModel? _vm;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        var settings = AppSettings.Load();
        Theme.Apply(Theme.Parse(settings.ThemeColor) ?? Theme.Parse(Theme.DefaultAccent)!.Value, settings.PlayerUsesArtColor);
        _vm = new MainViewModel(settings);

        var window = new MainWindow { DataContext = _vm };
        MainWindow = window;
        window.Show();

        // コマンドライン引数で URL を渡されたらキューに追加
        foreach (var arg in e.Args.Where(a => a.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
        {
            _ = _vm.AddUrlAsync(arg);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _vm?.Dispose();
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
