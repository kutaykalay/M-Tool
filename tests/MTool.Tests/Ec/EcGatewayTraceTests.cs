using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Diagnostics;
using MTool.Core.Ec;
using MTool.Core.Settings;
using MTool.Tests.Fakes;

namespace MTool.Tests.Ec;

/// <summary>
/// What the WMI1 gateway tells the session's record (plan asama17, 17d): every write that reached the laptop and how it
/// went, never the way back, and nothing when nothing was written. The record never changes a write.
/// </summary>
public sealed class EcGatewayTraceTests : IDisposable
{
    private const string Gf63 = "16R5EMS1.102";
    private const byte Boost = 0x98;
    private const byte Charge = 0xEF;
    private const string Own = "38 43 48 54 60 70 85";
    private const string New = "0 30 50 60 70 80 100";

    private static readonly int[] Speeds = [0, 30, 50, 60, 70, 80, 100];

    private static readonly Wmi1FirmwareList List =
        Wmi1FirmwareList.LoadEmbedded(DeviceConfigLoader.LoadEmbedded(new ListLog()), new ListLog())!;

    private readonly FakeEcRegisters _ec = new();
    private readonly ListLog _log = new();
    private readonly EcWorker _worker;
    private readonly ExperimentalWriteJournal _journal = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("mtool-trace-").FullName;

    public EcGatewayTraceTests()
    {
        foreach (var (register, value) in ExperimentalFanTableTests.Gf63Table())
        {
            _ec[register] = value;
        }

        (_ec[0xF2], _ec[0xF4], _ec[Boost], _ec[Charge]) = (0xC1, 0x1D, 0x02, 0xD0);
        _worker = new EcWorker(_ec, new FakeEcLock(), TimeSpan.FromMilliseconds(50));
    }

    public void Dispose()
    {
        _worker.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private EcGateway Gateway(Action<EcWriteTrace>? traced = null)
    {
        var info = new FirmwareInfo(Gf63, "");
        return new EcGateway(
            _worker,
            new Wmi1GatewaySetup(
                info, List.GroupOf(info)!, PreStateStore.ForWmi1(_folder), PreStateStore.ForWmi1Fans(_folder),
                PortPreState: r => PreStateStore.ForWmi1Port(_folder, r), PortAvailable: true,
                Traced: traced ?? (trace => _journal.RecordWmi1(Gf63, trace))),
            _log, EcAccessRetry.Default with { Sleep = _ => { } });
    }

    private IReadOnlyList<ExperimentalWrite> Writes => _journal.Snapshot()?.Writes ?? [];

    private static ExperimentalWriteRecord One(ExperimentalFeature feature, byte before, byte after, EcReadBack readBack = EcReadBack.Ok) =>
        new(feature, before, after, readBack);

    private static Wmi1Change Mode(PerformanceMode mode) => new Wmi1Change.Performance(mode);

    private static Wmi1Change Curve() => new Wmi1Change.Curve(new FanSpeeds(Speeds, Speeds));

    [Fact]
    public async Task A_mode_change_records_the_test_and_the_write()
    {
        await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        Writes.Should().Equal(One(ExperimentalFeature.PerformanceMode, 0xC1, 0xC1), One(ExperimentalFeature.PerformanceMode, 0xC1, 0xC4));
        _journal.Snapshot()!.Layout.Bytes.Should().Equal(new RegisterWrite(0xF2, 0xC1), new RegisterWrite(0xF4, 0x1D));
    }

    [Fact]
    public async Task A_curve_records_both_fans_and_the_mode()
    {
        await Gateway().ApplyWmi1Async(Curve());

        Writes.Skip(1).Should().Equal(
            new ExperimentalSpeedsRecord(ExperimentalFan.Cpu, Own, New, EcReadBack.Ok),
            new ExperimentalSpeedsRecord(ExperimentalFan.Gpu, Own, New, EcReadBack.Ok),
            One(ExperimentalFeature.FanMode, 0x1D, 0x8D));
    }

    [Fact]
    public async Task What_is_already_set_or_refused_records_nothing()
    {
        var gateway = Gateway();

        await gateway.ApplyWmi1Async(Mode(PerformanceMode.Balanced));
        await gateway.ApplyWmi1PortAsync(new Wmi1PortChange.ChargeLimit(80));
        await gateway.ApplyWmi1PortAsync(new Wmi1PortChange.ChargeLimit(20));
        _ec[0xF4] = 0x77;
        await gateway.ApplyWmi1Async(Mode(PerformanceMode.Eco));

        _ec.Writes.Should().BeEmpty();
        _journal.Snapshot().Should().BeNull();
    }

    [Fact]
    public async Task A_byte_that_does_not_hold_differs_and_the_way_back_is_not_recorded()
    {
        _ec.AfterWrite = r => { if (_ec[0xF2] == 0xC4) { _ec[0xF2] = 0xC2; } };

        (await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Turbo))).Status.Should().Be(WriteStatus.FailedRecovered);

