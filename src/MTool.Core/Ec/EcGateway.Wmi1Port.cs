using MTool.Core.Device;
using MTool.Core.Localization;
using MTool.Core.Resources;
using MTool.Core.Settings;
using static MTool.Core.Localization.UserAndLogText;

namespace MTool.Core.Ec;

/// <summary>
/// Cooler Boost and the charge limit of a listed WMI1 laptop (CLAUDE.md, "Deneysel yazma"; plan asama17, 17c). The raw
/// port races Windows' own EC driver, so it is used only for the user's click, for one setting at a time, and everything
/// that matters and that WMI can read is read before the first port access and compared after the last one, also when
/// nothing was written. If the port changed anything else, the laptop's own bytes go back through WMI, the port is not
/// used again and every later write of the session is refused. Thresholds are never written, not even then.
/// </summary>
public sealed partial class EcGateway
{
    private const int AgreeingReadAttempts = 3;

    private bool _wmi1PortTested; // only touched inside a worker operation

    /// <summary>Experimental Cooler Boost and charge limit writes can be made in this session.</summary>
    public bool IsWmi1PortAvailable => _wmi1 is { PortAvailable: true, PortPreState: not null };

    public Task<Wmi1PortResult> ApplyWmi1PortAsync(Wmi1PortChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var what = change.Describe();
        if (_wmi1 is not { } setup || !IsWmi1PortAvailable)
        {
            return Task.FromResult(Wmi1PortReject(what, Say(nameof(CoreStrings.Write_PortRefused), what)));
        }

        return Wmi1PortRules.Target(change, setup.Group) is { } target
            ? RunWmi1PortAsync(what, restoring: false, target, cancellationToken)
            : Task.FromResult(Wmi1PortReject(what, Say(nameof(CoreStrings.Write_ValueNotAllowed))));
    }

    /// <summary>
    /// The port's part of "back to before M-Tool": each register M-Tool changed, one after the other, also when one of them
    /// is refused. Null when there is none. The result is the first one that did not go back, or else the last.
    /// </summary>
    public async Task<Wmi1PortResult?> RevertWmi1PortAsync(CancellationToken cancellationToken = default)
    {
        if (_wmi1 is not { PortPreState: { } storeOf } setup)
        {
            return null;
        }

        var results = new List<Wmi1PortResult>();
        foreach (var register in Wmi1PortRules.Registers(setup.Group.ChargeLimit).Reverse())
        {
            // Without the port only the charge limit is worth telling: a restart turns Cooler Boost off.
            if (storeOf(register).Exists && (setup.PortAvailable || register == Wmi1PortRules.ChargeLimitRegister))
            {
                results.Add(await RevertOneAsync(register, setup, storeOf(register), cancellationToken).ConfigureAwait(false));
            }
        }

        return results.Count == 0
            ? null
            : (results.Find(r => r.Outcome.Status != WriteStatus.Applied) ?? results[^1]) with
            {
                State = results[^1].State,
                Wrote = results.Exists(r => r.Wrote),
            };
    }

    private Task<Wmi1PortResult> RevertOneAsync(byte register, Wmi1GatewaySetup setup, PreStateStore store, CancellationToken cancellationToken)
    {
        var what = register == Wmi1PortRules.ChargeLimitRegister ? "Charge limit (before M-Tool)" : "Cooler Boost (before M-Tool)";
        try
        {
            return LoadWmi1Snapshot(setup, store) is { } saved
                ? RunWmi1PortAsync(what, restoring: true, new RegisterWrite(register, saved[register]), cancellationToken)
                : Task.FromResult(Wmi1PortReject(what, Say(nameof(CoreStrings.Write_Locked), Say(nameof(CoreStrings.Write_LockNoBackup)))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SafeLog(log => log.Error($"{what}: {store.FilePath} could not be read", ex));
            return Task.FromResult(Wmi1PortReject(what, Say(nameof(CoreStrings.Write_Locked), Say(nameof(CoreStrings.Write_LockNoBackup)))));
        }
    }

    /// <summary>What one run did at the port, for the recovery.</summary>
    private sealed class PortRun
    {
        /// <summary>The register that was written (the test counts), and what it held; null while nothing was.</summary>
        public RegisterWrite? Before { get; set; }

        /// <summary>A value that did not hold; null while none failed.</summary>
        public UserAndLogText? Mismatch { get; set; }

        /// <summary>The write under way, or the last one that changed something; null before it is sent.</summary>
        public RegisterWrite? Current { get; set; }

        /// <summary>What was written, for the session's record; null while nothing was.</summary>
        public EcWriteTracer? Trace { get; set; }
    }

    private async Task<Wmi1PortResult> RunWmi1PortAsync(string what, bool restoring, RegisterWrite target, CancellationToken cancellationToken)
    {
        if (_wmi1 is not { PortAvailable: true, PortPreState: { } storeOf } setup)
        {
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_PortRefused), what));
        }

