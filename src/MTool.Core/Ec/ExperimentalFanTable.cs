using System.Globalization;
using MTool.Core.Device;
using MTool.Core.Localization;
using MTool.Core.Profiles;
using MTool.Core.Resources;
using static MTool.Core.Localization.UserAndLogText;

namespace MTool.Core.Ec;

/// <summary>The seven speeds of each fan, idle first, in percent; the thresholds stay the laptop's own.</summary>
/// <param name="Gpu">Null on a single-fan laptop, and only there.</param>
public sealed record FanSpeeds(IReadOnlyList<int> Cpu, IReadOnlyList<int>? Gpu);

/// <summary>What <see cref="ExperimentalFanTable.Judge"/> says about the speeds of a plan.</summary>
public enum FanSpeedVerdict
{
    Refused,

    /// <summary>Every speed is the laptop's own saved one: it may go back even where the rules for a new curve are stricter, but not be turned on.</summary>
    Own,

    /// <summary>The table the plan leaves behind passes the rules for a new curve.</summary>
    Safe,
}

/// <summary>
/// The fan speeds an experimental write may touch, WMI1 and WMI2 alike (CLAUDE.md, "Deneysel yazma"; plan asama17 §3).
/// Speeds only: a threshold is read, never written, because the EC keeps down thresholds M-Tool does not know.
/// On a single-fan laptop the second table is neither judged nor written; that fan follows the higher of the two.
/// </summary>
public static class ExperimentalFanTable
{
    // Own literals, not EcMap's: a change to the P65's map must not move this ceiling.
    private const byte CpuThresholds = 0x6A;
    private const byte CpuSpeeds = 0x72;
    private const byte GpuThresholds = 0x82;
    private const byte GpuSpeeds = 0x8A;
    private const int ThresholdCount = 6;
    private const int SpeedCount = 7;

    public const int MaxSpeedPercent = 100;

    /// <summary>The CPU fan's speeds, idle first.</summary>
    public static IReadOnlyList<byte> CpuSpeedRegisters { get; } = Array.AsReadOnly<byte>([.. Range(CpuSpeeds, SpeedCount)]);

    /// <summary>The second fan's speeds, idle first.</summary>
    public static IReadOnlyList<byte> GpuSpeedRegisters { get; } = Array.AsReadOnly<byte>([.. Range(GpuSpeeds, SpeedCount)]);

    /// <summary>Everything that may be written.</summary>
    public static IReadOnlyList<byte> SpeedRegisters { get; } = Array.AsReadOnly<byte>([.. CpuSpeedRegisters, .. GpuSpeedRegisters]);

    /// <summary>Both tables as they are read, in register order.</summary>
    public static IReadOnlyList<byte> Registers { get; } = Array.AsReadOnly<byte>(
    [
        .. Range(CpuThresholds, ThresholdCount), .. Range(CpuSpeeds, SpeedCount),
        .. Range(GpuThresholds, ThresholdCount), .. Range(GpuSpeeds, SpeedCount),
    ]);

    public static bool IsSpeedRegister(byte register) => SpeedRegisters.Contains(register);

    /// <summary>A speed register and a speed the ceiling allows.</summary>
    public static bool IsSpeedByte(byte register, byte value) => IsSpeedRegister(register) && value <= MaxSpeedPercent;

    /// <summary>The speed registers of the fans the laptop has, in the order they are written: the hottest step first.</summary>
    public static IReadOnlyList<byte> WriteOrder(bool singleFan) =>
        [.. Fans(singleFan).SelectMany(fan => Range(fan.Speeds, SpeedCount).Reverse())];

    /// <summary>The writes for <paramref name="speeds"/>; null when they do not fit the laptop's fans or the ceiling.</summary>
    public static IReadOnlyList<RegisterWrite>? Writes(FanSpeeds speeds, bool singleFan)
    {
        if (speeds.Gpu is null != singleFan)
        {
            return null;
        }

        var values = new Dictionary<byte, int>();
        foreach (var fan in Fans(singleFan))
        {
            var wanted = fan.Speeds == CpuSpeeds ? speeds.Cpu : speeds.Gpu!;
            if (wanted.Count != SpeedCount || wanted.Any(s => s is < 0 or > MaxSpeedPercent))
            {
                return null;
            }

            for (var i = 0; i < SpeedCount; i++)
            {
                values[(byte)(fan.Speeds + i)] = wanted[i];
            }
        }

        return [.. WriteOrder(singleFan).Select(r => new RegisterWrite(r, (byte)values[r]))];
    }

    /// <summary>The writes that put the speeds of <paramref name="table"/> back.</summary>
    public static IReadOnlyList<RegisterWrite> SpeedsOf(IReadOnlyDictionary<byte, byte> table, bool singleFan) =>
        [.. WriteOrder(singleFan).Select(r => new RegisterWrite(r, table[r]))];

