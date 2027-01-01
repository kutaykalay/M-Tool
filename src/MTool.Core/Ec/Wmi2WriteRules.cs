using MTool.Core.Device;
using MTool.Core.Device.Config;

namespace MTool.Core.Ec;

/// <summary>Why a WMI2 write was refused before it reached the EC.</summary>
public enum Wmi2Rejection
{
    /// <summary>The running firmware's family is not in the list.</summary>
    NotListedFirmware,

    /// <summary>The register is outside <see cref="Wmi2WriteCeiling"/>.</summary>
    NotWritable,

    /// <summary>The value is not one the ceiling and the firmware's family allow.</summary>
    ValueNotAllowed,

    /// <summary>The advanced fan mode turns on the fan table: it goes only with checked speeds, never alone.</summary>
    AdvancedFanMode,

    /// <summary>A Cooler Boost byte that changes more than bit 7.</summary>
    OtherBitsChanged,

    /// <summary>The register holds a byte outside the layout right now (<see cref="Wmi2LayoutCheck"/>).</summary>
    CurrentOutsideLayout,

    /// <summary>The firmware list holds an entry the code does not allow: it was never validated.</summary>
    ListInvalid,

    /// <summary>A write-path test that is not the current performance byte written again (K5).</summary>
    NotAWritePathTest,

    /// <summary>The curve would run the fan too slowly when hot, or its speeds do not rise (<c>CurveValidator.ValidateSpeeds</c>).</summary>
    UnsafeFanCurve,

    /// <summary>The laptop's own fan table is not one M-Tool could put back (<see cref="ExperimentalFanTable.IsUsable"/>).</summary>
    FanTableUnusable,
}

/// <summary>A planned write, or why there is none; never both, never neither.</summary>
public sealed record Wmi2Planned
{
    private Wmi2Planned(RegisterWrite? write, Wmi2Rejection? rejection)
    {
        Write = write;
        Rejection = rejection;
    }

    public RegisterWrite? Write { get; }

    public Wmi2Rejection? Rejection { get; }

    public static Wmi2Planned Of(RegisterWrite write) => new(write ?? throw new ArgumentNullException(nameof(write)), null);

    public static Wmi2Planned Refused(Wmi2Rejection rejection) => new(null, rejection);
}

/// <summary>
/// The value rules of WMI2 experimental writes (plan asama15 §4.3-4.4), pure: the code's ceiling and the
/// firmware list's families turn a <see cref="Wmi2Change"/> into one byte. <see cref="Check"/> is the
/// byte-level gate the gateway runs again right before <c>Set_Data</c>, so it does not trust the planner.
/// A list that breaks the code's rules (never validated) refuses every write instead of throwing.
/// </summary>
public static class Wmi2WriteRules
{
    private const byte WholeByte = 0xFF;
    private const byte CoolerBoostOtherBits = 0x7F;

    /// <summary>The bits a write sets and the read-back compares: bit 7 for Cooler Boost, the whole byte otherwise.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="register"/> is outside the ceiling.</exception>
    public static byte MaskOf(byte register) => register switch
    {
        Wmi2WriteCeiling.CoolerBoostRegister => Wmi2WriteCeiling.CoolerBoostMask,
        Wmi2WriteCeiling.PerformanceRegister or Wmi2WriteCeiling.FanModeRegister or Wmi2WriteCeiling.ChargeLimitRegister => WholeByte,
        _ when ExperimentalFanTable.IsSpeedRegister(register) => WholeByte,
        _ => throw new ArgumentOutOfRangeException(nameof(register), register, "Not a WMI2 ceiling register."),
    };