        Writes.Should().Equal(One(ExperimentalFeature.PerformanceMode, 0xC1, 0xC1), One(ExperimentalFeature.PerformanceMode, 0xC1, 0xC4, EcReadBack.Differs));
    }

    [Fact]
    public async Task A_speed_that_does_not_hold_marks_its_fan_only_and_the_mode_was_never_reached()
    {
        _ec.AfterWrite = r => { if (r == 0x8C && _ec[0x8C] == 50) { _ec[0x8C] = 49; } };

        await Gateway().ApplyWmi1Async(Curve());

        Writes.Skip(1).Should().Equal(
            new ExperimentalSpeedsRecord(ExperimentalFan.Cpu, Own, New, EcReadBack.Ok),
            new ExperimentalSpeedsRecord(ExperimentalFan.Gpu, Own, New, EcReadBack.Differs));
    }

    [Fact]
    public async Task A_value_set_back_after_its_read_back_differs()
    {
        var reads = 0;
        _ec.ReadHook = r =>
        {
            if (r == 0xF2 && _ec[0xF2] == 0xC4 && ++reads == 2)
            {
                _ec[0xF2] = 0xC1;
            }

            return null;
        };

        await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        Writes[^1].Should().Be(One(ExperimentalFeature.PerformanceMode, 0xC1, 0xC4, EcReadBack.Differs));
    }

    [Theory]
    [InlineData(1)] // the write-path test
    [InlineData(2)] // the change
    public async Task A_laptop_that_stops_answering_is_failed_at_the_write_it_was_at(int lastWrite)
    {
        _ec.AfterWrite = _ => { if (_ec.Writes.Count == lastWrite) { _ec.AccessError = new EcAccessException("gone"); } };

        await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        Writes.Should().HaveCount(lastWrite);
        Writes[^1].Should().Be(One(ExperimentalFeature.PerformanceMode, 0xC1, lastWrite == 1 ? (byte)0xC1 : (byte)0xC4, EcReadBack.Failed));
    }

    [Fact]
    public async Task Port_changes_record_their_own_register_with_its_test_once()
    {
        var gateway = Gateway();

        await gateway.ApplyWmi1PortAsync(new Wmi1PortChange.CoolerBoost(On: true));
        await gateway.ApplyWmi1PortAsync(new Wmi1PortChange.ChargeLimit(60));

        Writes.Should().Equal(
            One(ExperimentalFeature.CoolerBoost, 0x02, 0x02), One(ExperimentalFeature.CoolerBoost, 0x02, 0x82),
            One(ExperimentalFeature.ChargeLimit, 0xD0, 0xBC));
        _journal.Snapshot()!.Layout.Bytes.Select(b => b.Register).Should().Equal([0xF2, 0xF4], "the port is not read for the record");
    }

    [Fact]
    public async Task A_port_write_that_does_not_hold_differs()
    {
        _ec.AfterWrite = r => { if (_ec[Charge] == 0xBC) { _ec[Charge] = 0xE4; } };

        await Gateway().ApplyWmi1PortAsync(new Wmi1PortChange.ChargeLimit(60));

        Writes[^1].Should().Be(One(ExperimentalFeature.ChargeLimit, 0xD0, 0xBC, EcReadBack.Differs));
    }

    [Fact]
    public async Task A_port_write_that_held_but_moved_another_register_is_failed()
    {
        _ec.AfterWrite = r => { if (r == Boost && (_ec[Boost] & 0x80) != 0) { _ec[0x78] = 0x01; } };

        await Gateway().ApplyWmi1PortAsync(new Wmi1PortChange.CoolerBoost(On: true));

        Writes.Should().Equal(One(ExperimentalFeature.CoolerBoost, 0x02, 0x02), One(ExperimentalFeature.CoolerBoost, 0x02, 0x82, EcReadBack.Failed));
    }

    [Fact]
    public async Task A_port_that_ignores_or_loses_the_test_is_recorded_as_such()
    {
        _ec.AfterWrite = _ => _ec.AccessError = new EcAccessException("gone");

        await Gateway().ApplyWmi1PortAsync(new Wmi1PortChange.ChargeLimit(60));

        Writes.Should().Equal(One(ExperimentalFeature.ChargeLimit, 0xD0, 0xD0, EcReadBack.Failed));
    }

    /// <summary>The plan is read once more at the end, also registers that already held their byte: those were never written.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_register_that_was_not_written_but_moved_is_no_write_of_its_own(bool throws)
    {
        _ec[0xF4] = 0x8D;
        _ec.AfterWrite = r =>
        {
            if (r == 0x8A)
            {
                _ec[0xF4] = 0x0D;
                _ec.ReadHook = throws ? register => register == 0xF4 ? throw new InvalidOperationException("gone") : null : null;
            }
        };

        (await Gateway().ApplyWmi1Async(Curve())).Status.Should().NotBe(WriteStatus.Applied);

        Writes.Should().NotContain(w => w.Feature == ExperimentalFeature.FanMode);
        Writes.Skip(1).Should().Equal(
            [
                new ExperimentalSpeedsRecord(ExperimentalFan.Cpu, Own, New, EcReadBack.Ok),
                new ExperimentalSpeedsRecord(ExperimentalFan.Gpu, Own, New, EcReadBack.Failed),
            ],
            "the change was undone, so it may not read as if all went well");
    }

    /// <summary>With no performance mode set, the write-path test is the fan mode byte, which the curve wants too and finds already set.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_byte_only_the_test_wrote_that_moves_later_fails_the_change_not_the_test(bool throws)
    {
        (_ec[0xF2], _ec[0xF4]) = (0x80, 0x8D);
        _ec.AfterWrite = r =>
        {
            if (r == 0x8A)
            {
                _ec[0xF4] = 0x0D;
                _ec.ReadHook = throws ? register => register == 0xF4 ? throw new InvalidOperationException("gone") : null : null;
            }
        };

        (await Gateway().ApplyWmi1Async(Curve())).Status.Should().NotBe(WriteStatus.Applied);

        Writes.Should().Equal(
            One(ExperimentalFeature.FanMode, 0x8D, 0x8D),
            new ExperimentalSpeedsRecord(ExperimentalFan.Cpu, Own, New, EcReadBack.Ok),
            new ExperimentalSpeedsRecord(ExperimentalFan.Gpu, Own, New, EcReadBack.Failed));
    }

    /// <summary>The port is read right before each write; when those reads never agree, nothing is written.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_port_change_that_fails_before_its_write_is_not_recorded(bool tested)
    {
        var gateway = Gateway();
        if (tested)
        {
            await gateway.ApplyWmi1PortAsync(new Wmi1PortChange.CoolerBoost(On: true));
        }

        var before = Writes;
        var (reads, written) = (0, _ec.Writes.Count);
        _ec.ReadHook = r => r == Charge && ++reads > 2 ? (byte)(0xD0 + (reads % 2)) : null;

        await gateway.ApplyWmi1PortAsync(new Wmi1PortChange.ChargeLimit(60));

        _ec.Writes.Skip(written).Should().NotContain((Charge, 0xBC));
        Writes.Should().Equal(before);
    }

    [Fact]
    public async Task Going_back_records_every_register_it_wrote()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1PortAsync(new Wmi1PortChange.CoolerBoost(On: true));
        await gateway.ApplyWmi1PortAsync(new Wmi1PortChange.ChargeLimit(60));
        var before = Writes.Count;

        await gateway.RevertWmi1PortAsync();

        Writes.Skip(before).Should().BeEquivalentTo(
            [One(ExperimentalFeature.ChargeLimit, 0xBC, 0xD0), One(ExperimentalFeature.CoolerBoost, 0x82, 0x02)]);
    }

    [Fact]
    public async Task A_record_that_throws_changes_neither_the_write_nor_a_recovery()
    {
        var gateway = Gateway(_ => throw new InvalidOperationException("full"));

        (await gateway.ApplyWmi1Async(Mode(PerformanceMode.Turbo))).Status.Should().Be(WriteStatus.Applied);
        (await gateway.ApplyWmi1PortAsync(new Wmi1PortChange.ChargeLimit(60))).Outcome.Status.Should().Be(WriteStatus.Applied);
        _ec.AfterWrite = r => { if (_ec[0xF2] == 0xC2) { _ec[0xF2] = 0xC0; } };
        (await gateway.ApplyWmi1Async(Mode(PerformanceMode.Eco))).Status.Should().Be(WriteStatus.FailedRecovered);

        _ec[0xF2].Should().Be(0xC4);
        gateway.Wmi1LockReason.Should().NotBeNull();
        _log.Lines.Should().Contain(l => l.Contains("could not take this one"));
    }
}
