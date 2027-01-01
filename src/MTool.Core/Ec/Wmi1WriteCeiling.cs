using System.Collections.Frozen;
using MTool.Core.Device;

namespace MTool.Core.Ec;

/// <summary>
/// Everything an experimental write on a WMI1 laptop may ever touch, fixed in code (CLAUDE.md, "Deneysel yazma";
/// plan asama17): the performance mode and the fan mode (auto/silent). A firmware list only chooses among these
/// bytes. The fan speeds are <see cref="ExperimentalFanTable"/>'s; Cooler Boost and the charge limit are
/// <see cref="Wmi1PortRules"/>'. The P65's own path
/// (<see cref="EcWriteRules"/>) does not depend on this.
/// </summary>
public static class Wmi1WriteCeiling
{
    public const byte PerformanceRegister = 0xF2;
    public const byte FanModeRegister = 0xF4;

    /// <summary>Set in every fan mode byte that turns the fan table on.</summary>
    internal const byte AdvancedBit = 0x80;

    public static IReadOnlyList<byte> Registers { get; } = Array.AsReadOnly<byte>([PerformanceRegister, FanModeRegister]);

    /// <summary>One byte per mode in every msi-ec WMI1 group; a group may lack a mode, never use another byte.</summary>
    public static IReadOnlyDictionary<PerformanceMode, byte> PerformanceValues { get; } = new Dictionary<PerformanceMode, byte>
    {
        [PerformanceMode.High] = 0xC0,
        [PerformanceMode.Balanced] = 0xC1,
        [PerformanceMode.Eco] = 0xC2,
        [PerformanceMode.Turbo] = 0xC4,
    }.ToFrozenDictionary();

    /// <summary>Auto is 0x0C on the oldest group (msi-ec CONF_G1_10). Advanced is not here: it goes only with a checked fan table.</summary>
    public static bool IsFanModeByte(FanMode mode, byte value) => mode switch
    {
        FanMode.Auto => value is 0x0D or 0x0C,
        FanMode.Silent => value == 0x1D,
        _ => false,
    };

    /// <summary>The byte that turns the fan table on: the laptop's auto byte with bit 7 (0x8D, or 0x8C on the oldest group).</summary>
    public static bool IsAdvancedFanModeByte(byte value, byte autoFanMode) =>
        IsFanModeByte(FanMode.Auto, autoFanMode) && value == (autoFanMode | AdvancedBit);

    public static bool IsPerformanceByte(PerformanceMode mode, byte value) =>
        PerformanceValues.TryGetValue(mode, out var allowed) && allowed == value;
}

/// <summary>
/// Does the laptop hold bytes a WMI1 laptop of this kind is known to hold? Checked right before every write; wider
/// than what may be written, because MSI's software sets more.
/// </summary>
public static class Wmi1LayoutCheck
{
    private const byte SetBySoftware = 0x40;

    private static readonly FrozenSet<byte> NewFanModes = FrozenSet.Create<byte>(0x0D, 0x1D, 0x4D, 0x8D, 0x9D);
    private static readonly FrozenSet<byte> OldFanModes = FrozenSet.Create<byte>(0x0C, 0x4C, 0x8C);

    /// <summary>
    /// A performance byte no software has set yet: 0x80 on the P65 out of the factory, 0x80/0x81/0x84 in owners'
    /// reports. The same byte with bit 6 is the mode.
    /// </summary>
    public static bool IsUnsetPerformance(byte value) =>
        (value & SetBySoftware) == 0 && IsSetPerformance((byte)(value | SetBySoftware));

    public static bool IsSetPerformance(byte value) => Wmi1WriteCeiling.PerformanceValues.Values.Contains(value);

    /// <param name="autoFanMode">The group's auto byte: it tells the two sets of fan mode bytes apart.</param>
    public static bool Fits(byte register, byte value, byte autoFanMode) => register switch
    {
        Wmi1WriteCeiling.PerformanceRegister => IsSetPerformance(value) || IsUnsetPerformance(value),
        Wmi1WriteCeiling.FanModeRegister => (OldFanModes.Contains(autoFanMode) ? OldFanModes : NewFanModes).Contains(value),
        _ => false,
    };
}
