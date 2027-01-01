using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Localization;
using MTool.Core.Resources;
using MTool.Core.Settings;
using static MTool.Core.Localization.UserAndLogText;

namespace MTool.Core.Ec;

/// <summary>Everything a WMI1 experimental gateway is built from, fixed for the session.</summary>
/// <param name="Group">The running firmware's entry of the list (<see cref="Wmi1FirmwareList.GroupOf"/>).</param>
/// <param name="PreState">Where the "before M-Tool" snapshot lives (<see cref="PreStateStore.ForWmi1"/>).</param>
/// <param name="FanPreState">
/// Where the laptop's own fan table lives (<see cref="PreStateStore.ForWmi1Fans"/>), taken right before M-Tool's first curve:
/// while there is none, M-Tool never wrote a fan speed.
/// </param>
/// <param name="SingleFan">The list says this laptop has one fan: no curve is ever written to its second fan table.</param>
/// <param name="PortPreState">Where a port register from before M-Tool lives (<see cref="PreStateStore.ForWmi1Port"/>).</param>
/// <param name="PortAvailable">The raw port is open: those two can be written.</param>
/// <param name="Traced">
/// Told what every change wrote, once it is over, on the EC worker's thread: the record for "Send EC data". It changes no
/// write and its failure is only logged.
/// </param>
public sealed record Wmi1GatewaySetup(
    FirmwareInfo Firmware, Wmi1Group Group, PreStateStore PreState, PreStateStore FanPreState, Func<DateTimeOffset>? Now = null, bool SingleFan = false,
    Func<byte, PreStateStore>? PortPreState = null, bool PortAvailable = false, Action<EcWriteTrace>? Traced = null);

/// <summary>One experimental setting on a WMI1 laptop.</summary>
public abstract record Wmi1Change
{
    private Wmi1Change()
    {
    }

    /// <summary>For the log and a lock reason, worded like the P65's plans.</summary>
    public abstract string Describe();

    public sealed record Performance(PerformanceMode Mode) : Wmi1Change
    {
        public override string Describe() => $"Performance mode: {ModeNames.Of(Mode)}";
    }

    public sealed record Fan(FanMode Mode) : Wmi1Change
    {
        public override string Describe() => $"Fan mode: {ModeNames.Of(Mode)}";
    }

    /// <summary>New fan speeds on the laptop's own thresholds, and the fan mode that follows them.</summary>
    public sealed record Curve(FanSpeeds Speeds) : Wmi1Change
    {
        public override string Describe() => "Fan speeds";
    }

    /// <summary>The fan speeds from before M-Tool, and the auto fan mode.</summary>
    public sealed record OwnFanSpeeds : Wmi1Change
    {
        public override string Describe() => "Fan speeds: the laptop's own";
    }
}

/// <summary>
/// The experimental write path of WMI1 laptops other than the P65 (CLAUDE.md, "Deneysel yazma"; plan asama17).
/// Apart from the P65 path on purpose: that one's recovery writes the P65's factory fan table. One change is one
/// <see cref="EcWorker"/> operation: the snapshot, a fresh read of both mode registers that must fit the layout (and of
/// both fan tables when the change writes speeds),
/// the write-path test (once per session: a byte the laptop holds is written again), then the write and its
/// read-back. On failure the laptop's own old value is written back and every later write of the session is
/// refused; nothing is persisted. The raw port is never used here: Cooler Boost and the charge limit have their own path
/// (<see cref="ApplyWmi1PortAsync"/>).
/// </summary>
public sealed partial class EcGateway
{
    private const string PlanOnWmi1Gateway = "WMI1 experimental gateway: P65 plans are refused.";

    private readonly Wmi1GatewaySetup? _wmi1;
    private UserAndLogText? _wmi1LockReason;
    private bool _wmi1WritePathTested; // only touched inside a worker operation

