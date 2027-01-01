using MTool.Core.Ec;
using MTool.Core.Profiles;

namespace MTool.Core.Device;

public enum WriteMode
{
    Enabled,
    DryRun,
    Locked,
}

/// <param name="Firmware">Null when it could not be read.</param>
/// <param name="LockReason">Why writes are refused; null unless <see cref="WriteMode.Locked"/>.</param>
/// <param name="PortFeaturesAvailable">Cooler Boost and the charge limit can be read and written (the raw port is open).</param>
/// <param name="Capabilities">The controls the session's device record has; the UI hides the others.</param>
/// <param name="Match">Which device record the firmware matched; informational, writes still follow <see cref="FirmwareInfo.IsSupported"/>.</param>
/// <param name="ExperimentalRecord">The record's name when the values are read with an unverified (draft) record; null otherwise.</param>
/// <param name="Experimental">Where experimental control stands; null on the P65 and on a laptop that is not listed.</param>
public sealed record DeviceAccess(
    FirmwareInfo? Firmware,
    WriteMode WriteMode,
    string? LockReason,
    bool PortFeaturesAvailable,
    DeviceCapabilities Capabilities,
    Config.DeviceMatch? Match = null,
    string? ExperimentalRecord = null,
    ExperimentalAccess? Experimental = null);

/// <param name="ReadOnly">The user chose to only read.</param>
/// <param name="Confirmed">An owner of this model reported that the controls work: the window no longer calls them experimental.</param>
public sealed record ExperimentalAccess(bool ReadOnly, bool Confirmed);

/// <summary>What only the experimental control of a listed WMI1 laptop has.</summary>
public interface IExperimentalControl
{
    /// <summary>True refuses every write until it is false again; nothing is written by changing it.</summary>
    bool ReadOnly { get; set; }

    /// <summary>The laptop's fan curves for the curve window: read when it opens and after a write, never periodically.</summary>
    /// <exception cref="EcAccessException">The laptop could not be read.</exception>
    Task<FanSpeedTable> ReadFanTableAsync(CancellationToken cancellationToken = default);

    /// <summary>Sets the fan speeds on the laptop's own thresholds and turns them on; the thresholds are never written.</summary>
    Task<WriteOutcome> SetFanSpeedsAsync(FanSpeeds speeds, CancellationToken cancellationToken = default);

    /// <summary>The fan speeds from before M-Tool's first write, with the fan mode on auto.</summary>
    Task<WriteOutcome> RestoreFanSpeedsAsync(CancellationToken cancellationToken = default);

    /// <summary>The fan speeds and both modes back to what they were before M-Tool's first write.</summary>
    Task<WriteOutcome> RevertAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Everything the UI may do with the laptop. No register addresses, no write plans: every write
/// still goes through <see cref="EcGateway"/>. Writes never throw for EC trouble; they report it
/// in the <see cref="WriteOutcome"/>.
/// </summary>
public interface IP65Control
{
    /// <summary>Current state; a failed write turns it to <see cref="WriteMode.Locked"/>.</summary>
    DeviceAccess Access { get; }

    /// <summary>One attempt, no retry: a poll that hits a silent EC period throws and is skipped.</summary>
    Task<SensorSnapshot> ReadSensorsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// One register, one attempt, no retry: for following the Fn key while the window is open. Null
    /// when the model has no keyboard backlight.
    /// </summary>
    Task<KeyboardBacklightState?> ReadKeyboardBacklightAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Cooler Boost and the charge limit as the port cache holds them now: no EC access, no wait. Never older
    /// than the <see cref="ControlState.Port"/> of a read that already finished; after a wake its Cooler Boost is unknown.
    /// </summary>
    PortState? CachedPortState { get; }

    /// <summary>Rides out silent EC periods like the gateway does.</summary>
    /// <param name="portUse">
    /// <see cref="PortUse.None"/>: Cooler Boost and the charge limit come only from the cache, unknown
    /// (null) if it was never read. For refreshes right after start-up or resume, when the raw port is riskiest.
    /// </param>
    Task<ControlState> ReadControlStateAsync(PortUse portUse, CancellationToken cancellationToken = default);

    Task<WriteOutcome> ApplyFanProfileAsync(FanProfile profile, CancellationToken cancellationToken = default);

    Task<WriteOutcome> SetCoolerBoostAsync(bool on, CancellationToken cancellationToken = default);

    Task<WriteOutcome> SetPerformanceAsync(PerformanceMode mode, CancellationToken cancellationToken = default);

    Task<WriteOutcome> SetChargeLimitAsync(int percent, CancellationToken cancellationToken = default);

    Task<WriteOutcome> SetFanModeAsync(FanMode mode, CancellationToken cancellationToken = default);

    /// <summary>
    /// One write, never reapplied: the Fn key sets the backlight too, so M-Tool does not keep it.
    /// </summary>
    /// <param name="level">0 (off) to <see cref="ModeCodes.MaxKeyboardBacklightLevel"/>.</param>
    Task<WriteOutcome> SetKeyboardBacklightAsync(int level, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes every set part of <paramref name="desired"/> (fan table first) and stops at the first
    /// part that was not written (rejected or failed). One outcome per attempted part.
    /// </summary>
    Task<IReadOnlyList<WriteOutcome>> ApplyDesiredAsync(
        DesiredState desired, ProfileCatalog catalog, CancellationToken cancellationToken = default);
}
