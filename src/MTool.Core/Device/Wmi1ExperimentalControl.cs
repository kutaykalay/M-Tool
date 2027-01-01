using System.Globalization;
using MTool.Core.Device.Config;
using MTool.Core.Ec;
using MTool.Core.Localization;
using MTool.Core.Profiles;
using MTool.Core.Resources;

namespace MTool.Core.Device;

/// <summary>
/// <see cref="IP65Control"/> for a listed WMI1 laptop that is not the P65 (CLAUDE.md, "Deneysel yazma"; plan
/// asama17): it reads like the P65 and writes the performance mode, the fan mode and the fan speeds through the experimental gateway.
/// Everything else is refused here, and <see cref="ApplyDesiredAsync"/> writes nothing: on these laptops only the
/// user's own click writes, never a start, a wake or a change of power source.
/// </summary>
public sealed class Wmi1ExperimentalControl(
    EcWorker worker, EcGateway gateway, DeviceLayout layout, FirmwareInfo firmware, DeviceMatch? match, bool confirmed, bool readOnly,
    IAppLog log, EcAccessRetry? retry = null) : IP65Control, IExperimentalControl
{
    private readonly EcAccessRetry _retry = retry ?? EcAccessRetry.Default;
    private volatile bool _readOnly = readOnly;

    public bool ReadOnly
    {
        get => _readOnly;
        set
        {
            _readOnly = value;
            log.Info($"Experimental control: {(value ? "read only" : "on")} (by the user).");
        }
    }

    public DeviceAccess Access
    {
        get
        {
            var reason = _readOnly ? Text(nameof(CoreStrings.Write_LockReadOnly)) : gateway.Wmi1LockReason;
            return new DeviceAccess(
                firmware, reason is null ? WriteMode.Enabled : WriteMode.Locked, reason, PortFeaturesAvailable: false, layout.Capabilities, match,
                layout.DisplayName, new ExperimentalAccess(_readOnly, confirmed));
        }
    }

    /// <summary>No port on this path.</summary>
    public PortState? CachedPortState => null;

    public Task<SensorSnapshot> ReadSensorsAsync(CancellationToken cancellationToken = default) =>
        worker.RunAsync(ec => new P65Device(ec, layout).ReadSensors(), cancellationToken);

    public Task<KeyboardBacklightState?> ReadKeyboardBacklightAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<KeyboardBacklightState?>(null);

    public Task<ControlState> ReadControlStateAsync(PortUse portUse, CancellationToken cancellationToken = default) =>
        worker.RunRetryingAsync(ec => new P65Device(ec, layout).ReadControlState(), _retry, log.Warn, cancellationToken);

    public Task<WriteOutcome> SetPerformanceAsync(PerformanceMode mode, CancellationToken cancellationToken = default) =>
        WriteAsync(() => gateway.ApplyWmi1Async(new Wmi1Change.Performance(mode), cancellationToken));

    public Task<WriteOutcome> SetFanModeAsync(FanMode mode, CancellationToken cancellationToken = default) =>
        WriteAsync(() => gateway.ApplyWmi1Async(new Wmi1Change.Fan(mode), cancellationToken));

    public Task<FanSpeedTable> ReadFanTableAsync(CancellationToken cancellationToken = default) => gateway.ReadFanTableAsync(cancellationToken);

    public Task<WriteOutcome> SetFanSpeedsAsync(FanSpeeds speeds, CancellationToken cancellationToken = default) =>
        WriteAsync(() => gateway.ApplyWmi1Async(new Wmi1Change.Curve(speeds), cancellationToken));

    public Task<WriteOutcome> RestoreFanSpeedsAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(() => gateway.ApplyWmi1Async(new Wmi1Change.OwnFanSpeeds(), cancellationToken));

    public Task<WriteOutcome> RevertAsync(CancellationToken cancellationToken = default) =>
        WriteAsync(() => gateway.RevertWmi1Async(cancellationToken));

    /// <summary>Refused: a P65 profile brings its own thresholds. <see cref="SetFanSpeedsAsync"/> is this path's curve.</summary>
    public Task<WriteOutcome> ApplyFanProfileAsync(FanProfile profile, CancellationToken cancellationToken = default) => NotHere(EcMap.CpuFan.SpeedsStart);

    public Task<WriteOutcome> SetCoolerBoostAsync(bool on, CancellationToken cancellationToken = default) => NotHere(EcMap.CoolerBoost);

    public Task<WriteOutcome> SetChargeLimitAsync(int percent, CancellationToken cancellationToken = default) => NotHere(EcMap.ChargeLimit);

    public Task<WriteOutcome> SetKeyboardBacklightAsync(int level, CancellationToken cancellationToken = default) => NotHere(EcMap.KeyboardBacklight);

    public Task<IReadOnlyList<WriteOutcome>> ApplyDesiredAsync(
        DesiredState desired, ProfileCatalog catalog, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<WriteOutcome>>([]);

    private Task<WriteOutcome> WriteAsync(Func<Task<WriteOutcome>> write) =>
        _readOnly
            ? Task.FromResult(Rejected(Text(nameof(CoreStrings.Write_Locked), Text(nameof(CoreStrings.Write_LockReadOnly)))))
            : write();

    private static Task<WriteOutcome> NotHere(byte register) => Task.FromResult(Rejected(Text(nameof(CoreStrings.Rule_NotWritable), register)));

    private static WriteOutcome Rejected(string message) => new(WriteStatus.Rejected, [], message, IsExperimental: true);

    private static string Text(string key, params object?[] args) => CoreText.Get(key, CultureInfo.CurrentUICulture, args);
}
