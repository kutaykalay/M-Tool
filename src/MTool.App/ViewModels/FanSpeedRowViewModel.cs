using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MTool.App.Resources;

namespace MTool.App.ViewModels;

/// <summary>One row of the number table: a fixed temperature and the speed to type. The row stays while its values change, so the focus does too.</summary>
internal sealed partial class FanSpeedRowViewModel(int index, Action<int, int> move) : ObservableObject
{
    private PointViewModel? _point;

    public int Number => index + 1;

    /// <summary>The idle speed has no temperature of its own.</summary>
    public string Threshold => _point is { IsIdle: false } point ? point.UpC.ToString(CultureInfo.CurrentCulture) : Strings.FanSpeeds_Idle;

    public string Allowed => _point?.AllowedText ?? "";

    public string AccessibleName => _point?.AccessibleName ?? "";

    /// <summary>Taken when the box is left or on Enter; text that is no number, or an unchanged one, shows the speed again.</summary>
    public string Speed
    {
        get => _point?.SpeedPercent.ToString(CultureInfo.CurrentCulture) ?? "";
        set
        {
            if (int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var speed) && speed != _point?.SpeedPercent)
            {
                move(index, speed);
            }

            OnPropertyChanged();
        }
    }

    internal void Show(PointViewModel point)
    {
        if (point == _point)
        {
            return;
        }

        _point = point;
        OnPropertyChanged(string.Empty);
    }
}
