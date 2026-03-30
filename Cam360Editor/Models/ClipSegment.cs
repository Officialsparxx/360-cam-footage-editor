using System.ComponentModel;
using System.Runtime.CompilerServices;
using Cam360Editor.Utilities;

namespace Cam360Editor.Models;

internal sealed class ClipSegment : INotifyPropertyChanged
{
    private int _segmentNumber;
    private double _sourceStartSeconds;
    private double _sourceEndSeconds;

    public ClipSegment(double sourceStartSeconds, double sourceEndSeconds)
    {
        _sourceStartSeconds = sourceStartSeconds;
        _sourceEndSeconds = sourceEndSeconds;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int SegmentNumber
    {
        get => _segmentNumber;
        set => SetField(ref _segmentNumber, value);
    }

    public double SourceStartSeconds
    {
        get => _sourceStartSeconds;
        set
        {
            if (SetField(ref _sourceStartSeconds, value))
            {
                NotifyComputedProperties();
            }
        }
    }

    public double SourceEndSeconds
    {
        get => _sourceEndSeconds;
        set
        {
            if (SetField(ref _sourceEndSeconds, value))
            {
                NotifyComputedProperties();
            }
        }
    }

    public double DurationSeconds => Math.Max(0, SourceEndSeconds - SourceStartSeconds);

    public string SourceStartDisplay => TimeFormatter.FormatTime(SourceStartSeconds);

    public string SourceEndDisplay => TimeFormatter.FormatTime(SourceEndSeconds);

    public string DurationDisplay => TimeFormatter.FormatTime(DurationSeconds);

    private void NotifyComputedProperties()
    {
        OnPropertyChanged(nameof(DurationSeconds));
        OnPropertyChanged(nameof(SourceStartDisplay));
        OnPropertyChanged(nameof(SourceEndDisplay));
        OnPropertyChanged(nameof(DurationDisplay));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged(string? propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
