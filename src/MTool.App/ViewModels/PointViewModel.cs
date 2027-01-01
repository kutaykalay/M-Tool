using MTool.App.Resources;
using MTool.Core.Profiles;

namespace MTool.App.ViewModels;

public enum CurveFan
{
    Cpu,
    Gpu,
}

/// <param name="IsBuiltIn">Ships with M-Tool: read-only in the editor, but it can be copied and applied.</param>
public sealed record ProfileItem(string Name, bool IsBuiltIn);

/// <summary>One point of the fan shown in the editor; <see cref="Limits"/> is where it may be moved.</summary>
/// <param name="DownC">Where the step drops back a speed (threshold minus the factory down offset); null for the idle point and where it is not known.</param>
/// <param name="FixedThreshold">Only the speed can be changed (experimental fan speeds).</param>
public sealed record PointViewModel(int Index, int UpC, int SpeedPercent, PointLimits Limits, int? DownC = null, bool FixedThreshold = false)
{
    public bool IsIdle => Index == 0;

    /// <summary>1-based, as shown to the user.</summary>
    public int Number => Index + 1;

    /// <summary>The temperature and speed range the point may be set to.</summary>
    public string AllowedText => FixedThreshold
        ? string.Format(Strings.FanSpeeds_AllowedRange, Limits.MinSpeedPercent, Limits.MaxSpeedPercent)
        : string.Format(Strings.Editor_AllowedRange, Limits.MinUpC, Limits.MaxUpC, Limits.MinSpeedPercent, Limits.MaxSpeedPercent);

    /// <summary>What a screen reader says for the point on the chart.</summary>
    public string AccessibleName => IsIdle
        ? string.Format(Strings.Chart_IdlePointName, SpeedPercent)
        : string.Format(Strings.Chart_PointName, Number, UpC, SpeedPercent);

    /// <summary>How to move the point from the keyboard, and where it may go.</summary>
    public string HelpText => string.Format(FixedThreshold ? Strings.FanSpeeds_PointHelp : Strings.Chart_PointHelp, AllowedText);
}
