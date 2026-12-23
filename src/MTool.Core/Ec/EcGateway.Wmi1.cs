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
public sealed record Wmi1GatewaySetup(FirmwareInfo Firmware, Wmi1Group Group, PreStateStore PreState, Func<DateTimeOffset>? Now = null);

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
}

/// <summary>
/// The experimental write path of WMI1 laptops other than the P65 (CLAUDE.md, "Deneysel yazma"; plan asama17).
/// Apart from the P65 path on purpose: that one's recovery writes the P65's factory fan table. One change is one
/// <see cref="EcWorker"/> operation: the snapshot, a fresh read of both mode registers that must fit the layout,
/// the write-path test (once per session: a byte the laptop holds is written again), then the write and its
/// read-back. On failure the laptop's own old value is written back and every later write of the session is
/// refused; nothing is persisted and the raw port is never used.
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
        return RunWmi1Async(change.Describe(), (_, setup) => Wmi1WriteRules.Plan(change, setup.Group), cancellationToken);
    }

    /// <summary>
    /// "Back to before M-Tool": both modes as the snapshot holds them. A performance byte no software had set is not
    /// written back (no report shows one being written); balanced is, the mode M-Tool knows for it.
    /// </summary>
    public Task<WriteOutcome> RevertWmi1Async(CancellationToken cancellationToken = default) =>
        RunWmi1Async("Back to before M-Tool", (saved, setup) => Wmi1WriteRules.Restore(saved, setup.Group), cancellationToken);

    private async Task<WriteOutcome> RunWmi1Async(
        string what, Func<IReadOnlyDictionary<byte, byte>, Wmi1GatewaySetup, IReadOnlyList<RegisterWrite>?> planner, CancellationToken cancellationToken)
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
            return await _worker.RunWriteAsync(ec => Wmi1Locked(WithRetry(ec), setup, what, planner), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Wmi1Locked handles every failure from its first write on, so nothing changed.
            SafeLog(log => log.Error($"{what}: EC access failed before writing", ex));
            return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_Unreachable), ex.ForUserAndLog()));
        }
    }

    private WriteOutcome Wmi1Locked(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, string what,
        Func<IReadOnlyDictionary<byte, byte>, Wmi1GatewaySetup, IReadOnlyList<RegisterWrite>?> planner)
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

        // The second gate: the planner's bytes are checked again, whoever made them.
        if (planner(saved, setup) is not { Count: > 0 } plan || plan.FirstOrDefault(w => !Wmi1WriteRules.IsAllowed(w, setup.Group, saved)) is not null)
        {
            return Wmi1Reject(what, [], Say(nameof(CoreStrings.Write_ValueNotAllowed)));
        }

        var writes = plan.Where(w => before[w.Register] != w.Value).ToArray();
        return writes.Length == 0
            ? new WriteOutcome(WriteStatus.Applied, plan, Say(nameof(CoreStrings.Write_AlreadySet)).Text, IsExperimental: true)
            : Wmi1WriteOrFail(ec, setup, what, before, writes);
    }

    private WriteOutcome Wmi1WriteOrFail(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, string what, IReadOnlyDictionary<byte, byte> before, IReadOnlyList<RegisterWrite> writes)
    {
        SafeLog(log => log.Info($"WRITE-WMI1 {what}: {string.Join(' ', writes)} (experimental, {setup.Firmware.Version}, was {Shown(before)})"));
        try
        {
            if (!_wmi1WritePathTested)
            {
                var test = Wmi1WriteRules.WritePathTest(before);
                if (!WriteVerified(ec, test))
                {
                    return Wmi1Fail(ec, setup, what, before, writes, Say(nameof(CoreStrings.Write_ReadBackDiffers), test), exception: null);
                }

                _wmi1WritePathTested = true;
                SafeLog(log => log.Info($"WMI1 write path test passed ({test})."));
            }

            // Read once more at the end: MSI's software may set a value back right after the write.
            var failed = writes.FirstOrDefault(w => !WriteVerified(ec, w)) ?? writes.FirstOrDefault(w => ec.Read(w.Register) != w.Value);
            if (failed is not null)
            {
                return Wmi1Fail(ec, setup, what, before, writes, Say(nameof(CoreStrings.Write_ReadBackDiffers), failed), exception: null);
            }
        }
        catch (Exception ex)
        {
            return Wmi1Fail(ec, setup, what, before, writes, ex.ForUserAndLog(), ex);
        }

        SafeLog(log => log.Info($"{what}: applied and verified."));
        return new WriteOutcome(WriteStatus.Applied, writes, Say(nameof(CoreStrings.Write_Applied)).Text, IsExperimental: true);
    }

    /// <summary>
    /// Locks first, then the laptop's own old values back; when a register cannot be written, the fan mode at least goes
    /// to auto. Logs last. Only <see cref="WriteStatus.FailedRecovered"/> says the old values are back.
    /// </summary>
    private WriteOutcome Wmi1Fail(
        IEcWritableRegisters ec, Wmi1GatewaySetup setup, string what, IReadOnlyDictionary<byte, byte> before,
        IReadOnlyList<RegisterWrite> writes, UserAndLogText reason, Exception? exception)
    {
        Volatile.Write(ref _wmi1LockReason, Say(nameof(CoreStrings.Write_LockAfterFailure), what, reason));
        var results = Wmi1WriteRules.Restore(before, setup.Group).Select(w => PutBack(ec, w, before[w.Register])).ToArray();
        var restored = results.All(r => r == PutBackResult.Old);
        var auto = results.Contains(PutBackResult.Failed)
            && PutBack(ec, new RegisterWrite(Wmi1WriteCeiling.FanModeRegister, setup.Group.FanModes[FanMode.Auto]), before: null) != PutBackResult.Failed;
        SafeLog(log => log.Error(
            $"{what}: write failed, experimental writes locked for this session. {reason.Log} Was {Shown(before)}; "
            + $"put back: {string.Join(", ", results)}{(auto ? "; auto fan mode set" : "")}.",
            exception));
        return new WriteOutcome(
            restored ? WriteStatus.FailedRecovered : WriteStatus.FailedUnrecovered, writes, Say(nameof(CoreStrings.Write_Failed), reason).Text, IsExperimental: true);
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

            if (setup.PreState.Load() is { } saved
                && Wmi2FirmwareList.FamilyOf(saved.FirmwareVersion) == Wmi2FirmwareList.FamilyOf(setup.Firmware.Version))
            {
                return saved.Registers.ToDictionary(r => r.Register, r => r.Value);
            }

            SafeLog(log => log.Warn($"{setup.PreState.FilePath} is unreadable, incomplete or from another laptop; experimental writes refused."));
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SafeLog(log => log.Error("Could not take the pre-M-Tool WMI1 state; experimental writes refused", ex));
            return null;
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
