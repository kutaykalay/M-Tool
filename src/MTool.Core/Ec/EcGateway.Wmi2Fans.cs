using MTool.Core.Device;
using MTool.Core.Settings;

namespace MTool.Core.Ec;

/// <summary>
/// Fan speeds on a WMI2 laptop (CLAUDE.md, "Deneysel yazma"; plan asama17 §3): one <see cref="EcWorker"/> operation
/// under the same policy as every WMI2 write. Both tables and the fan mode are read first and must fit, the laptop's
/// own table is saved in a file of its own right before M-Tool's first curve, then the speeds go hottest step first and the fan mode last, each read
/// back and all of them once more at the end. On failure the old speeds and mode come back and the session is locked.
/// Every outcome is one for the whole curve, under <see cref="FanOutcomeRegister"/> unless one write failed.
/// </summary>
public sealed partial class EcGateway
{
    /// <summary>The register a curve's outcome goes by.</summary>
    public const byte FanOutcomeRegister = 0x72;

    private const byte AutoFanModeByte = 0x0D;

    /// <summary>The writes given the laptop's own table and what it holds now, the fan mode last; null when the laptop does not have them.</summary>
    private delegate IReadOnlyList<RegisterWrite>? Wmi2FanPlanner(IReadOnlyDictionary<byte, byte> own, IReadOnlyDictionary<byte, byte> before, bool singleFan);

    /// <summary>New speeds on the laptop's own thresholds, and the fan mode that follows them.</summary>
    public Task<Wmi2WriteOutcome> ApplyWmi2FanSpeedsAsync(FanSpeeds speeds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(speeds);
        return RunWmi2FansAsync(
            (_, _, singleFan) => ExperimentalFanTable.Writes(speeds, singleFan) is { } writes ? WithMode(writes, Wmi2WriteCeiling.AdvancedFanModeByte) : null,
            ownSpeeds: false, cancellationToken);
    }

    /// <summary>The speeds from before M-Tool's first curve, and the auto fan mode; refused when M-Tool never wrote one.</summary>
    public Task<Wmi2WriteOutcome> RestoreWmi2FanSpeedsAsync(CancellationToken cancellationToken = default) =>
        RestoreWmi2FanSpeedsAsync(AutoFanModeByte, cancellationToken);

    private Task<Wmi2WriteOutcome> RestoreWmi2FanSpeedsAsync(byte fanMode, CancellationToken cancellationToken) =>
        RunWmi2FansAsync(
            (own, before, singleFan) =>
            {
                // Own speeds too slow for a new curve go back, but are not turned on.
                var speeds = ExperimentalFanTable.SpeedsOf(own, singleFan);
                var tooSlow = fanMode == Wmi2WriteCeiling.AdvancedFanModeByte && !ExperimentalFanTable.IsSafeWith(before, speeds, singleFan);
                return WithMode(speeds, tooSlow ? AutoFanModeByte : fanMode);
            },
            ownSpeeds: true, cancellationToken);

    private static IReadOnlyList<RegisterWrite> WithMode(IReadOnlyList<RegisterWrite> speeds, byte fanMode) =>
        [.. speeds, new RegisterWrite(Wmi2WriteCeiling.FanModeRegister, fanMode)];

