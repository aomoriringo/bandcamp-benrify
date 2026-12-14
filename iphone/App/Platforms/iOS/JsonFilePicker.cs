using UIKit;
using UniformTypeIdentifiers;

namespace BandcampBenrify.Phone;

/// <summary>
/// iOS の「ファイル」から JSON を 1 つ選んでもらう。
/// MAUI の FilePicker は、起動して最初に使うと、選んだのに選ばれなかったことになる場合があるので使わない。
/// </summary>
internal static class JsonFilePicker
{
    /// <summary>選んだファイルの写し (iOS が一時フォルダに作る) の場所。やめたら null。元のファイルには触らない。</summary>
    public static async Task<string?> PickAsync()
    {
        var parent = Platform.GetCurrentUIViewController() ?? throw new InvalidOperationException("ファイルの選択画面を開けませんでした");
        var picked = new TaskCompletionSource<string?>();
        using var picker = new UIDocumentPickerViewController([UTTypes.Json], asCopy: true) { AllowsMultipleSelection = false };
        picker.DidPickDocumentAtUrls += (_, e) => picked.TrySetResult(e.Urls.FirstOrDefault()?.Path);
        picker.WasCancelled += (_, _) => picked.TrySetResult(null);
        parent.PresentViewController(picker, true, null);
        return await picked.Task;
    }
}
