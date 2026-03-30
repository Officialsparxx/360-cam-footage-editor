using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Cam360Editor.Models;

internal sealed class OrientationKeyframe : INotifyPropertyChanged
{
    private int _keyframeNumber;
    private double _timeSeconds;
    private double _yawDegrees;
    private double _pitchDegrees;
    private double _rollDegrees;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int KeyframeNumber
    {
        get => _keyframeNumber;
        set => SetField(ref _keyframeNumber, value);
    }

    public double TimeSeconds
    {
        get => _timeSeconds;
        set => SetField(ref _timeSeconds, value);
    }

    public double YawDegrees
    {
        get => _yawDegrees;
        set => SetField(ref _yawDegrees, value);
    }

    public double PitchDegrees
    {
        get => _pitchDegrees;
        set => SetField(ref _pitchDegrees, value);
    }

    public double RollDegrees
    {
        get => _rollDegrees;
        set => SetField(ref _rollDegrees, value);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }
}
