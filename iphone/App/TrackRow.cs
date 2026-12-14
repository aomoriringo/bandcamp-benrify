using System.ComponentModel;
using BandcampBenrify.Core;

namespace BandcampBenrify.Phone;

public sealed class TrackRow(TrackInfo track, bool canEdit) : INotifyPropertyChanged
{
    private bool _isCurrent;
    private bool _isChecked;

    public event PropertyChangedEventHandler? PropertyChanged;

    public TrackInfo Track { get; } = track;

    /// <summary>チェックと移動ができるか (PC と同期したあと)。</summary>
    public bool CanEdit { get; } = canEdit;

    public string Title => _isChecked ? $"✓ {Track.Title}" : Track.Title;

    public string Artist => Track.Artist;

    public string Length => FormatTime(Track.DurationSeconds);

    public ImageSource? Art { get; } = track.ArtUrl.Length > 0 ? ImageSource.FromUri(new Uri(track.ArtUrl)) : null;

    public Color TitleColor => _isCurrent ? Color.FromArgb("#5CC8F5") : _isChecked ? Color.FromArgb("#8FA1AD") : Colors.White;

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent != value)
            {
                _isCurrent = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleColor)));
            }
        }
    }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked != value)
            {
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Title)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TitleColor)));
            }
        }
    }

    public static string FormatTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
