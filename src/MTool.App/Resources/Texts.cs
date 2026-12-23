using MTool.Core.Device;

namespace MTool.App.Resources;

/// <summary>
/// Window and tray wording that depends on a value. <see cref="ModeNames"/> is log text and stays
/// English; the names the user reads come from the string resources.
/// </summary>
internal static class Texts
{
    public static string Mode(PerformanceMode mode) => mode switch
    {
        PerformanceMode.High => Strings.Mode_High,
        PerformanceMode.Balanced => Strings.Mode_Balanced,
        PerformanceMode.Eco => Strings.Mode_Eco,
        PerformanceMode.Turbo => Strings.Mode_Turbo,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    public static string Fan(FanMode mode) => mode switch
    {
        FanMode.Auto => Strings.Wmi2_FanAuto,
        FanMode.Silent => Strings.Wmi2_FanSilent,
        FanMode.Advanced => Strings.Wmi2_FanAdvanced,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };
}
