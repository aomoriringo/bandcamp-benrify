using BandcampBenrify.Core.Sync;
using BandcampBenrify.Phone.Sync;

namespace BandcampBenrify.Phone;

/// <summary>同期を 1 回行い、結果を記録に残す。画面には何も出さない (出し方は呼んだ画面が決める)。</summary>
internal static class SyncRunner
{
    /// <returns>成功なら null、失敗ならその例外。</returns>
    public static async Task<Exception?> RunAsync(Func<Task<SyncReport>> action)
    {
        var journal = Services.Instance.Journal;
        try
        {
            var report = await action();
            journal.Add($"同期: {SyncText.Summary(report)}");
            return null;
        }
        catch (SyncException ex)
        {
            journal.Add($"同期の失敗: {ex.Failure} {ex.Refusal} {ex.InnerException?.GetType().Name}");
            return ex;
        }
        catch (Exception ex)
        {
            journal.Add($"同期の失敗: {ex.GetType().Name} {ex.Message}");
            return ex;
        }
    }

    /// <summary>失敗の知らせの文。</summary>
    public static string Describe(Exception error) => error is SyncException sync ? SyncText.Failure(sync) : error.Message;
}