    /// <summary>"Back to before M-Tool" for the curve; null when M-Tool never wrote one, so there is nothing to undo.</summary>
    /// <param name="savedFanMode">The mode from before M-Tool; MSI's own curve (0x8D) comes back with its table, if that is safe when hot.</param>
    private async Task<Wmi2WriteOutcome?> RevertWmi2FansAsync(byte? savedFanMode, CancellationToken cancellationToken)
    {
        if (_wmi2 is not { } setup || !setup.FanPreState.Exists)
        {
            return null;
        }

        var mode = savedFanMode is { } saved && Wmi2Writes.IsWithinCeiling(Wmi2WriteCeiling.FanModeRegister, saved) ? saved : AutoFanModeByte;
        try
        {
            return await RestoreWmi2FanSpeedsAsync(mode, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new Wmi2WriteOutcome(WriteStatus.Rejected, FanOutcomeRegister, Problem: Wmi2GatewayProblem.Cancelled);
        }
    }

    private async Task<Wmi2WriteOutcome> RunWmi2FansAsync(Wmi2FanPlanner planner, bool ownSpeeds, CancellationToken cancellationToken)
    {
        if (_wmi2 is not { } setup)
        {
            return FanReject(problem: Wmi2GatewayProblem.WrongGateway);
        }

        if (Wmi2Policy(setup, preStateSaved: true, wmi2Only: true).Decide(Wmi2WriteIntent.Change) is { Kind: Wmi2WriteVerdictKind.Refused } early)
        {
            return FanReject(block: early.Block);
        }

        if (ownSpeeds && !setup.FanPreState.Exists)
        {
            return FanReject(block: Wmi2WriteBlock.NoPreState);
        }

        try
        {
            return await _worker.RunWriteAsync(ec => Wmi2FansLocked(ec, setup, ownSpeeds, planner), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Wmi2WriteFansOrFail handles every failure from its first write on, so nothing changed.
            SafeLog(log => log.Error("WMI2 fan speeds: EC access failed before writing", ex));
            return new Wmi2WriteOutcome(WriteStatus.Rejected, FanOutcomeRegister, Problem: Wmi2GatewayProblem.Unreachable);
        }
    }

    private Wmi2WriteOutcome Wmi2FansLocked(IEcWritableRegisters ec, Wmi2GatewaySetup setup, bool ownSpeeds, Wmi2FanPlanner planner)
    {
        var (verdict, preStateProblem) = Wmi2Verdict(ec, setup, Wmi2WriteIntent.Change);
        if (verdict.Kind == Wmi2WriteVerdictKind.Refused)
        {
            return FanReject(block: verdict.Block, problem: verdict.Block == Wmi2WriteBlock.NoPreState ? preStateProblem : null);
        }

        var singleFan = setup.List.IsSingleFan(setup.Firmware);
        var before = ExperimentalFanTable.Registers.Append(Wmi2WriteCeiling.FanModeRegister).ToDictionary(r => r, ec.Read);
        if (!Wmi2LayoutCheck.Fits(Wmi2WriteCeiling.FanModeRegister, before[Wmi2WriteCeiling.FanModeRegister]))
        {
            return FanReject(rejection: Wmi2Rejection.CurrentOutsideLayout);
        }

        if (!(ownSpeeds ? ExperimentalFanTable.CanTakeOwnSpeeds(before, singleFan) : ExperimentalFanTable.IsUsable(before, singleFan)))
        {
            return FanReject(rejection: Wmi2Rejection.FanTableUnusable);
        }

        var firstCurve = !ownSpeeds && !setup.FanPreState.Exists;
        var (own, ownProblem) = firstCurve ? (before, null) : LoadOwnFanTable(setup);
        if (own is null)
        {
            return FanReject(block: Wmi2WriteBlock.NoPreState, problem: ownProblem);
        }

        if (!ExperimentalFanTable.IsUsable(own, singleFan))
        {
            return FanReject(rejection: Wmi2Rejection.FanTableUnusable);
        }

        if (planner(own, before, singleFan) is not { } plan)
        {
            return FanReject(rejection: Wmi2Rejection.ValueNotAllowed);
        }

        // The second gate: the planner's bytes are checked again, whoever made them.
        if (Wmi2WriteRules.CheckFanPlan(plan, own, before, singleFan) is { } rejection)
        {
            return FanReject(rejection: rejection);
        }

        var writes = plan.Where(w => before[w.Register] != w.Value).ToArray();
        if (writes.Length == 0)
        {
            return new Wmi2WriteOutcome(WriteStatus.Applied, FanOutcomeRegister);
        }

        if (verdict.Kind == Wmi2WriteVerdictKind.DryRun)
        {
            SafeLog(log => log.Info($"DRY-RUN WMI2 fan speeds: {string.Join(' ', writes.AsEnumerable())}"));
            return FanOutcome(WriteStatus.DryRun, writes[0], before);
        }

        return firstCurve && SaveOwnFanTable(ec, setup, before) is { } notSaved
            ? FanReject(block: Wmi2WriteBlock.NoPreState, problem: notSaved)
            : Wmi2WriteFansOrFail(ec, setup, before, plan, writes);
    }

    private Wmi2GatewayProblem? SaveOwnFanTable(IEcRegisters ec, Wmi2GatewaySetup setup, IReadOnlyDictionary<byte, byte> before) =>
        EnsureWmi2PreState(ec, setup, setup.FanPreState, (registers, firmware, now) => FanPreStateCapture.Read(registers, firmware, now, before));

    /// <summary>The file exists; why it cannot be used, if it cannot.</summary>
    private static (IReadOnlyDictionary<byte, byte>? Table, Wmi2GatewayProblem? Problem) LoadOwnFanTable(Wmi2GatewaySetup setup) =>
        setup.FanPreState.Load() switch
        {
            null => (null, Wmi2GatewayProblem.PreStateUnreadable),
            { } saved when saved.FirmwareVersion != setup.Firmware?.Version => (null, Wmi2GatewayProblem.PreStateOtherFirmware),
            { } saved => (saved.Registers.ToDictionary(r => r.Register, r => r.Value), null),
        };

    private Wmi2WriteOutcome Wmi2WriteFansOrFail(
        IEcWritableRegisters ec, Wmi2GatewaySetup setup, IReadOnlyDictionary<byte, byte> before,
        IReadOnlyList<RegisterWrite> plan, IReadOnlyList<RegisterWrite> writes)
    {
        SafeLog(log => log.Info($"WRITE-WMI2 fan speeds: {string.Join(' ', writes)} (experimental, {setup.Firmware?.Version}, was {Shown(before)})"));
        var current = writes[0];
        var trace = new EcWriteTracer(before, plan);
        try
        {
            foreach (var write in writes)
            {
                current = write;
                trace.Mark(write, EcReadBack.Failed); // until it has read back
                var problem = Wmi2WriteVerified(ec, setup, write, FanBytePlanner(write));
                trace.Mark(write, problem is null ? EcReadBack.Ok : EcReadBack.Differs);
                if (problem is { } failed)
                {
                    return Wmi2FanFail(ec, setup, before, plan, write, failed, error: null) with { Trace = trace.Result() };
                }
            }

            // Read once more at the end: MSI's software may set a value back right after its check.
            foreach (var write in plan)
            {
                current = write;
                if (ec.Read(write.Register) != write.Value)
                {
                    trace.Lose(write, EcReadBack.Differs);
                    return Wmi2FanFail(ec, setup, before, plan, write, Wmi2GatewayProblem.ReadBackDiffers, error: null) with { Trace = trace.Result() };
                }
            }
        }
        catch (Exception ex)
        {
            trace.Lose(current, EcReadBack.Failed);
            return Wmi2FanFail(ec, setup, before, plan, current, Wmi2GatewayProblem.WriteFailed, ex) with { Trace = trace.Result() };
        }

        SafeLog(log => log.Info("WMI2 fan speeds: applied and verified."));
        return FanOutcome(WriteStatus.Applied, writes[0], before) with { Trace = trace.Result() };
    }

    /// <summary>Locks first, then the old speeds and the old mode; when one of them cannot be written, auto, where the laptop runs the fan.</summary>
    private Wmi2WriteOutcome Wmi2FanFail(
        IEcWritableRegisters ec, Wmi2GatewaySetup setup, IReadOnlyDictionary<byte, byte> before,
        IReadOnlyList<RegisterWrite> plan, RegisterWrite failed, Wmi2GatewayProblem problem, Exception? error)
    {
        var reason = $"WMI2 fan speeds: write {failed} failed ({problem})";
        setup.SessionLock.Close(reason);

        // The plan ends with the mode, so the speeds come back first; the first one that fails ends it, because auto must come soon.
        // What was there before may be a curve cut off half-way: put back, but not left on.
        var restored = plan.All(w => TryPutFanByteBack(ec, setup, new RegisterWrite(w.Register, before[w.Register])))
            && ExperimentalFanTable.IsUsable(before, setup.List.IsSingleFan(setup.Firmware));
        var auto = !restored && TryPutFanByteBack(ec, setup, new RegisterWrite(Wmi2WriteCeiling.FanModeRegister, AutoFanModeByte));
        SafeLog(log => log.Error(
            $"{reason}; WMI2 writes locked for this session. Was {Shown(before)}; "
            + $"{(restored ? "restored" : "NOT restored")}{(auto ? ", auto fan mode set" : "")}. MSI Center may have set a value back.",
            error));
        return FanOutcome(restored ? WriteStatus.FailedRecovered : WriteStatus.FailedUnrecovered, failed, before) with { Problem = problem };
    }

    private bool TryPutFanByteBack(IEcWritableRegisters ec, Wmi2GatewaySetup setup, RegisterWrite old)
    {
        try
        {
            // A register that still holds the byte was never written, or is back already: leave it alone.
            return ec.Read(old.Register) == old.Value || Wmi2WriteVerified(ec, setup, old, FanBytePlanner(old)) is null;
        }
        catch (Exception ex)
        {
            SafeLog(log => log.Error($"Recovery: could not write {old}", ex));
            return false;
        }
    }

    /// <summary>A further attempt writes the same byte again, unless it has arrived or the fan mode left the layout meanwhile.</summary>
    private static Wmi2Planner FanBytePlanner(RegisterWrite write) => (current, _) =>
        current == write.Value ? null
        : write.Register == Wmi2WriteCeiling.FanModeRegister && !Wmi2LayoutCheck.Fits(write.Register, current)
            ? Wmi2Planned.Refused(Wmi2Rejection.CurrentOutsideLayout)
            : Wmi2Planned.Of(write);

    private static Wmi2WriteOutcome FanOutcome(WriteStatus status, RegisterWrite write, IReadOnlyDictionary<byte, byte> before) =>
        new(status, FanOutcomeRegister, before[write.Register], write);

    private Wmi2WriteOutcome FanReject(Wmi2Rejection? rejection = null, Wmi2WriteBlock? block = null, Wmi2GatewayProblem? problem = null) =>
        Wmi2Reject(new Wmi2WriteOutcome(WriteStatus.Rejected, FanOutcomeRegister, Rejection: rejection, Block: block, Problem: problem));
}
