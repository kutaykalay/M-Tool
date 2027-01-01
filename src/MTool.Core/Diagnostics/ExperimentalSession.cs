using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;

namespace MTool.Core.Diagnostics;

/// <summary>A switch of experimental control, on WMI1 and WMI2 laptops alike.</summary>
public enum ExperimentalFeature
{
    CoolerBoost,
    PerformanceMode,
    ChargeLimit,
    FanMode,
    FanSpeeds,
}

/// <summary>The user's answer in the "Send EC data" preview: did the switch do what it says?</summary>
public enum ExperimentalAnswer
{
    Worked,
    NotWorked,
    NotTried,
}

public enum ExperimentalFan
{
    Cpu,
    Gpu,
}

/// <summary>One write that reached the EC, and how it read back.</summary>
public abstract record ExperimentalWrite(ExperimentalFeature Feature, EcReadBack ReadBack)
{
    /// <summary>False for a write of what was already there (the write-path test): nothing the user could see.</summary>
    public abstract bool Changed { get; }
}

/// <summary>One register: the byte before and the byte written.</summary>
public sealed record ExperimentalWriteRecord(ExperimentalFeature Feature, byte Before, byte After, EcReadBack ReadBack)
    : ExperimentalWrite(Feature, ReadBack)
{
    public override bool Changed => Before != After;
}

/// <summary>One fan's seven speeds, idle first, in percent with a space between them: "0 40 48 56 64 72 80".</summary>
public sealed record ExperimentalSpeedsRecord(ExperimentalFan Fan, string Before, string After, EcReadBack ReadBack)
    : ExperimentalWrite(ExperimentalFeature.FanSpeeds, ReadBack)
{
    public override bool Changed => Before != After;
}

public sealed record ExperimentalFeedback(ExperimentalFeature Feature, ExperimentalAnswer Answer);

/// <summary>The bytes that said the laptop is laid out as M-Tool expects, in the order they are sent.</summary>
public sealed record ExperimentalLayout(WmiInterface Interface, bool Verified, IReadOnlyList<RegisterWrite> Bytes)
{
    /// <summary>The session's layout check.</summary>
    public static ExperimentalLayout Of(Wmi2LayoutResult layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var status = layout.Status;
        return new ExperimentalLayout(WmiInterface.Wmi2, layout.Verified, Array.AsReadOnly<RegisterWrite>(
        [
            new(Wmi2WriteCeiling.PerformanceRegister, status.PerformanceRaw),
            new(Wmi2WriteCeiling.FanModeRegister, status.FanModeRaw),
            new(Wmi2WriteCeiling.ChargeLimitRegister, status.ChargeRaw),
            new(Wmi2WriteCeiling.CoolerBoostRegister, status.CoolerBoostRaw),
        ]));
    }

    /// <summary>
    /// Both mode registers as they were right before a WMI1 write: that path writes nothing unless they fit. The two
    /// registers behind the raw port are not part of it.
    /// </summary>
    public static ExperimentalLayout OfWmi1(IReadOnlyDictionary<byte, byte> before)
    {
        ArgumentNullException.ThrowIfNull(before);
        return new ExperimentalLayout(
            WmiInterface.Wmi1, Verified: true, [.. Wmi1WriteCeiling.Registers.Select(r => new RegisterWrite(r, before[r]))]);
    }
}

/// <summary>
/// What experimental control did in this session, for the EC data submission (plans asama15 15a-2, 15c-6, asama17 17d).
/// Kept in memory only (<see cref="ExperimentalWriteJournal"/>); writes happen only on a listed firmware family.
/// </summary>
/// <param name="Firmware">The running firmware control opened for.</param>
/// <param name="Writes">Oldest first, at most <see cref="ExperimentalWriteJournal.MaxWrites"/>.</param>
/// <param name="ExactFirmware">The full firmware string was seen before, not only its family.</param>
/// <param name="Feedback">The preview's answers; empty until the user answers.</param>
public sealed record ExperimentalSession(
    string Firmware,
    ExperimentalLayout Layout,
    IReadOnlyList<ExperimentalWrite> Writes,
    IReadOnlyList<ExperimentalFeedback> Feedback,
    bool ExactFirmware = true)
{
    /// <summary>
    /// One question per feature a write changed, in the order first written. A write of the byte the register already
    /// held (the write-path test) changes nothing the user could see, so it asks nothing.
    /// </summary>
    public IReadOnlyList<ExperimentalFeature> Questions =>
        Writes.Where(w => w.Changed).Select(w => w.Feature).Distinct().ToList().AsReadOnly();
}