    /// <summary>
    /// Whether a table read from the laptop is a fan table M-Tool could also put back: thresholds and speeds that rise,
    /// nothing over 100 %, and a fan that turns when hot. Some boards ship speeds over 100 %; those stay read-only.
    /// </summary>
    public static bool IsUsable(IReadOnlyDictionary<byte, byte> table, bool singleFan) =>
        Fans(singleFan).All(fan =>
        {
            var curve = Curve(table, fan);
            var speeds = curve.Points.Select(p => p.SpeedPercent).ToArray();
            return curve.IsPlausible()
                && speeds.All(s => s <= MaxSpeedPercent)
                && speeds.Zip(speeds.Skip(1)).All(pair => pair.First <= pair.Second)
                && speeds[^1] > 0;
        });

    /// <summary>
    /// Whether the laptop's own speeds may go back onto <paramref name="table"/>: only its thresholds are judged. Its
    /// speeds may be anything, because a curve that was cut off half-way is exactly what has to be repaired.
    /// </summary>
    public static bool CanTakeOwnSpeeds(IReadOnlyDictionary<byte, byte> table, bool singleFan) =>
        Fans(singleFan).All(fan => new FanCurve([.. Curve(table, fan).Points.Select(p => p with { SpeedPercent = 0 })]).IsPlausible());

    /// <summary>The table left behind by <paramref name="speeds"/> passes the rules for a new curve, so it may be turned on.</summary>
    public static bool IsSafeWith(IReadOnlyDictionary<byte, byte> before, IReadOnlyList<RegisterWrite> speeds, bool singleFan) =>
        Problem(After(before, speeds), singleFan) is null;

    /// <summary>Why the curves of <paramref name="table"/> may not be turned on; null when they are safe.</summary>
    internal static UserAndLogText? Problem(IReadOnlyDictionary<byte, byte> table, bool singleFan)
    {
        foreach (var fan in Fans(singleFan))
        {
            var curve = Curve(table, fan);
            if (CurveValidator.ValidateSpeeds(curve) is [var first, ..])
            {
                return Say(
                    nameof(CoreStrings.Write_CurveUnsafe),
                    fan.Name,
                    new UserAndLogText(first, CurveValidator.ValidateSpeeds(curve, CultureInfo.InvariantCulture)[0]));
            }
        }

        return null;
    }

    /// <summary>The byte-level gate for the speeds of a plan, whoever made them: the laptop's fans only, 0-100 %, and a table that is safe or its own.</summary>
    /// <param name="saved">The laptop's own table from before M-Tool.</param>
    /// <param name="before">Both tables as read right before.</param>
    public static FanSpeedVerdict Judge(
        IReadOnlyList<RegisterWrite> speeds, IReadOnlyDictionary<byte, byte> saved, IReadOnlyDictionary<byte, byte> before, bool singleFan)
    {
        var allowed = WriteOrder(singleFan);
        if (speeds.Count == 0 || speeds.Any(w => !allowed.Contains(w.Register) || !IsSpeedByte(w.Register, w.Value)))
        {
            return FanSpeedVerdict.Refused;
        }

        return IsSafeWith(before, speeds, singleFan) ? FanSpeedVerdict.Safe
            : IsUsable(saved, singleFan) && speeds.All(w => saved[w.Register] == w.Value) ? FanSpeedVerdict.Own
            : FanSpeedVerdict.Refused;
    }

    /// <summary>The registers as they will be once <paramref name="plan"/> is written.</summary>
    internal static IReadOnlyDictionary<byte, byte> After(IReadOnlyDictionary<byte, byte> before, IReadOnlyList<RegisterWrite> plan)
    {
        var planned = plan.ToDictionary(w => w.Register, w => w.Value);
        return before.ToDictionary(r => r.Key, r => planned.GetValueOrDefault(r.Key, r.Value));
    }

    /// <summary>The curves of the laptop's fans; the second is null on a single-fan laptop.</summary>
    internal static (FanCurve Cpu, FanCurve? Gpu) Curves(IReadOnlyDictionary<byte, byte> table, bool singleFan)
    {
        var fans = Fans(singleFan);
        return (Curve(table, fans[0]), singleFan ? null : Curve(table, fans[1]));
    }

    private static Fan[] Fans(bool singleFan)
    {
        var cpu = new Fan("CPU", CpuThresholds, CpuSpeeds);
        return singleFan ? [cpu] : [cpu, new Fan("GPU", GpuThresholds, GpuSpeeds)];
    }

    private static FanCurve Curve(IReadOnlyDictionary<byte, byte> table, Fan fan) => FanTableCodec.Decode(
        [.. Range(fan.Thresholds, ThresholdCount).Select(r => table[r])],
        [.. Range(fan.Speeds, SpeedCount).Select(r => table[r])]);

    private static IEnumerable<byte> Range(byte start, int count) => Enumerable.Range(start, count).Select(r => (byte)r);

    private readonly record struct Fan(string Name, byte Thresholds, byte Speeds);
}