    /// <summary>A WMI1 experimental gateway: it writes only through <see cref="ApplyWmi1Async"/>; P65 plans are refused untouched.</summary>
    /// <param name="retry">How silent EC periods are ridden out; <see cref="EcAccessRetry.Default"/> if null.</param>
    public EcGateway(EcWorker worker, Wmi1GatewaySetup wmi1, IAppLog log, EcAccessRetry? retry = null)
        : this(worker, ClosedP65Policy, log, persistLock: null, retry)
    {
        _wmi1 = wmi1 ?? throw new ArgumentNullException(nameof(wmi1));
        _lockReason = Plain(PlanOnWmi1Gateway);
    }

    /// <summary>Why every experimental WMI1 write is refused since a failure in this session; null while open.</summary>
    public string? Wmi1LockReason => Volatile.Read(ref _wmi1LockReason)?.Text;

    public Task<WriteOutcome> ApplyWmi1Async(Wmi1Change change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var use = change switch
        {
            Wmi1Change.Curve => FanTableUse.NewCurve,
            Wmi1Change.OwnFanSpeeds => FanTableUse.OwnSpeeds,
            _ => FanTableUse.None,
        };
        return RunWmi1Async(
            change.Describe(), use, (_, own, _, setup) => Wmi1WriteRules.Plan(change, setup.Group, setup.SingleFan, own), cancellationToken);
    }

    /// <summary>
    /// "Back to before M-Tool": the laptop's own fan speeds, if M-Tool ever wrote a curve, and both modes as the snapshot
    /// holds them (auto in place of a curve too slow when hot). A performance byte no software had set is not
    /// written back (no report shows one being written); balanced is, the mode M-Tool knows for it.
    /// </summary>
    public Task<WriteOutcome> RevertWmi1Async(CancellationToken cancellationToken = default) =>
        RunWmi1Async(
            "Back to before M-Tool",
            _wmi1 is { FanPreState.Exists: true } ? FanTableUse.OwnSpeeds : FanTableUse.None,
            (saved, own, before, setup) => own is null
                ? Wmi1WriteRules.Restore(saved, setup.Group)
                : Wmi1WriteRules.RestoreWithSpeeds(saved, own, before, setup.Group, setup.SingleFan),
            cancellationToken);

    private enum FanTableUse
    {
        /// <summary>Only mode registers: no fan table is read.</summary>
        None,

        /// <summary>The table there now must be one M-Tool could put back; it is saved right before the first curve.</summary>
        NewCurve,

        /// <summary>The saved table goes back; the speeds there now may be anything.</summary>
        OwnSpeeds,
    }

    /// <summary>The plan given the snapshot, the laptop's own fan table (null without <see cref="FanTableUse"/>) and what it holds now; null when it does not have it.</summary>
    private delegate IReadOnlyList<RegisterWrite>? Wmi1Planner(
        IReadOnlyDictionary<byte, byte> saved, IReadOnlyDictionary<byte, byte>? ownTable, IReadOnlyDictionary<byte, byte> before, Wmi1GatewaySetup setup);

