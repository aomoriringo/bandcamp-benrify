using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using BandcampBenrify.Services;
using QRCoder;

namespace BandcampBenrify;

/// <summary>「iPhone と同期」: 始める、QR を出す、結果を見る、組を解除する。</summary>
public partial class SyncWindow : Window
{
    private readonly PhoneSyncService _sync;

    public SyncWindow(PhoneSyncService sync)
    {
        InitializeComponent();
        _sync = sync;
        _sync.Changed += Refresh;
        Closed += (_, _) => _sync.Changed -= Refresh;
        Refresh();
    }

    private void Refresh()
    {
        ErrorText.Text = _sync.Error ?? "";
        ErrorText.Visibility = VisibleIf(_sync.Error is not null);
        IntroPanel.Visibility = VisibleIf(!_sync.IsEnabled);
        PairPanel.Visibility = VisibleIf(_sync.IsOpen);
        StatePanel.Visibility = VisibleIf(_sync.IsEnabled);
        UnpairButton.Visibility = VisibleIf(_sync.IsEnabled);
        StartButton.Visibility = VisibleIf(!_sync.IsOpen);
        StartButton.Content = _sync.IsEnabled ? "もう一度試す" : "始める";

        if (_sync.CreateLink() is { } link)
        {
            QrImage.Source = DrawQr(link);
        }

        QrNote.Text = _sync.HasPhone
            ? "iPhone がこの PC を見つけられないときは、同じ iPhone の「カメラ」でこの QR を読み直してください。iPhone のキューや操作は消えません。"
            : "iPhone の「カメラ」でこの QR を読み、出てきた案内から Benrify を開いてください。ほかの人には見せないでください。";
        PhoneText.Text = _sync.HasPhone ? "iPhone と組になっています" : "まだ iPhone と組になっていません";

        var results = _sync.LastResults;
        var summary = PhoneSyncService.Summary(results);
        LastSyncText.Text = _sync.LastSyncAt is { } at
            ? $"最後の同期: {at.ToLocalTime():M/d HH:mm}　{(summary.Length > 0 ? summary : "iPhone からの変更はありませんでした")}"
            : "";
        LastSyncText.Visibility = VisibleIf(_sync.LastSyncAt is not null);

        var skipped = results.Where(r => r.IsSkipped).Select(r => $"見送り: {r.Title} — {PhoneSyncService.SkipReason(r)}").ToList();
        SkippedList.ItemsSource = skipped;
        SkippedScroll.Visibility = VisibleIf(skipped.Count > 0);
    }

    private static Visibility VisibleIf(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private static BitmapImage DrawQr(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(qr.GetGraphic(10));
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void Start_Click(object sender, RoutedEventArgs e) => _sync.Start();

    private void Unpair_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(
                this,
                "iPhone との組を解除しますか？\nいまの iPhone はこの PC とつながらなくなります。まだ同期していない iPhone の操作は届きません。\nこの PC のキューとチェックはそのまま残ります。",
                "Bandcamp Benrify", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK)
        {
            _sync.Unpair();
        }
    }
}