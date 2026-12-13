using BandcampBenrify.Core;

namespace BandcampBenrify.Phone.Playback;

/// <summary>再生する 1 曲と、その音声の URL。</summary>
public sealed record PlayItem(TrackInfo Track, string Url);

/// <summary>
/// 音を出す部分。次の曲を先に渡しておけるので、アプリが裏にいても曲の切り替わりで処理が要らない。
/// イベントは UI スレッドで発火する。
/// </summary>
public interface IAudioQueue
{
    /// <summary>先に渡しておいた次の曲が、自動で始まった。</summary>
    event Action<PlayItem>? Advanced;

    /// <summary>曲が終わったが、次の曲が渡されていなかった。</summary>
    event Action? Ended;

    event Action<PlayItem, string>? Failed;

    event Action<bool>? PlayingChanged;

    /// <summary>ロック画面やイヤホンの「次へ」「前へ」。</summary>
    event Action? NextRequested;

    event Action? PreviousRequested;

    double Position { get; }

    /// <summary>いまの曲をやめて、この曲を頭から再生する (次の曲の予約は消える)。</summary>
    void Start(PlayItem item);

    /// <summary>いまの曲のあとに再生する曲を予約する (null で取り消し)。</summary>
    void SetNext(PlayItem? item);

    void Play();

    void Pause();

    void Stop();

    void Seek(double seconds);
}
