namespace BandcampBenrify.Phone;

/// <summary>ボタンのアイコン。iOS では SF Symbols を使う (ほかでは出さない)。</summary>
internal static class Icons
{
    /// <summary>オンになっているボタンの色。</summary>
    public static readonly Color On = Color.FromArgb("#5CC8F5");

    public static readonly Color Off = Colors.White;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageButton, string> Shown = [];

    /// <summary>形か色が変わったときだけ入れ直す (毎回入れ直すと、読み込み直してちらつくことがある)。</summary>
    public static void Set(ImageButton button, string symbol, Color color, double size)
    {
        var key = $"{symbol}|{color.ToArgbHex()}|{size}";
        if (Shown.TryGetValue(button, out var shown) && shown == key)
        {
            return;
        }

        Shown.AddOrUpdate(button, key);
        button.Source = Get(symbol, color, size);
    }

    /// <summary>上のバーのボタン用のアイコン。</summary>
    public static ImageSource? Bar(string symbol, Color color, double size) =>
#if IOS
        SfSymbol.BarImage(symbol, color, size);
#else
        null;
#endif

    public static ImageSource? Get(string symbol, Color color, double size) =>
#if IOS
        SfSymbol.Image(symbol, color, size);
#else
        null;
#endif
}
