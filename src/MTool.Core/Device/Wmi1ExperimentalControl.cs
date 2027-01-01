using System.Globalization;
using MTool.Core.Device.Config;
using MTool.Core.Ec;
using MTool.Core.Localization;
using MTool.Core.Profiles;
using MTool.Core.Resources;

namespace MTool.Core.Device;

/// <summary>
/// <see cref="IP65Control"/> for a listed WMI1 laptop that is not the P65 (CLAUDE.md, "Deneysel yazma"; plan
/// asama17): it reads like the P65 and writes the performance mode, the fan mode, the fan speeds and, with PawnIO, Cooler
/// Boost and the charge limit through the experimental gateway. Those two are read only with the user's first change of
/// one of them: no window, refresh or start ever uses the raw port on a laptop nobody has tried it on.
/// Everything else is refused here, and <see cref="ApplyDesiredAsync"/> writes nothing: on these laptops only the
/// user's own click writes, never a start, a wake or a change of power source.
/// </summary>
public sealed class Wmi1ExperimentalControl(
    EcWorker worker, EcGateway gateway, DeviceLayout layout, FirmwareInfo firmware, DeviceMatch? match, bool confirmed, bool readOnly,
    IAppLog log, EcAccessRetry? retry = null) : IP65Control, IExperimentalControl
{
    private readonly EcAccessRetry _retry = retry ?? EcAccessRetry.Default;
    private readonly Lock _portLock = new();
    private volatile bool _readOnly = readOnly;
    private PortState? _port; // under _portLock, like _wakes
    private int _wakes;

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
                firmware, reason is null ? WriteMode.Enabled : WriteMode.Locked, reason, gateway.IsWmi1PortAvailable, layout.Capabilities, match,
                layout.DisplayName, new ExperimentalAccess(_readOnly, confirmed));
        }
    }

    /// <summary>As the last change left them; null until the first one, after a wake and after a failure.</summary>
    public PortState? CachedPortState
    {
        get
        {
            lock (_portLock)
            {
                return _port;
            }
        }
    }

    /// <summary>Call on wake: what this laptop keeps in sleep was never measured, so both become unknown. Never uses the port.</summary>
    public Task ForgetPortStateAsync()
    {
        lock (_portLock)
        {
            (_port, _wakes) = (null, _wakes + 1);
        }

        return Task.CompletedTask;
    }

    public Task<SensorSnapshot> ReadSensorsAsync(CancellationToken cancellationToken = default) =>
        worker.RunAsync(ec => new P65Device(ec, layout).ReadSensors(), cancellationToken);

    public Task<KeyboardBacklightState?> ReadKeyboardBacklightAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<KeyboardBacklightState?>(null);

    /// <remarks><paramref name="portUse"/> changes nothing: Cooler Boost and the charge limit always come from <see cref="CachedPortState"/>.</remarks>
    public async Task<ControlState> ReadControlStateAsync(PortUse portUse, CancellationToken cancellationToken = default)
    {
        var state = await worker.RunRetryingAsync(ec => new P65Device(ec, layout).ReadControlState(), _retry, log.Warn, cancellationToken)
            .ConfigureAwait(false);
        return state with { Port = CachedPortState };
    }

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
        WriteAsync(async () =>
        {
            var modes = await gateway.RevertWmi1Async(cancellationToken).ConfigureAwait(false);
            if (modes.Status != WriteStatus.Applied)
            {
                return modes;
            }

            var port = await PortAsync(() => gateway.RevertWmi1PortAsync(cancellationToken)).ConfigureAwait(false);
            return port switch
            {
                // The modes did go back: say so next to what did not.
                { Outcome.Status: WriteStatus.Rejected } => port.Outcome with { Message = $"{modes.Message} {port.Outcome.Message}" },
                { Wrote: true } or { Outcome.Status: not WriteStatus.Applied } => port.Outcome,
                _ => modes,
            };
        });

    /// <summary>Refused: a P65 profile brings its own thresholds. <see cref="SetFanSpeedsAsync"/> is this path's curve.</summary>
    public Task<WriteOutcome> ApplyFanProfileAsync(FanProfile profile, CancellationToken cancellationToken = default) => NotHere(EcMap.CpuFan.SpeedsStart);

    public Task<WriteOutcome> SetCoolerBoostAsync(bool on, CancellationToken cancellationToken = default) =>
        SetPortAsync(new Wmi1PortChange.CoolerBoost(on), cancellationToken);

    public Task<WriteOutcome> SetChargeLimitAsync(int percent, CancellationToken cancellationToken = default) =>
        SetPortAsync(new Wmi1PortChange.ChargeLimit(percent), cancellationToken);

    public Task<WriteOutcome> SetKeyboardBacklightAsync(int level, CancellationToken cancellationToken = default) => NotHere(EcMap.KeyboardBacklight);

    public Task<IReadOnlyList<WriteOutcome>> ApplyDesiredAsync(
        DesiredState desired, ProfileCatalog catalog, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<WriteOutcome>>([]);

    private Task<WriteOutcome> SetPortAsync(Wmi1PortChange change, CancellationToken cancellationToken) =>
        WriteAsync(async () => (await PortAsync(async () => await gateway.ApplyWmi1PortAsync(change, cancellationToken).ConfigureAwait(false))
            .ConfigureAwait(false))!.Outcome);

    /// <summary>Keeps what the run read; without that both are unknown again. A wake meanwhile wins.</summary>
    private async Task<Wmi1PortResult?> PortAsync(Func<Task<Wmi1PortResult?>> run)
    {
        int wakes;
        lock (_portLock)
        {
            wakes = _wakes;
        }

        var result = await run().ConfigureAwait(false);
        lock (_portLock)
        {
            if (result is not null && wakes == _wakes)
            {
                _port = result.State;
            }
        }

        return result;
    }

    private Task<WriteOutcome> WriteAsync(Func<Task<WriteOutcome>> write) =>
        _readOnly
            ? Task.FromResult(Rejected(Text(nameof(CoreStrings.Write_Locked), Text(nameof(CoreStrings.Write_LockReadOnly)))))
            : write();

    private static Task<WriteOutcome> NotHere(byte register) => Task.FromResult(Rejected(Text(nameof(CoreStrings.Rule_NotWritable), register)));

    private static WriteOutcome Rejected(string message) => new(WriteStatus.Rejected, [], message, IsExperimental: true);

    private static string Text(string key, params object?[] args) => CoreText.Get(key, CultureInfo.CurrentUICulture, args);
}
