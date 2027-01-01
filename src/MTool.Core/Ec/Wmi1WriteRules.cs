using MTool.Core.Device;
using MTool.Core.Device.Config;

namespace MTool.Core.Ec;

/// <summary>The value rules of experimental writes on a WMI1 laptop (plan asama17), pure: a change becomes bytes the group and the ceiling both have.</summary>
public static class Wmi1WriteRules
{
    /// <summary>The writes for <paramref name="change"/>, the fan mode last; null for one the group or the ceiling does not have.</summary>
    /// <param name="ownTable">The laptop's own fan table; only going back to its speeds needs it.</param>
    public static IReadOnlyList<RegisterWrite>? Plan(
        Wmi1Change change, Wmi1Group group, bool singleFan = false, IReadOnlyDictionary<byte, byte>? ownTable = null)
    {
        switch (change)
        {
            case Wmi1Change.Performance { Mode: var mode } when group.Performance.TryGetValue(mode, out var value) && Wmi1WriteCeiling.IsPerformanceByte(mode, value):
                return [new RegisterWrite(Wmi1WriteCeiling.PerformanceRegister, value)];
            case Wmi1Change.Fan { Mode: var mode } when group.FanModes.TryGetValue(mode, out var value) && Wmi1WriteCeiling.IsFanModeByte(mode, value):
                return [new RegisterWrite(Wmi1WriteCeiling.FanModeRegister, value)];
            case Wmi1Change.Curve { Speeds: var speeds } when AdvancedByte(group) is { } advanced && ExperimentalFanTable.Writes(speeds, singleFan) is { } writes:
                return [.. writes, new RegisterWrite(Wmi1WriteCeiling.FanModeRegister, advanced)];
            case Wmi1Change.OwnFanSpeeds when ownTable is not null:
                return [.. ExperimentalFanTable.SpeedsOf(ownTable, singleFan), new RegisterWrite(Wmi1WriteCeiling.FanModeRegister, group.FanModes[FanMode.Auto])];
            default:
                return null;
        }
    }

    /// <summary>
    /// "Back to before M-Tool" with a curve to undo: the laptop's own speeds, then <see cref="Restore"/>. Own speeds too
    /// slow for a new curve are not turned on: the fan mode is auto then.
    /// </summary>
    /// <param name="before">Both fan tables as read right before.</param>
    public static IReadOnlyList<RegisterWrite> RestoreWithSpeeds(
        IReadOnlyDictionary<byte, byte> saved, IReadOnlyDictionary<byte, byte> ownTable, IReadOnlyDictionary<byte, byte> before, Wmi1Group group, bool singleFan)
    {
        var speeds = ExperimentalFanTable.SpeedsOf(ownTable, singleFan);
        var modes = Restore(saved, group);
        return
        [
            .. speeds,
            .. TurnsTableOn(modes[^1]) && !ExperimentalFanTable.IsSafeWith(before, speeds, singleFan)
                ? [modes[0], new RegisterWrite(Wmi1WriteCeiling.FanModeRegister, group.FanModes[FanMode.Auto])]
                : modes,
        ];
    }

    private static bool TurnsTableOn(RegisterWrite write) =>
        write.Register == Wmi1WriteCeiling.FanModeRegister && (write.Value & Wmi1WriteCeiling.AdvancedBit) != 0;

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
    /// Every write of a plan, checked again whoever made it: a mode byte by <see cref="IsAllowed"/>; a speed (never a
    /// threshold) only when the whole table it leaves behind is safe, or it is the laptop's own saved one; the byte
    /// that turns the table on only with speeds that leave a safe table.
    /// </summary>
    /// <param name="ownTable">The laptop's own fan table; null for a plan without speeds.</param>
    /// <param name="before">What the laptop holds now; both fan tables too when the plan has a speed.</param>
    public static bool IsAllowedPlan(
        IReadOnlyList<RegisterWrite> plan, Wmi1Group group, IReadOnlyDictionary<byte, byte> saved,
        IReadOnlyDictionary<byte, byte>? ownTable, IReadOnlyDictionary<byte, byte> before, bool singleFan)
    {
        var speeds = plan.Where(w => ExperimentalFanTable.IsSpeedRegister(w.Register)).ToArray();
        if (speeds.Length == 0)
        {
            return plan.All(w => IsAllowed(w, group, saved));
        }

        var verdict = ownTable is null ? FanSpeedVerdict.Refused : ExperimentalFanTable.Judge(speeds, ownTable, before, singleFan);
        return verdict != FanSpeedVerdict.Refused
            && plan.Except(speeds).All(w => TurnsTableOn(w)
                ? verdict == FanSpeedVerdict.Safe && (w.Value == AdvancedByte(group) || IsAllowed(w, group, saved))
                : IsAllowed(w, group, saved));
    }

    private static byte? AdvancedByte(Wmi1Group group) =>
        group.FanModes.TryGetValue(FanMode.Advanced, out var value) && Wmi1WriteCeiling.IsAdvancedFanModeByte(value, group.FanModes[FanMode.Auto])
            ? value
            : null;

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
