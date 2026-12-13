using System.ComponentModel;
using BandcampBenrify.Core;

namespace BandcampBenrify.Phone;

public sealed class TrackRow(TrackInfo track) : INotifyPropertyChanged
{
    private bool _isCurrent;

    public event PropertyChangedEventHandler? PropertyChanged;

    public TrackInfo Track { get; } = track;

    public string Title => Track.Title;

    public string Artist => Track.Artist;

    public string Length => FormatTime(Track.DurationSeconds);

    public ImageSource? Art { get; } = track.ArtUrl.Length > 0 ? ImageSource.FromUri(new Uri(track.ArtUrl)) : null;

    public Color TitleColor => _isCurrent ? Color.FromArgb("#5CC8F5") : Colors.White;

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

    public static string FormatTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }
}
