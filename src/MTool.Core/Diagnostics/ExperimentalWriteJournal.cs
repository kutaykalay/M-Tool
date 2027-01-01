using System.Globalization;
using MTool.Core.Ec;

namespace MTool.Core.Diagnostics;

/// <summary>
/// The session's record of experimental writes, for the EC data submission (plans asama15 15c-6, asama17 17d). In memory
/// only: it is never written to disk and ends with M-Tool. Only writes that reached the EC are kept: a dry run, a
/// refusal or a register that already held the value is not a write. The WMI2 window records on the UI thread, the WMI1
/// gateway on the EC worker's, and the submission reads off both, so every member takes the lock.
/// </summary>
public sealed class ExperimentalWriteJournal
{
    /// <summary>The server takes at most this many; a write that changed nothing gives way first, then the oldest.</summary>
    public const int MaxWrites = 20;

    private readonly Lock _gate = new();
    private readonly List<ExperimentalWrite> _writes = [];
    private string? _firmware;
    private ExperimentalLayout? _layout;
    private bool _exact;

    /// <summary>WMI2 control opened for <paramref name="firmware"/>; another firmware than before starts over.</summary>
    /// <param name="exactFirmware">The full string is in the list, not only its family.</param>
    public void Opened(string firmware, Wmi2LayoutResult layout, bool exactFirmware = true)
    {
        ArgumentNullException.ThrowIfNull(firmware);
        var checkedLayout = ExperimentalLayout.Of(layout);
        lock (_gate)
        {
            Open(firmware, checkedLayout, exactFirmware);
        }
    }

    /// <summary>Keeps the outcome when it was a write that reached the EC; ignored before control opened.</summary>
    public void Record(Wmi2WriteOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        var records = outcome.Trace is { } trace ? ToRecords(trace) : ToRecord(outcome) is { } record ? [record] : [];
        lock (_gate)
        {
            if (_firmware is not null)
            {
                Add(records);
            }
        }
    }

    /// <summary>What a WMI1 change wrote. The list holds families only, so the match is never exact; the first write brings the layout's bytes.</summary>
    public void RecordWmi1(string firmware, EcWriteTrace trace)
    {
        ArgumentNullException.ThrowIfNull(firmware);
        ArgumentNullException.ThrowIfNull(trace);
        var records = ToRecords(trace);
        lock (_gate)
        {
            if (_firmware != firmware)
            {
                Open(firmware, ExperimentalLayout.OfWmi1(trace.Before), exact: false);
            }

            Add(records);
        }
    }

    /// <summary>A copy of the session so far, with no answers; null before control opened or before the first write.</summary>
    public ExperimentalSession? Snapshot()
    {
        lock (_gate)
        {
            return (_firmware, _layout) is ({ } firmware, { } layout) && _writes.Count > 0
                ? new ExperimentalSession(firmware, layout, _writes.ToList().AsReadOnly(), [], _exact)
                : null;
        }
    }

    private void Open(string firmware, ExperimentalLayout layout, bool exact)
    {
        if (_firmware != firmware)
        {
            _writes.Clear();
        }

        (_firmware, _layout, _exact) = (firmware, layout, exact);
    }

    private void Add(IReadOnlyList<ExperimentalWrite> records)
    {
        foreach (var record in records)
        {
            _writes.Add(record);
            if (_writes.Count > MaxWrites)
            {
                // A write that changed nothing (the write-path test) gives way first, so real writes are kept longer.
                var unchanged = _writes.FindIndex(w => !w.Changed);
                _writes.RemoveAt(unchanged >= 0 ? unchanged : 0);
            }
        }
    }

    private static ExperimentalWriteRecord? ToRecord(Wmi2WriteOutcome outcome)
    {
        if (outcome.Write is not { } write || outcome.Before is not { } before || FeatureOf(write.Register) is not { } feature)
        {
            return null;
        }

        EcReadBack? readBack = outcome.Status switch
        {
            WriteStatus.Applied => EcReadBack.Ok,
            WriteStatus.FailedRecovered or WriteStatus.FailedUnrecovered =>
                outcome.Problem == Wmi2GatewayProblem.WriteFailed ? EcReadBack.Failed : EcReadBack.Differs,
            _ => null, // a dry run or a refusal wrote nothing
        };
        return readBack is { } result ? new ExperimentalWriteRecord(feature, before, write.Value, result) : null;
    }

    /// <summary>One record per register, but one per fan for its speeds, each where its first write was.</summary>
    private static List<ExperimentalWrite> ToRecords(EcWriteTrace trace)
    {
        var records = new List<ExperimentalWrite>();
        var fans = new HashSet<ExperimentalFan>();
        foreach (var (write, readBack) in trace.Writes)
        {
            if (FanOf(write.Register) is { } fan)
            {
                if (fans.Add(fan))
                {
                    records.Add(SpeedsOf(fan, trace));
                }
            }
            else if (FeatureOf(write.Register) is { } feature)
            {
                records.Add(new ExperimentalWriteRecord(feature, trace.Before[write.Register], write.Value, readBack));
            }
        }

        return records;
    }

    /// <summary>The speeds wanted, also where the change did not get to all seven; the worst read-back of those it did.</summary>
    private static ExperimentalSpeedsRecord SpeedsOf(ExperimentalFan fan, EcWriteTrace trace)
    {
        var registers = RegistersOf(fan);
        var planned = trace.Plan.ToDictionary(w => w.Register, w => w.Value);
        return new ExperimentalSpeedsRecord(
            fan,
            Text(registers.Select(r => trace.Before[r])),
            Text(registers.Select(r => planned.TryGetValue(r, out var value) ? value : trace.Before[r])),
            trace.Writes.Where(w => registers.Contains(w.Write.Register)).Max(w => w.ReadBack));
    }

    private static string Text(IEnumerable<byte> speeds) => string.Join(' ', speeds.Select(s => s.ToString(CultureInfo.InvariantCulture)));

    private static IReadOnlyList<byte> RegistersOf(ExperimentalFan fan) =>
        fan == ExperimentalFan.Cpu ? ExperimentalFanTable.CpuSpeedRegisters : ExperimentalFanTable.GpuSpeedRegisters;

    private static ExperimentalFan? FanOf(byte register) =>
        ExperimentalFanTable.CpuSpeedRegisters.Contains(register) ? ExperimentalFan.Cpu
        : ExperimentalFanTable.GpuSpeedRegisters.Contains(register) ? ExperimentalFan.Gpu
        : null;

    /// <summary>The interfaces share no register with two meanings; 0x98 is Cooler Boost on both.</summary>
    private static ExperimentalFeature? FeatureOf(byte register) => register switch
    {
        Wmi2WriteCeiling.CoolerBoostRegister => ExperimentalFeature.CoolerBoost,
        Wmi2WriteCeiling.PerformanceRegister or Wmi1WriteCeiling.PerformanceRegister => ExperimentalFeature.PerformanceMode,
        Wmi2WriteCeiling.ChargeLimitRegister or Wmi1PortRules.ChargeLimitRegister => ExperimentalFeature.ChargeLimit,
        Wmi2WriteCeiling.FanModeRegister or Wmi1WriteCeiling.FanModeRegister => ExperimentalFeature.FanMode,
        _ => null,
    };
}
