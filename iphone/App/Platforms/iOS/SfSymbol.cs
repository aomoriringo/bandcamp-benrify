using CoreGraphics;
using Microsoft.Maui.Platform;
using UIKit;

namespace BandcampBenrify.Phone;

/// <summary>iOS に入っているアイコン (SF Symbols) を、色を付けた画像にする。アイコンのファイルは持たない。</summary>
internal static class SfSymbol
{
    private static readonly Dictionary<string, byte[]> Cache = [];

    public static ImageSource? Image(string name, Color color, double size) =>
        Png(name, color, size) is { } png ? ImageSource.FromStream(() => new MemoryStream(png)) : null;

    /// <summary>
    /// 上のバーのボタン用。バーは画像をそのままの大きさで出すので、3 倍の細かさの画像を「@3x」の名前でファイルに置き、
    /// iOS に 3 倍の画像として読ませる (そうしないと 3 倍の大きさで出る)。
    /// </summary>
    public static ImageSource? BarImage(string name, Color color, double size)
    {
        if (Png(name, color, size) is not { } png)
        {
            return null;
        }

        var dir = Path.Combine(FileSystem.CacheDirectory, "symbols");
        Directory.CreateDirectory(dir);
        var file = $"{name}-{color.ToArgbHex().TrimStart('#')}-{size}";
        File.WriteAllBytes(Path.Combine(dir, $"{file}@3x.png"), png);
        File.WriteAllBytes(Path.Combine(dir, $"{file}.png"), png); // 名前の確かめ用。iOS は @3x の方を読む
        return ImageSource.FromFile(Path.Combine(dir, $"{file}.png"));
    }

    private static byte[]? Png(string name, Color color, double size)
    {
        var key = $"{name}|{color.ToArgbHex()}|{size}";
        if (!Cache.TryGetValue(key, out var png))
        {
            var config = UIImageSymbolConfiguration.Create((nfloat)size, UIImageSymbolWeight.Semibold);
            if (UIImage.GetSystemImage(name, config)?.ApplyTintColor(color.ToPlatform(), UIImageRenderingMode.AlwaysOriginal) is not { } symbol)
            {
                return null;
            }

            // 画面の 3 倍の細かさで描いておく (ImageButton が大きさに合わせて縮める)
            var renderer = new UIGraphicsImageRenderer(symbol.Size, new UIGraphicsImageRendererFormat { Scale = 3 });
            var drawn = renderer.CreateImage(_ => symbol.Draw(CGPoint.Empty));
            png = Cache[key] = drawn.AsPNG()!.ToArray();
        }

        return png;
    }
}
