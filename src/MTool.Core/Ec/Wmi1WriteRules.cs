using MTool.Core.Device;
using MTool.Core.Device.Config;

namespace MTool.Core.Ec;

/// <summary>The value rules of experimental writes on a WMI1 laptop (plan asama17), pure: a change becomes bytes the group and the ceiling both have.</summary>
public static class Wmi1WriteRules
{
    /// <summary>The write for <paramref name="change"/>; null for a mode the group or the ceiling does not have.</summary>
    public static IReadOnlyList<RegisterWrite>? Plan(Wmi1Change change, Wmi1Group group) => change switch
    {
        Wmi1Change.Performance { Mode: var mode } when group.Performance.TryGetValue(mode, out var value) && Wmi1WriteCeiling.IsPerformanceByte(mode, value) =>
            [new RegisterWrite(Wmi1WriteCeiling.PerformanceRegister, value)],
        Wmi1Change.Fan { Mode: var mode } when group.FanModes.TryGetValue(mode, out var value) && Wmi1WriteCeiling.IsFanModeByte(mode, value) =>
            [new RegisterWrite(Wmi1WriteCeiling.FanModeRegister, value)],
        _ => null,
    };

    /// <summary>
    /// The writes that bring both modes back to <paramref name="saved"/>, the fan mode last. A performance byte no
    /// software had set becomes balanced.
    /// </summary>
    public static IReadOnlyList<RegisterWrite> Restore(IReadOnlyDictionary<byte, byte> saved, Wmi1Group group)
    {
        var performance = saved[Wmi1WriteCeiling.PerformanceRegister];
        return
        [
            new RegisterWrite(
                Wmi1WriteCeiling.PerformanceRegister,
                Wmi1LayoutCheck.IsUnsetPerformance(performance) ? group.Performance[PerformanceMode.Balanced] : performance),
            new RegisterWrite(Wmi1WriteCeiling.FanModeRegister, saved[Wmi1WriteCeiling.FanModeRegister]),
        ];
    }

    /// <summary>A byte the laptop holds, written again: the performance mode, or the fan mode while no software has set the first.</summary>
    public static RegisterWrite WritePathTest(IReadOnlyDictionary<byte, byte> current)
    {
        var register = Wmi1LayoutCheck.IsSetPerformance(current[Wmi1WriteCeiling.PerformanceRegister])
            ? Wmi1WriteCeiling.PerformanceRegister
            : Wmi1WriteCeiling.FanModeRegister;
        return new RegisterWrite(register, current[register]);
    }

    /// <summary>
    /// True for a mode byte of the group the ceiling has too, and for the byte the snapshot holds for that register if
    /// it fits the layout (written back: MSI's software may have set a mode M-Tool never sets). The snapshot is a user
    /// file, so an edited one can choose among those known mode bytes of these two registers, and nothing else.
    /// </summary>
    public static bool IsAllowed(RegisterWrite write, Wmi1Group group, IReadOnlyDictionary<byte, byte> saved) => write.Register switch
    {
        Wmi1WriteCeiling.PerformanceRegister =>
            group.Performance.Any(m => m.Value == write.Value && Wmi1WriteCeiling.IsPerformanceByte(m.Key, m.Value))
            || (saved[write.Register] == write.Value && Wmi1LayoutCheck.IsSetPerformance(write.Value)),
        Wmi1WriteCeiling.FanModeRegister =>
            group.FanModes.Any(m => m.Value == write.Value && Wmi1WriteCeiling.IsFanModeByte(m.Key, m.Value))
            || (saved[write.Register] == write.Value && Wmi1LayoutCheck.Fits(write.Register, write.Value, group.FanModes[FanMode.Auto])),
        _ => false,
    };
}
