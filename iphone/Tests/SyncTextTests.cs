using BandcampBenrify.Core.Sync;
using BandcampBenrify.Phone.Sync;

namespace BandcampBenrify.Phone.Tests;

public sealed class SyncTextTests
{
    private static SyncReport Report(int checks, int moves, int skipped) => new(
        DateTimeOffset.Now, checks, moves, [.. Enumerable.Range(0, skipped).Select(i => new SyncResult(i, SyncKind.Move, "曲", SyncOutcome.TrackMissing))]);

    [Theory]
    [InlineData(12, 3, 1, "チェック 12、移動 3 を反映。見送り 1")]
    [InlineData(12, 0, 0, "チェック 12 を反映")]
    [InlineData(0, 3, 0, "移動 3 を反映")]
    [InlineData(0, 0, 2, "見送り 2")]
    [InlineData(0, 0, 0, "最新のキューを受け取りました")]
    public void 結果の文(int checks, int moves, int skipped, string expected) =>
        Assert.Equal(expected, SyncText.Summary(Report(checks, moves, skipped)));

    [Fact]
    public void 断られた理由ごとに違う文がある()
    {
        var texts = Enum.GetValues<SyncRefusal>().Select(r => SyncText.Failure(new SyncException(SyncFailure.Refused, r))).ToList();

        Assert.Equal(texts.Count, texts.Distinct().Count());
        Assert.Equal("iPhone のアプリを新しくしてください", SyncText.Failure(new SyncException(SyncFailure.Refused, SyncRefusal.PhoneTooOld)));
        Assert.Equal("Windows の Benrify を新しくしてください", SyncText.Failure(new SyncException(SyncFailure.Refused, SyncRefusal.PhoneTooNew)));
        Assert.Equal(
            "この PC は別の iPhone と連携しています。PC の「設定」→「iPhone と同期」で「連携を解除」を押してください",
            SyncText.Failure(new SyncException(SyncFailure.Refused, SyncRefusal.OtherPhone)));
        Assert.Equal(
            "PC との連携が解除されています。PC で QR を出して、iPhone の「カメラ」で読んでください",
            SyncText.Failure(new SyncException(SyncFailure.Refused, SyncRefusal.WrongToken)));
    }

    // 2026-12-17 本人の決定: 分かりにくい「組」ではなく、Windows の画面と同じ「連携」と言う
    [Fact]
    public void 失敗の文に組という言葉を使わない()
    {
        var texts = Enum.GetValues<SyncRefusal>().Select(r => SyncText.Failure(new SyncException(SyncFailure.Refused, r)))
            .Concat(Enum.GetValues<SyncFailure>().Where(f => f != SyncFailure.Refused).Select(f => SyncText.Failure(new SyncException(f))));

        Assert.All(texts, t => Assert.DoesNotContain("組", t));
    }

    [Theory]
    [InlineData(3, 1, "まだ送っていないチェック 3 件、移動 1 件を「居間の PC」に反映します。")]
    [InlineData(3, 0, "まだ送っていないチェック 3 件を「居間の PC」に反映します。")]
    [InlineData(0, 2, "まだ送っていない移動 2 件を「居間の PC」に反映します。")]
    public void 同期の前の確認の文(int checks, int moves, string expected) =>
        Assert.Equal(expected, SyncText.ConfirmSync("居間の PC", checks, moves));

    [Fact]
    public void 見送りの理由ごとに違う文がある()
    {
        var skipped = Enum.GetValues<SyncOutcome>().Select(o => new SyncResult(1, SyncKind.Move, "曲", o)).Where(r => r.IsSkipped).ToList();

        Assert.Equal(3, skipped.Select(SyncText.SkipReason).Distinct().Count());
    }

    [Fact]
    public void 同じ名前のキューは番号で見分けられる() =>
        Assert.Equal(["あとで", "キュー", "キュー (2)", "キュー (3)"], SyncText.UniqueLabels(["あとで", "キュー", "キュー", "キュー"]));
}
