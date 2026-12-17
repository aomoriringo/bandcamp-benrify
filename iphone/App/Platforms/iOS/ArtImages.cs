using CoreImage;
using Foundation;
using UIKit;

namespace BandcampBenrify.Phone;

/// <summary>ジャケットから、再生中の画面の背景 (ぼかしたもの) を作る。</summary>
internal static class ArtImages
{
    /// <summary>ぼかした画像 (JPEG)。読めない画像なら null。重いので UI スレッドの外で呼ぶ。</summary>
    public static byte[]? Blurred(byte[] image)
    {
        using var input = CIImage.FromData(NSData.FromArray(image));
        if (input is null)
        {
            return null;
        }

        // 端まで伸ばしてからぼかし、元の大きさで切り取る (縁が透けて暗くならないように)
        using var blur = new CIGaussianBlur { InputImage = input.CreateByClampingToExtent(), Radius = 40 };
        using var output = blur.OutputImage?.ImageByCroppingToRect(input.Extent);
        if (output is null)
        {
            return null;
        }

        using var context = CIContext.Create();
        using var cg = context.CreateCGImage(output, output.Extent);
        if (cg is null)
        {
            return null;
        }

        return new UIImage(cg).AsJPEG(0.8f)?.ToArray();
    }
}