    /// <summary>The write for <paramref name="change"/>, or why there is none.</summary>
    /// <param name="current">
    /// What <see cref="Wmi2Change.Register"/> holds now, read right before: the new byte keeps its other bits,
    /// and the low bits of 0x98 change by themselves, so an old read would write stale bits back.
    /// </param>
    public static Wmi2Planned Plan(Wmi2Change change, byte current, Wmi2FirmwareList list, FirmwareInfo? firmware)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(list);
        try
        {
            if (!list.IsListed(firmware))
            {
                return Wmi2Planned.Refused(Wmi2Rejection.NotListedFirmware);
            }

            if (ValueOf(change, current, list, firmware) is not { } value)
            {
                return Wmi2Planned.Refused(change is Wmi2Change.FanMode { Mode: Wmi2FanMode.Advanced }
                    ? Wmi2Rejection.AdvancedFanMode
                    : Wmi2Rejection.ValueNotAllowed);
            }

            var write = new RegisterWrite(change.Register, value);
            return Check(write, current, list, firmware) is { } refused ? Wmi2Planned.Refused(refused) : Wmi2Planned.Of(write);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return Wmi2Planned.Refused(Wmi2Rejection.ListInvalid);
        }
    }

    /// <summary>Null when <paramref name="write"/> may go to the EC; otherwise the first rule it breaks.</summary>
    /// <param name="current">
    /// What the register holds now, read right before <c>Set_Data</c> (the same read the write was built from):
    /// it must fit the layout, and Cooler Boost keeps its other bits.
    /// </param>
    public static Wmi2Rejection? Check(RegisterWrite write, byte current, Wmi2FirmwareList list, FirmwareInfo? firmware)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(list);
        try
        {
            return CheckRules(write, current, list, firmware, restore: false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return Wmi2Rejection.ListInvalid;
        }
    }

    /// <summary>
    /// <see cref="Check"/> for writing back a byte the register held before (recovery, "back to before M-Tool"):
    /// the same rules, except that a charge limit may be 10-49 % too. Nothing else is widened.
    /// </summary>
    public static Wmi2Rejection? CheckRestore(RegisterWrite write, byte current, Wmi2FirmwareList list, FirmwareInfo? firmware)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(list);
        try
        {
            return CheckRules(write, current, list, firmware, restore: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return Wmi2Rejection.ListInvalid;
        }
    }

    /// <summary>
    /// <see cref="Check"/>, and the write is the write-path test (K5): the current performance byte, a byte
    /// of the firmware's family, written again. Only this may run before the test has passed.
    /// </summary>
    public static Wmi2Rejection? CheckWritePathTest(RegisterWrite write, byte current, Wmi2FirmwareList list, FirmwareInfo? firmware)
    {
        if (Check(write, current, list, firmware) is { } rejection)
        {
            return rejection;
        }

        return write.Register == Wmi2WriteCeiling.PerformanceRegister && write.Value == current ? null : Wmi2Rejection.NotAWritePathTest;
    }

    /// <summary>
    /// Null when every write of a curve may go to the EC: the laptop's fans' speeds, which must leave a safe table or be
    /// the laptop's own saved ones, and a fan mode the ceiling has. Only a safe table may be turned on. The caller has checked the firmware and the layout.
    /// </summary>
    /// <param name="saved">The laptop's own table.</param>
    /// <param name="before">Both tables and the fan mode, read right before.</param>
    public static Wmi2Rejection? CheckFanPlan(
        IReadOnlyList<RegisterWrite> plan, IReadOnlyDictionary<byte, byte> saved, IReadOnlyDictionary<byte, byte> before, bool singleFan)
    {
        var speeds = plan.Where(w => w.Register != Wmi2WriteCeiling.FanModeRegister).ToArray();
        if (speeds.Any(w => !ExperimentalFanTable.IsSpeedRegister(w.Register)))
        {
            return Wmi2Rejection.NotWritable;
        }

        if (plan.Any(w => !Wmi2Writes.IsWithinCeiling(w.Register, w.Value)))
        {
            return Wmi2Rejection.ValueNotAllowed;
        }

        var turnsTableOn = plan.Any(w => w is { Register: Wmi2WriteCeiling.FanModeRegister, Value: Wmi2WriteCeiling.AdvancedFanModeByte });
        return ExperimentalFanTable.Judge(speeds, saved, before, singleFan) switch
        {
            FanSpeedVerdict.Safe => null,
            FanSpeedVerdict.Own when !turnsTableOn => null,
            _ => Wmi2Rejection.UnsafeFanCurve,
        };
    }

    private static Wmi2Rejection? CheckRules(RegisterWrite write, byte current, Wmi2FirmwareList list, FirmwareInfo? firmware, bool restore)
    {
        if (!list.IsListed(firmware))
        {
            return Wmi2Rejection.NotListedFirmware;
        }

        if (!Wmi2WriteCeiling.Registers.Contains(write.Register))
        {
            return Wmi2Rejection.NotWritable;
        }

        if (!Wmi2LayoutCheck.Fits(write.Register, current))
        {
            return Wmi2Rejection.CurrentOutsideLayout;
        }

        return write.Register switch
        {
            Wmi2WriteCeiling.CoolerBoostRegister when ((write.Value ^ current) & CoolerBoostOtherBits) != 0 => Wmi2Rejection.OtherBitsChanged,
            Wmi2WriteCeiling.PerformanceRegister when !IsFamilyPerformanceByte(write.Value, list, firmware) => Wmi2Rejection.ValueNotAllowed,
            Wmi2WriteCeiling.FanModeRegister when !Wmi2WriteCeiling.FanModeValues.Values.Contains(write.Value) => Wmi2Rejection.ValueNotAllowed,
            Wmi2WriteCeiling.ChargeLimitRegister when !(restore
                ? Wmi2WriteCeiling.IsRestorableChargeLimitByte(write.Value)
                : Wmi2WriteCeiling.IsChargeLimitByte(write.Value)) => Wmi2Rejection.ValueNotAllowed,
            _ => null,
        };
    }

    /// <summary>The byte for <paramref name="change"/>; null for a value the ceiling has no byte for.</summary>
    private static byte? ValueOf(Wmi2Change change, byte current, Wmi2FirmwareList list, FirmwareInfo? firmware) => change switch
    {
        Wmi2Change.CoolerBoost { On: true } => (byte)(current | Wmi2WriteCeiling.CoolerBoostMask),
        Wmi2Change.CoolerBoost => (byte)(current & CoolerBoostOtherBits),
        Wmi2Change.Performance { Mode: var mode } when Wmi2WriteCeiling.StandardPerformance.ContainsKey(mode) => list.PerformanceByte(firmware, mode),
        Wmi2Change.FanMode { Mode: var mode } when Wmi2WriteCeiling.FanModeValues.TryGetValue(mode, out var value) => value,
        Wmi2Change.ChargeLimit { Percent: >= Wmi2WriteCeiling.MinChargeLimitPercent and <= Wmi2WriteCeiling.MaxChargeLimitPercent } charge =>
            (byte)(Wmi2WriteCeiling.ChargeLimitEnableMask | charge.Percent),
        _ => null,
    };

    /// <summary>
    /// The byte the firmware's family uses for one of the modes; C0 and C6 only where its override says so.
    /// Every mode is resolved first, so a bad override refuses the register even for another mode's byte.
    /// </summary>
    private static bool IsFamilyPerformanceByte(byte value, Wmi2FirmwareList list, FirmwareInfo? firmware) =>
        Wmi2WriteCeiling.StandardPerformance.Keys.Select(mode => list.PerformanceByte(firmware, mode)).ToArray().Contains(value);
}