    private async Task<WriteOutcome> RunWmi1Async(string what, FanTableUse fans, Wmi1Planner planner, CancellationToken cancellationToken)
    {
        if (_wmi1 is not { } setup)
        {
            return Wmi1Reject(what, [], Plain("Not a WMI1 experimental gateway."));
        }

        if (Volatile.Read(ref _wmi1LockReason) is { } reason)
        {
            return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_Locked), reason));
        }

        try
        {
            return await _worker.RunWriteAsync(ec => Wmi1Locked(WithRetry(ec), setup, what, fans, planner), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Wmi1Locked handles every failure from its first write on, so nothing changed.
            SafeLog(log => log.Error($"{what}: EC access failed before writing", ex));
            return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_Unreachable), ex.ForUserAndLog()));
        }
    }

    private WriteOutcome Wmi1Locked(IEcWritableRegisters ec, Wmi1GatewaySetup setup, string what, FanTableUse fans, Wmi1Planner planner)
    {
        // A change queued before another one failed must not run on the EC that just failed.
        if (Volatile.Read(ref _wmi1LockReason) is { } reason)
        {
            return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_Locked), reason));
        }

        var auto = setup.Group.FanModes[FanMode.Auto];
        var before = Wmi1WriteCeiling.Registers.ToDictionary(r => r, ec.Read);
        if (before.FirstOrDefault(b => !Wmi1LayoutCheck.Fits(b.Key, b.Value, auto)) is { Key: not 0 } odd)
        {
            return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_OutsideLayout), new RegisterWrite(odd.Key, odd.Value)));
        }

        if (EnsureWmi1PreState(ec, setup) is not { } saved)
        {
            return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_Locked), Say(nameof(CoreStrings.Write_LockNoBackup))));
        }

        IReadOnlyDictionary<byte, byte>? own = null;
        if (fans != FanTableUse.None)
        {
            before = before.Concat(ExperimentalFanTable.Registers.Select(r => KeyValuePair.Create(r, ec.Read(r)))).ToDictionary();
            var fits = fans == FanTableUse.OwnSpeeds
                ? ExperimentalFanTable.CanTakeOwnSpeeds(before, setup.SingleFan)
                : ExperimentalFanTable.IsUsable(before, setup.SingleFan);
            own = setup.FanPreState.Exists || fans == FanTableUse.OwnSpeeds ? LoadWmi1Snapshot(setup, setup.FanPreState) : before;
            if (own is null)
            {
                return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_Locked), Say(nameof(CoreStrings.Write_LockNoBackup))));
            }

            if (!fits || !ExperimentalFanTable.IsUsable(own, setup.SingleFan))
            {
                return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_FanTableUnusable)));
            }
        }

        if (planner(saved, own, before, setup) is not { Count: > 0 } plan)
        {
            return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_ValueNotAllowed)));
        }

        // The second gate: the planner's bytes are checked again, whoever made them.
        if (!Wmi1WriteRules.IsAllowedPlan(plan, setup.Group, saved, own, before, setup.SingleFan))
        {
            var unsafeCurve = fans == FanTableUse.NewCurve
                ? ExperimentalFanTable.Problem(ExperimentalFanTable.After(before, plan), setup.SingleFan)
                : null;
            return Wmi1Reject(what, plan, unsafeCurve ?? Say(nameof(CoreStrings.Write_ValueNotAllowed)));
        }

        var writes = plan.Where(w => before[w.Register] != w.Value).ToArray();
        if (writes.Length > 0 && fans == FanTableUse.NewCurve && !setup.FanPreState.Exists && !SaveOwnFanTable(ec, setup, before))
        {
            return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_Locked), Say(nameof(CoreStrings.Write_LockNoBackup))));
        }

        return writes.Length == 0
            ? new WriteOutcome(WriteStatus.Applied, plan, Say(nameof(CoreStrings.Write_AlreadySet)).Text, IsExperimental: true)
            : Wmi1WriteOrFail(ec, setup, what, before, plan, writes);
    }

    private WriteOutcome Wmi1WriteOrFail(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, string what, IReadOnlyDictionary<byte, byte> before,
        IReadOnlyList<RegisterWrite> plan, IReadOnlyList<RegisterWrite> writes)
    {
        SafeLog(log => log.Info($"WRITE-WMI1 {what}: {string.Join(' ', writes)} (experimental, {setup.Firmware.Version}, was {Shown(before)})"));
        var trace = new EcWriteTracer(before, plan);
        try
        {
            return Wmi1WriteTraced(ec, setup, what, before, plan, writes, trace);
        }
        finally
        {
            Report(setup, trace);
        }
    }

    private WriteOutcome Wmi1WriteTraced(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, string what, IReadOnlyDictionary<byte, byte> before,
        IReadOnlyList<RegisterWrite> plan, IReadOnlyList<RegisterWrite> writes, EcWriteTracer trace)
    {
        var current = writes[0];
        bool Holds(RegisterWrite write, Func<bool> check)
        {
            current = write;
            return check();
        }

        bool Written(RegisterWrite write)
        {
            trace.Mark(write, EcReadBack.Failed); // until it has read back
            var held = Holds(write, () => WriteVerified(ec, write));
            trace.Mark(write, held ? EcReadBack.Ok : EcReadBack.Differs);
            return held;
        }

        try
        {
            if (!_wmi1WritePathTested)
            {
                var test = Wmi1WriteRules.WritePathTest(before);
                if (!Written(test))
                {
                    return Wmi1Fail(ec, setup, what, before, plan, Say(nameof(CoreStrings.Write_ReadBackDiffers), test), exception: null);
                }

                _wmi1WritePathTested = true;
                SafeLog(log => log.Info($"WMI1 write path test passed ({test})."));
            }

            // Read once more at the end: MSI's software may set a value back right after the write.
            var failed = writes.FirstOrDefault(w => !Written(w)) ?? plan.FirstOrDefault(w => !Holds(w, () => ec.Read(w.Register) == w.Value));
            if (failed is not null)
            {
                trace.Lose(failed, EcReadBack.Differs);
                return Wmi1Fail(ec, setup, what, before, plan, Say(nameof(CoreStrings.Write_ReadBackDiffers), failed), exception: null);
            }
        }
        catch (Exception ex)
        {
            trace.Lose(current, EcReadBack.Failed);
            return Wmi1Fail(ec, setup, what, before, plan, ex.ForUserAndLog(), ex);
        }

        SafeLog(log => log.Info($"{what}: applied and verified."));
        return new WriteOutcome(WriteStatus.Applied, writes, Say(nameof(CoreStrings.Write_Applied)).Text, IsExperimental: true);
    }

    /// <summary>
    /// Locks first, then the laptop's own old values back, speeds before modes; when a register cannot be written, the
    /// fan mode at least goes to auto, where the laptop runs the fan. Logs last. Only <see cref="WriteStatus.FailedRecovered"/> says the old values are back.
    /// </summary>
    private WriteOutcome Wmi1Fail(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, string what, IReadOnlyDictionary<byte, byte> before,
        IReadOnlyList<RegisterWrite> plan, UserAndLogText reason, Exception? exception)
    {
        Volatile.Write(ref _wmi1LockReason, Say(nameof(CoreStrings.Write_LockAfterFailure), what, reason));
        var results = PutSpeedsBack(ec, plan, before)
            .Concat(Wmi1WriteRules.Restore(before, setup.Group).Select(w => PutBack(ec, w, before[w.Register])))
            .ToArray();

        // What was there before may be a curve cut off half-way: put back, but not left on.
        var brokenTable = plan.Any(w => ExperimentalFanTable.IsSpeedRegister(w.Register)) && !ExperimentalFanTable.IsUsable(before, setup.SingleFan);
        var restored = !brokenTable && results.All(r => r == PutBackResult.Old);
        var auto = (brokenTable || results.Contains(PutBackResult.Failed))
            && PutBack(ec, new RegisterWrite(Wmi1WriteCeiling.FanModeRegister, setup.Group.FanModes[FanMode.Auto]), before: null) != PutBackResult.Failed;
        SafeLog(log => log.Error(
            $"{what}: write failed, experimental writes locked for this session. {reason.Log} Was {Shown(before)}; "
            + $"put back: {string.Join(", ", results)}{(auto ? "; auto fan mode set" : "")}.",
            exception));
        return new WriteOutcome(
            restored ? WriteStatus.FailedRecovered : WriteStatus.FailedUnrecovered, plan, Say(nameof(CoreStrings.Write_Failed), reason).Text, IsExperimental: true);
    }

    /// <summary>Only the speeds the plan touched; stops at the first that fails, because auto must come soon then.</summary>
    private List<PutBackResult> PutSpeedsBack(IEcWritableRegisters ec, IReadOnlyList<RegisterWrite> plan, IReadOnlyDictionary<byte, byte> before)
    {
        var results = new List<PutBackResult>();
        foreach (var write in plan.Where(w => ExperimentalFanTable.IsSpeedRegister(w.Register)))
        {
            var old = before[write.Register];
            results.Add(ExperimentalFanTable.IsSpeedByte(write.Register, old) ? PutBack(ec, new RegisterWrite(write.Register, old), old) : PutBackResult.Failed);
            if (results[^1] == PutBackResult.Failed)
            {
                break;
            }
        }

        return results;
    }

    private enum PutBackResult
    {
        /// <summary>The register holds what it held before.</summary>
        Old,

        /// <summary>Balanced, in place of a performance byte no software had set and M-Tool does not write.</summary>
        Balanced,

        Failed,
    }

    /// <summary>A register that still holds <paramref name="before"/> is left alone, so one that was never written stays untouched.</summary>
    private PutBackResult PutBack(IEcWritableRegisters ec, RegisterWrite write, byte? before)
    {
        try
        {
            if (ec.Read(write.Register) == before)
            {
                return PutBackResult.Old;
            }

            return !WriteVerified(ec, write) ? PutBackResult.Failed
                : before is null || write.Value == before ? PutBackResult.Old
                : PutBackResult.Balanced;
        }
        catch (Exception ex)
        {
            SafeLog(log => log.Error($"Recovery: could not write {write}", ex));
            return PutBackResult.Failed;
        }
    }

    /// <summary>
    /// The saved registers, taken now if there was no file; null when there is no usable snapshot. One from another
    /// version of the same family (a BIOS update) still counts: the bytes mean the same. A file that is unreadable or
    /// from another laptop is never replaced: it is left for a human to look at.
    /// </summary>
    private IReadOnlyDictionary<byte, byte>? EnsureWmi1PreState(IEcRegisters ec, Wmi1GatewaySetup setup)
    {
        try
        {
            if (!setup.PreState.Exists)
            {
                var state = Wmi1PreStateCapture.Read(ec, setup.Firmware, (setup.Now ?? (() => DateTimeOffset.Now))());
                setup.PreState.SaveIfMissing(state);
                SafeLog(log => log.Info($"Pre-M-Tool WMI1 state saved ({state.Registers.Count} registers)."));
            }

            return LoadWmi1Snapshot(setup, setup.PreState);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SafeLog(log => log.Error("Could not take the pre-M-Tool WMI1 state; experimental writes refused", ex));
            return null;
        }
    }

    /// <summary>The registers of a snapshot; null (logged) when it is missing, unreadable, incomplete or from another laptop.</summary>
    private Dictionary<byte, byte>? LoadWmi1Snapshot(Wmi1GatewaySetup setup, PreStateStore store)
    {
        if (store.Load() is { } saved && Wmi2FirmwareList.FamilyOf(saved.FirmwareVersion) == Wmi2FirmwareList.FamilyOf(setup.Firmware.Version))
        {
            return saved.Registers.ToDictionary(r => r.Register, r => r.Value);
        }

        SafeLog(log => log.Warn($"{store.FilePath} is missing, unreadable, incomplete or from another laptop; the write was refused."));
        return null;
    }

    private bool SaveOwnFanTable(IEcRegisters ec, Wmi1GatewaySetup setup, IReadOnlyDictionary<byte, byte> before)
    {
        try
        {
            setup.FanPreState.SaveIfMissing(FanPreStateCapture.Read(ec, setup.Firmware, (setup.Now ?? (() => DateTimeOffset.Now))(), before));
            SafeLog(log => log.Info("The laptop's own fan table saved."));
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SafeLog(log => log.Error("Could not save the laptop's own fan table; the curve was refused", ex));
            return false;
        }
    }

    /// <summary>After the write and any recovery. The record may not disturb either, whatever happens in it.</summary>
    private void Report(Wmi1GatewaySetup setup, EcWriteTracer trace)
    {
        if (trace.IsEmpty)
        {
            return;
        }

        try
        {
            setup.Traced?.Invoke(trace.Result());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SafeLog(log => log.Error("The session's record of experimental writes could not take this one", ex));
        }
    }

    private static string Shown(IReadOnlyDictionary<byte, byte> registers) =>
        string.Join(' ', registers.Select(r => new RegisterWrite(r.Key, r.Value)));

    private WriteOutcome Wmi1Reject(string what, IReadOnlyList<RegisterWrite> plan, UserAndLogText reason)
    {
        SafeLog(log => log.Warn($"REJECT-WMI1 {what}: {reason.Log}"));
        return new WriteOutcome(WriteStatus.Rejected, plan, reason.Text, IsExperimental: true);
    }
}