        if (Volatile.Read(ref _wmi1LockReason) is { } reason)
        {
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_Locked), reason));
        }

        try
        {
            return await _worker.RunWriteAsync(ec => Wmi1PortLocked(WithRetry(ec), setup, storeOf(target.Register), what, restoring, target), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Wmi1PortLocked handles every failure from its first write on, so nothing changed.
            SafeLog(log => log.Error($"{what}: EC access failed before writing", ex));
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_Unreachable), ex.ForUserAndLog()));
        }
    }

    private Wmi1PortResult Wmi1PortLocked(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, PreStateStore store, string what, bool restoring, RegisterWrite target)
    {
        // A change queued before another one failed must not run on the EC that just failed.
        if (Volatile.Read(ref _wmi1LockReason) is { } reason)
        {
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_Locked), reason));
        }

        // All of this over WMI: a laptop that does not look right never sees the port.
        var watched = PortWriteGuard.Snapshot(ec);
        var auto = setup.Group.FanModes[FanMode.Auto];
        if (Wmi1WriteCeiling.Registers.Where(r => !Wmi1LayoutCheck.Fits(r, watched[r], auto)).ToArray() is [var odd, ..])
        {
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_OutsideLayout), new RegisterWrite(odd, watched[odd])));
        }

        if (EnsureWmi1PreState(ec, setup) is null)
        {
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_Locked), Say(nameof(CoreStrings.Write_LockNoBackup))));
        }

        var run = new PortRun();
        try
        {
            return Wmi1PortGuarded(ec, setup, store, what, restoring, target, watched, run);
        }
        finally
        {
            if (run.Trace is { } trace)
            {
                Report(setup, trace);
            }
        }
    }

    private Wmi1PortResult Wmi1PortGuarded(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, PreStateStore store, string what, bool restoring, RegisterWrite target,
        IReadOnlyDictionary<byte, byte> watched, PortRun run)
    {
        try
        {
            var result = UseWmi1Port(ec, setup, store, what, restoring, target, watched, run);
            var disturbance = PortWriteGuard.Check(ec, watched);
            return result is not null && !disturbance.Any
                ? result
                : Wmi1PortFail(
                    ec, setup, what, watched, run, disturbance,
                    run.Mismatch ?? Say(run.Before is null ? nameof(CoreStrings.Write_PortReadDisturbed) : nameof(CoreStrings.Write_OthersChanged)),
                    exception: null);
        }
        catch (Exception ex)
        {
            var disturbance = PortWriteGuard.Check(ec, watched);
            if (run.Before is null && !disturbance.Any)
            {
                throw; // nothing was written and nothing changed
            }

            return Wmi1PortFail(ec, setup, what, watched, run, disturbance, ex.ForUserAndLog(), ex);
        }
    }

    /// <summary>Every port access of a change. Null when a value did not hold (<see cref="PortRun.Mismatch"/>); the caller recovers.</summary>
    private Wmi1PortResult? UseWmi1Port(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, PreStateStore store, string what, bool restoring, RegisterWrite target,
        IReadOnlyDictionary<byte, byte> watched, PortRun run)
    {
        var port = Wmi1PortRules.Registers(setup.Group.ChargeLimit).ToDictionary(r => r, r => ReadAgreeing(ec, r));
        var state = StateOf(port);
        if (!port.TryGetValue(target.Register, out var current))
        {
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_ValueNotAllowed)), state);
        }

        if (!Wmi1PortRules.Fits(target.Register, current))
        {
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_OutsideLayout), new RegisterWrite(target.Register, current)), state);
        }

        // The second gate: the planner's byte is checked again, whoever made it.
        var write = Wmi1PortRules.Over(target, current);
        if (!Wmi1PortRules.IsAllowed(write, current, restoring))
        {
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_ValueNotAllowed)), state);
        }

        if (Wmi1PortRules.Holds(target, current))
        {
            return new Wmi1PortResult(
                new WriteOutcome(WriteStatus.Applied, [write], Say(nameof(CoreStrings.Write_AlreadySet)).Text, IsExperimental: true), state, Wrote: false);
        }

        if (!EnsureWmi1PortPreState(setup, store, new RegisterWrite(target.Register, current)))
        {
            return Wmi1PortReject(what, Say(nameof(CoreStrings.Write_Locked), Say(nameof(CoreStrings.Write_LockNoBackup))), state);
        }

        SafeLog(log => log.Info($"WRITE-WMI1-PORT {what}: {write} (experimental, {setup.Firmware.Version}, was {Shown(port)})"));
        run.Before = new RegisterWrite(target.Register, current);
        run.Trace = new EcWriteTracer(watched.Append(KeyValuePair.Create(target.Register, current)).ToDictionary(), [write]);
        if (!_wmi1PortTested)
        {
            if (!WritePortVerified(ec, run.Before, restoring: true, sending: () => run.Current = run.Before))
            {
                run.Mismatch = Say(nameof(CoreStrings.Write_ReadBackDiffers), run.Before);
                return null;
            }

            _wmi1PortTested = true;
            run.Trace.Mark(run.Before, EcReadBack.Ok);
            run.Current = null;
            SafeLog(log => log.Info($"WMI1 port write test passed ({run.Before})."));
        }

        // Read once more at the end: MSI's software may set a value back right after the write.
        var held = WritePortVerified(ec, target, restoring, sending: () => run.Current = write);
        var last = held ? ec.Read(target.Register) : current;
        if (!held || !Wmi1PortRules.Holds(target, last))
        {
            SafeLog(log => log.Warn($"{write}: {(held ? $"held at first, then read 0x{last:X2}" : "did not hold")}."));
            run.Mismatch = Say(nameof(CoreStrings.Write_ReadBackDiffers), write);
            return null;
        }

        SafeLog(log => log.Info($"{what}: applied and verified."));
        run.Trace.Mark(write, EcReadBack.Ok);
        port[target.Register] = last;
        return new Wmi1PortResult(
            new WriteOutcome(WriteStatus.Applied, [write], Say(nameof(CoreStrings.Write_Applied)).Text, IsExperimental: true), StateOf(port), Wrote: true);
    }

    private static PortState StateOf(IReadOnlyDictionary<byte, byte> port) =>
        new(port[Wmi1PortRules.CoolerBoostRegister], port.GetValueOrDefault(Wmi1PortRules.ChargeLimitRegister));

    /// <summary>Each attempt starts from a fresh read, so the other bits are never written back stale.</summary>
    /// <param name="sending">Called right before each write: until then nothing has reached the laptop.</param>
    private bool WritePortVerified(IEcWritableRegisters ec, RegisterWrite target, bool restoring, Action? sending = null)
    {
        for (var attempt = 1; attempt <= WriteAttempts; attempt++)
        {
            var current = ReadAgreeing(ec, target.Register);
            var write = Wmi1PortRules.Over(target, current);
            if (!Wmi1PortRules.IsAllowed(write, current, restoring))
            {
                SafeLog(log => log.Warn($"0x{target.Register:X2} now holds 0x{current:X2}; {write} not written."));
                return false;
            }

            sending?.Invoke();
            ec.Write(write.Register, write.Value);
            var actual = ec.Read(write.Register);
            if (Wmi1PortRules.Holds(target, actual))
            {
                return true;
            }

            SafeLog(log => log.Warn($"{write}: read back 0x{actual:X2} (attempt {attempt}/{WriteAttempts})."));
        }

        return false;
    }

    /// <summary>Two reads in a row that agree, so a byte garbled by a race is never the base of a write or a backup.</summary>
    private static byte ReadAgreeing(IEcRegisters ec, byte register)
    {
        for (var attempt = 1; attempt <= AgreeingReadAttempts; attempt++)
        {
            var (first, second) = (ec.Read(register), ec.Read(register));
            if (first == second)
            {
                return first;
            }
        }

        throw new EcAccessException($"0x{register:X2} read differently {AgreeingReadAttempts} times in a row.");
    }

    /// <summary>
    /// Locks first. What the port disturbed goes back through WMI; the port's own register goes back only when nothing was
    /// disturbed, because a port that changes other registers must not be used again. Logs last.
    /// </summary>
    private Wmi1PortResult Wmi1PortFail(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, string what, IReadOnlyDictionary<byte, byte> watched, PortRun run,
        PortDisturbance disturbance, UserAndLogText reason, Exception? exception)
    {
        Volatile.Write(ref _wmi1LockReason, Say(nameof(CoreStrings.Write_LockAfterFailure), what, reason));
        if (run.Current is { } current)
        {
            run.Trace?.Mark(current, run.Mismatch is null ? EcReadBack.Failed : EcReadBack.Differs);
        }

        var portBack = run.Before is null;
        if (run.Before is { } old && !disturbance.Any)
        {
            portBack = TryPutPortBack(ec, old);
            disturbance = PortWriteGuard.Check(ec, watched);
        }

        var othersBack = !disturbance.Any || TryRepairWatched(ec, setup, watched, disturbance);
        var left = portBack ? Plain("") : Say(nameof(CoreStrings.Write_PortLeft), what);
        var details = Join(' ', new[] { reason, disturbance.Describe(), left }.Where(t => t.Text.Length > 0));
        SafeLog(log => log.Error(
            $"{what}: port write failed, experimental writes locked for this session. {details.Log} "
            + $"Port register {(run.Before is null ? "not written" : portBack ? $"back to {run.Before}" : $"NOT back to {run.Before}")}; "
            + $"other registers {(othersBack ? "as before" : "NOT all as before")}.",
            exception));
        return new Wmi1PortResult(
            new WriteOutcome(
                portBack && othersBack ? WriteStatus.FailedRecovered : WriteStatus.FailedUnrecovered, run.Before is { } planned ? [planned] : [],
                Say(nameof(CoreStrings.Write_Failed), details).Text, IsExperimental: true),
            State: null, Wrote: false);
    }

    private bool TryPutPortBack(IEcWritableRegisters ec, RegisterWrite old)
    {
        try
        {
            return Wmi1PortRules.Holds(old, ReadAgreeing(ec, old.Register)) || WritePortVerified(ec, old, restoring: true);
        }
        catch (Exception ex)
        {
            SafeLog(log => log.Error($"Recovery: could not write {old} back", ex));
            return false;
        }
    }

    /// <summary>
    /// The laptop's own speeds and modes, over WMI. A threshold is never written; when one changed, or a byte cannot go
    /// back, the fan mode goes to auto, where the laptop runs the fan.
    /// </summary>
    private bool TryRepairWatched(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, IReadOnlyDictionary<byte, byte> watched, PortDisturbance disturbance)
    {
        var changedSpeeds = disturbance.Changes.Where(c => ExperimentalFanTable.IsSpeedRegister(c.Register)).ToArray();
        var thresholdChanged = disturbance.Unreadable
            || disturbance.Changes.Any(c => EcWriteRules.IsFanTable(c.Register) && !ExperimentalFanTable.IsSpeedRegister(c.Register));
        var results = PutSpeedsBack(ec, changedSpeeds, watched)
            .Concat(Wmi1WriteRules.Restore(watched, setup.Group).Select(w => PutBack(ec, w, watched[w.Register])))
            .ToArray();
        if (thresholdChanged || results.Contains(PutBackResult.Failed))
        {
            var auto = new RegisterWrite(Wmi1WriteCeiling.FanModeRegister, setup.Group.FanModes[FanMode.Auto]);
            SafeLog(log => log.Warn($"Recovery: auto fan mode {(PutBack(ec, auto, before: null) == PutBackResult.Failed ? "NOT set" : "set")}."));
            return false;
        }

        return results.All(r => r == PutBackResult.Old);
    }

    /// <summary>The register from before M-Tool's first change of it, saved now if there was no file; false when there is no usable copy.</summary>
    private bool EnsureWmi1PortPreState(Wmi1GatewaySetup setup, PreStateStore store, RegisterWrite current)
    {
        try
        {
            if (!store.Exists)
            {
                store.SaveIfMissing(new PreMToolState(
                    setup.Firmware.Version, setup.Firmware.Date, (setup.Now ?? (() => DateTimeOffset.Now))(),
                    [new RegisterValue(current.Register, current.Value)]));
                SafeLog(log => log.Info($"From before M-Tool saved: {current}."));
            }

            return LoadWmi1Snapshot(setup, store) is not null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SafeLog(log => log.Error($"Could not save {current} from before M-Tool; the write was refused", ex));
            return false;
        }
    }

    private Wmi1PortResult Wmi1PortReject(string what, UserAndLogText reason, PortState? state = null) =>
        new(Wmi1Reject(what, [], reason), state, Wrote: false);
}
