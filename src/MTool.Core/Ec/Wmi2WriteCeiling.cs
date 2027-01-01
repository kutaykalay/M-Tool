using System.Collections.Frozen;
using MTool.Core.Device;

namespace MTool.Core.Ec;

/// <summary>
/// Everything a WMI2 experimental write may ever touch, fixed in code (CLAUDE.md, "Deneysel yazma"):
/// Cooler Boost, performance mode, fan mode, charge limit, and the fan speeds of
/// <see cref="ExperimentalFanTable"/>. A firmware list can only
/// choose, per family, the <see cref="PerformanceExceptions"/> byte of a mode instead of its standard
/// byte; it can never add a register, a value or another meaning. Super Battery (0xEB) is deferred.
/// </summary>
public static class Wmi2WriteCeiling
{
    public const byte CoolerBoostRegister = 0x98;
    public const byte CoolerBoostMask = 0x80;
    public const byte PerformanceRegister = 0xD2;
    public const byte FanModeRegister = 0xD4;
    public const byte ChargeLimitRegister = 0xD7;
    public const byte ChargeLimitEnableMask = 0x80;

    // Own literals, not EcWriteRules': a change to the P65 range must not move the WMI2 ceiling.
    public const int MinChargeLimitPercent = 50;
    public const int MaxChargeLimitPercent = 100;

    /// <summary>
    /// A lower limit is only ever written back: one the laptop held before (Kutay, 2026-10-26: the user is not
    /// sent to MSI Center to undo M-Tool). The same floor as the layout's, so every limit read can be restored.
    /// </summary>
    public const int MinRestoreChargeLimitPercent = 10;

    /// <summary>The single settings; the fan speeds are written only together, as a checked curve.</summary>
    public static IReadOnlyList<byte> Registers { get; } = Array.AsReadOnly<byte>(
        [CoolerBoostRegister, PerformanceRegister, FanModeRegister, ChargeLimitRegister]);

    /// <summary>The bytes msi-ec's G2 configs and GhostDeck's tested models agree on.</summary>
    public static IReadOnlyDictionary<PerformanceMode, byte> StandardPerformance { get; } = new Dictionary<PerformanceMode, byte>
    {
        [PerformanceMode.Balanced] = 0xC1,
        [PerformanceMode.Eco] = 0xC2,
        [PerformanceMode.High] = 0xC4,
    }.ToFrozenDictionary();

    // Built from StandardPerformance so the two cannot drift; read on every status round.
    private static readonly FrozenDictionary<byte, PerformanceMode> StandardModes =
        StandardPerformance.ToFrozenDictionary(p => p.Value, p => p.Key);

    /// <summary>
    /// The one vendor byte each mode may use instead of the standard one, seen on single families:
    /// eco C6 (15M1IMS2, GhostDeck #104, #234) and high C0 (14D3EMS1, GhostDeck #170). Balanced has none.
    /// </summary>
    public static IReadOnlyDictionary<PerformanceMode, byte> PerformanceExceptions { get; } = new Dictionary<PerformanceMode, byte>
    {
        [PerformanceMode.Eco] = 0xC6,
        [PerformanceMode.High] = 0xC0,
    }.ToFrozenDictionary();

    /// <summary>Turns the fan table on. Not a mode of its own: written only with a checked curve (<see cref="Wmi2WriteRules.CheckFanPlan"/>).</summary>
    public const byte AdvancedFanModeByte = 0x8D;

    /// <summary>The modes a user can choose.</summary>
    public static IReadOnlyDictionary<Wmi2FanMode, byte> FanModeValues { get; } = new Dictionary<Wmi2FanMode, byte>
    {
        [Wmi2FanMode.Auto] = 0x0D,
        [Wmi2FanMode.Silent] = 0x1D,
    }.ToFrozenDictionary();

    /// <summary>The mode a standard performance byte stands for; null for any other byte.</summary>
    public static PerformanceMode? StandardModeOf(byte value) =>
        StandardModes.TryGetValue(value, out var mode) ? mode : null;

    /// <summary>A charge limit byte the ceiling may write: the enable bit and 50-100 %.</summary>
    public static bool IsChargeLimitByte(byte value) =>
        (value & ChargeLimitEnableMask) != 0
        && (value & ~ChargeLimitEnableMask) is >= MinChargeLimitPercent and <= MaxChargeLimitPercent;

    /// <summary>A charge limit byte that may be written back: the enable bit and 10-100 %.</summary>
    public static bool IsRestorableChargeLimitByte(byte value) =>
        (value & ChargeLimitEnableMask) != 0
        && (value & ~ChargeLimitEnableMask) is >= MinRestoreChargeLimitPercent and <= MaxChargeLimitPercent;

    /// <summary>True when <paramref name="value"/> is the exception byte the code allows for <paramref name="mode"/>.</summary>
    public static bool IsPerformanceException(PerformanceMode mode, byte value) =>
        PerformanceExceptions.TryGetValue(mode, out var allowed) && allowed == value;
}
