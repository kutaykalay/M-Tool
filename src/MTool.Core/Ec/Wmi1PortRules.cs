using System.Globalization;
using MTool.Core.Device;
using MTool.Core.Device.Config;

namespace MTool.Core.Ec;

/// <summary>A setting of a WMI1 laptop that only the raw port reaches.</summary>
public abstract record Wmi1PortChange
{
    private Wmi1PortChange()
    {
    }

    /// <summary>For the log and a lock reason, worded like the P65's plans.</summary>
    public abstract string Describe();

    public sealed record CoolerBoost(bool On) : Wmi1PortChange
    {
        public override string Describe() => $"Cooler Boost: {(On ? "on" : "off")}";
    }

    public sealed record ChargeLimit(int Percent) : Wmi1PortChange
    {
        public override string Describe() => $"Charge limit: {Percent.ToString(CultureInfo.InvariantCulture)}%";
    }
}

/// <param name="State">Both registers as the laptop holds them now; null when they were not read, or a port access failed.</param>
/// <param name="Wrote">The setting was changed; false when it was already there.</param>
public sealed record Wmi1PortResult(WriteOutcome Outcome, PortState? State, bool Wrote);

/// <summary>
/// The only two registers an experimental write may reach through the raw port, and their values, fixed in code
/// (CLAUDE.md, "Deneysel yazma"; plan asama17, 17c). Pure. Own literals: a change to the P65's rules must not move them.
/// </summary>
public static class Wmi1PortRules
{
    public const byte CoolerBoostRegister = 0x98;
    public const byte ChargeLimitRegister = 0xEF;
    public const int MinChargeLimitPercent = 50;
    public const int MaxChargeLimitPercent = 100;

    /// <summary>A lower limit is only ever written back, as on WMI2.</summary>
    public const int MinRestoreChargeLimitPercent = 10;

    private const byte CoolerBoostBit = 0x80;
    private const byte ChargeLimitEnableBit = 0x80;

    /// <summary>The port registers this laptop has; 0xEF is not even read where msi-ec lists no charge limit.</summary>
    public static IReadOnlyList<byte> Registers(bool chargeLimit) =>
        chargeLimit ? [CoolerBoostRegister, ChargeLimitRegister] : [CoolerBoostRegister];

    /// <summary>The bits a write sets and a read-back compares; the low bits of 0x98 are not Cooler Boost.</summary>
    public static byte MaskOf(byte register) => register == CoolerBoostRegister ? CoolerBoostBit : (byte)0xFF;

    /// <summary>The register and the bits under its mask; null for a change this laptop or the ceiling does not have.</summary>
    public static RegisterWrite? Target(Wmi1PortChange change, Wmi1Group group) => change switch
    {
        Wmi1PortChange.CoolerBoost { On: var on } => new RegisterWrite(CoolerBoostRegister, on ? CoolerBoostBit : (byte)0),
        Wmi1PortChange.ChargeLimit { Percent: >= MinChargeLimitPercent and <= MaxChargeLimitPercent } charge when group.ChargeLimit =>
            new RegisterWrite(ChargeLimitRegister, (byte)(ChargeLimitEnableBit | charge.Percent)),
        _ => null,
    };

    /// <summary>The whole byte to write: the target's bits over the others the register holds now.</summary>
    public static RegisterWrite Over(RegisterWrite target, byte current)
    {
        var mask = MaskOf(target.Register);
        return target with { Value = (byte)((current & ~mask) | (target.Value & mask)) };
    }

    public static bool Holds(RegisterWrite target, byte current) => ((target.Value ^ current) & MaskOf(target.Register)) == 0;

    /// <summary>A byte of known meaning: any for 0x98; the enable bit and 10-100 % for 0xEF (0x00 is not known, as on WMI2).</summary>
    public static bool Fits(byte register, byte value) => register switch
    {
        CoolerBoostRegister => true,
        ChargeLimitRegister => IsLimit(value, MinRestoreChargeLimitPercent),
        _ => false,
    };

    /// <summary>The byte-level gate, whoever made the write.</summary>
    /// <param name="current">What the register holds, read right before.</param>
    /// <param name="restoring">Writing back what the laptop held before: a limit of 10-49 % may go back too.</param>
    public static bool IsAllowed(RegisterWrite write, byte current, bool restoring) => write.Register switch
    {
        CoolerBoostRegister => ((write.Value ^ current) & ~CoolerBoostBit & 0xFF) == 0,
        ChargeLimitRegister => Fits(ChargeLimitRegister, current)
            && IsLimit(write.Value, restoring ? MinRestoreChargeLimitPercent : MinChargeLimitPercent),
        _ => false,
    };

    private static bool IsLimit(byte value, int minPercent)
    {
        var percent = value & ~ChargeLimitEnableBit;
        return (value & ChargeLimitEnableBit) != 0 && percent >= minPercent && percent <= MaxChargeLimitPercent;
    }
}
