using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;
using MTool.Core.Settings;
using MTool.Tests.Fakes;
using static MTool.Tests.Device.Config.DeviceConfigFixtures;

namespace MTool.Tests.Ec;

/// <summary>Fan speeds on a WMI2 laptop (plan asama17, 17b): speeds and the fan mode through <c>Set_Data</c>, never a threshold.</summary>
public sealed class EcGatewayWmi2FanTests : IDisposable
{
    private const string TwoFans = "15M3EMS1.105";
    private const string OneFan = "15K1IMS1.110";
    private const string FanFile = "pre-mtool-state-wmi2-fans.json";
    private static readonly byte[] Speeds = [0, 30, 50, 60, 70, 80, 100];
    private static readonly byte[] OwnSpeeds = [38, 43, 48, 54, 60, 70, 85];
    private static readonly FanSpeeds Wanted = new([.. Speeds.Select(s => (int)s)], [.. Speeds.Select(s => (int)s)]);

    private static readonly Wmi2FirmwareList List = Wmi2FirmwareList.Load(
        """
        {
          "schemaVersion": 2,
          "sources": ["test"],
          "exact": [],
          "families": ["15M3EMS1.1", "15K1IMS1.1"],
          "addedFamilies": {},
          "singleFan": { "15K1IMS1.1": "GhostDeck #224" },
          "confirmed": {},
          "familyOverrides": {}
        }
        """,
        [P65()]);

    private readonly SimulatedWmi2Ec _ec = SimulatedWmi2Ec.Typical();
    private readonly FakeEcLock _lock = new();
    private readonly ListLog _log = new();
    private readonly EcWorker _worker;
    private readonly string _folder = Directory.CreateTempSubdirectory("mtool-wmi2-fan-").FullName;
    private readonly Wmi2SessionLock _sessionLock = new();
    private bool _wmi2Only = true;

    public EcGatewayWmi2FanTests()
    {
        foreach (var (register, value) in ExperimentalFanTableTests.Gf63Table())
        {
            _ec[register] = value;
        }

        _worker = new EcWorker(new Wmi2WritableRegisters(_ec, _ec), _lock, TimeSpan.FromMilliseconds(50));
    }

    public void Dispose()
    {
        _worker.Dispose();
        _ec.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private PreStateStore FanStore => PreStateStore.ForWmi2Fans(_folder);

    private EcGateway Gateway(string firmware = TwoFans, bool dryRun = false) => new(
        _worker,
        new Wmi2GatewaySetup(
            List, new FirmwareInfo(firmware, ""), Wmi2LayoutCheck.Check(new Wmi2Status(0x02, 0xC1, 0x0D, 0xE4)), PreStateStore.ForWmi2(_folder),
            IsWmi2Only: () => _wmi2Only, SessionLock: _sessionLock, DryRun: dryRun, FanPreState: FanStore),
        _log);

    private async Task<EcGateway> TestedGateway(string firmware = TwoFans)
    {
        var gateway = Gateway(firmware);
        (await gateway.TestWmi2WritePathAsync()).Status.Should().Be(WriteStatus.Applied);
        return gateway;
    }

    private Wmi2WriteRequest[] WritesAfterTest => [.. _ec.Writes.Skip(1)];

    private byte[] Cpu => [.. Enumerable.Range(0x72, 7).Select(r => _ec[(byte)r])];

    private byte[] Gpu => [.. Enumerable.Range(0x8A, 7).Select(r => _ec[(byte)r])];

    [Fact]
    public async Task The_speeds_are_written_hottest_first_and_the_fan_mode_last()
    {
        var gateway = await TestedGateway();

        var outcome = await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        outcome.Status.Should().Be(WriteStatus.Applied);
        (Cpu, Gpu).Should().BeEquivalentTo((Speeds, Speeds));
        _ec[0xD4].Should().Be(0x8D);
        WritesAfterTest[0].Should().Be(Wmi2Writes.Request(0x78, 100));
        WritesAfterTest[^1].Should().Be(Wmi2Writes.Request(0xD4, 0x8D));
        WritesAfterTest.Should().OnlyContain(w => ExperimentalFanTable.IsSpeedRegister(w.Register) || w.Register == 0xD4);
    }

    [Fact]
    public async Task The_laptops_own_table_is_saved_before_the_first_speed_in_a_file_of_its_own()
    {
        var gateway = await TestedGateway();
        FanStore.Exists.Should().BeFalse("snapshots of earlier versions hold no fan table and stay valid");

        await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        FanStore.FilePath.Should().EndWith(FanFile);
        FanStore.Load()!.Registers.Should().HaveCount(26).And.Contain(new RegisterValue(0x78, 85));
    }

    [Fact]
    public async Task Speeds_already_there_are_not_written_again()
    {
        var gateway = await TestedGateway();
        await gateway.ApplyWmi2FanSpeedsAsync(Wanted);
        var writes = _ec.Writes.Count;

        var outcome = await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        outcome.Status.Should().Be(WriteStatus.Applied);
        outcome.Write.Should().BeNull();
        _ec.Writes.Should().HaveCount(writes);
    }

    [Fact]
    public async Task On_a_single_fan_laptop_the_second_table_is_left_alone()
    {
        _ec[0x8A] = 0xFF;
        var gateway = await TestedGateway(OneFan);

        (await gateway.ApplyWmi2FanSpeedsAsync(Wanted)).Rejection.Should().Be(Wmi2Rejection.ValueNotAllowed, "speeds for two fans");
        var outcome = await gateway.ApplyWmi2FanSpeedsAsync(Wanted with { Gpu = null });

        outcome.Status.Should().Be(WriteStatus.Applied);
        WritesAfterTest.Should().NotContain(w => w.Register >= 0x8A && w.Register <= 0x90);
    }

    [Fact]
    public async Task A_curve_that_is_slow_when_hot_is_refused()
    {
        var gateway = await TestedGateway();

        var outcome = await gateway.ApplyWmi2FanSpeedsAsync(Wanted with { Gpu = [0, 10, 20, 30, 40, 50, 60] });

        outcome.Rejection.Should().Be(Wmi2Rejection.UnsafeFanCurve);
        WritesAfterTest.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0x6B, 0x10)]
    [InlineData(0x78, 130)] // GhostDeck: boards whose own top speed is 130 %
    public async Task A_table_m_tool_could_not_put_back_closes_only_the_curve(byte register, byte value)
    {
        _ec[register] = value;
        var gateway = await TestedGateway();

        (await gateway.ApplyWmi2FanSpeedsAsync(Wanted)).Rejection.Should().Be(Wmi2Rejection.FanTableUnusable);
        WritesAfterTest.Should().BeEmpty();
        FanStore.Exists.Should().BeFalse();

        (await gateway.ApplyWmi2Async(new Wmi2Change.Performance(PerformanceMode.High))).Status.Should().Be(WriteStatus.Applied);
    }

    [Fact]
    public async Task A_fan_mode_outside_the_layout_refuses_the_speeds()
    {
        var gateway = await TestedGateway();
        _ec[0xD4] = 0x00;

        (await gateway.ApplyWmi2FanSpeedsAsync(Wanted)).Rejection.Should().Be(Wmi2Rejection.CurrentOutsideLayout);

        WritesAfterTest.Should().BeEmpty();
    }

    // --- the same conditions as every WMI2 write ---

    [Fact]
    public async Task The_write_path_test_comes_first()
    {
        (await Gateway().ApplyWmi2FanSpeedsAsync(Wanted)).Block.Should().Be(Wmi2WriteBlock.WritePathNotTested);

        _ec.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task The_wmi2_only_probe_is_asked_again()
    {
        var gateway = await TestedGateway();
        _wmi2Only = false;

        (await gateway.ApplyWmi2FanSpeedsAsync(Wanted)).Block.Should().Be(Wmi2WriteBlock.NotWmi2Only);

        WritesAfterTest.Should().BeEmpty();
    }

    [Fact]
    public async Task Dry_run_writes_nothing()
    {
        (await Gateway(dryRun: true).ApplyWmi2FanSpeedsAsync(Wanted)).Status.Should().Be(WriteStatus.DryRun);

        _ec.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task An_unreachable_ec_changes_nothing_and_does_not_lock()
    {
        var gateway = await TestedGateway();
        _lock.Available = false;

        (await gateway.ApplyWmi2FanSpeedsAsync(Wanted)).Problem.Should().Be(Wmi2GatewayProblem.Unreachable);

        _sessionLock.Reason.Should().BeNull();
    }

    [Fact]
    public async Task A_p65_gateway_refuses_untouched()
    {
        var p65 = new EcGateway(_worker, new WritePolicy(FirmwareSupported: true, PreStateSaved: true, DryRun: false, PortAvailable: false), _log);

        (await p65.ApplyWmi2FanSpeedsAsync(Wanted)).Problem.Should().Be(Wmi2GatewayProblem.WrongGateway);
        (await p65.RestoreWmi2FanSpeedsAsync()).Problem.Should().Be(Wmi2GatewayProblem.WrongGateway);

        _ec.Reads.Should().BeEmpty();
    }

    // --- the snapshot ---

    [Theory]
    [InlineData("{", Wmi2GatewayProblem.PreStateUnreadable)]
    [InlineData(null, Wmi2GatewayProblem.PreStateOtherFirmware)]
    public async Task A_fan_snapshot_that_cannot_be_used_closes_the_curve_and_is_kept(string? text, Wmi2GatewayProblem problem)
    {
        var gateway = await TestedGateway();
        await gateway.ApplyWmi2FanSpeedsAsync(Wanted);
        File.WriteAllText(FanStore.FilePath, text ?? File.ReadAllText(FanStore.FilePath).Replace(TwoFans, "15M3EMS1.104"));
        var kept = File.ReadAllText(FanStore.FilePath);
        var writes = _ec.Writes.Count;

        var change = await gateway.ApplyWmi2FanSpeedsAsync(Wanted with { Cpu = [100, 100, 100, 100, 100, 100, 100] });
        var back = await gateway.RestoreWmi2FanSpeedsAsync();

        new[] { change, back }.Should().OnlyContain(o => o.Block == Wmi2WriteBlock.NoPreState && o.Problem == problem);
        _ec.Writes.Should().HaveCount(writes);
        File.ReadAllText(FanStore.FilePath).Should().Be(kept);
    }

    [Theory]
    [InlineData(0x78, 130)]
    [InlineData(0x78, 0)] // edited so that the fan slows down when hot
    [InlineData(0x6B, 0x10)]
    public async Task A_saved_table_that_could_not_be_put_back_closes_the_curve(byte register, byte value)
    {
        var table = ExperimentalFanTableTests.Gf63Table();
        table[register] = value;
        FanStore.SaveIfMissing(new PreMToolState(TwoFans, "", DateTimeOffset.UnixEpoch, [.. table.Select(r => new RegisterValue(r.Key, r.Value))]));
        var gateway = await TestedGateway();

        var change = await gateway.ApplyWmi2FanSpeedsAsync(Wanted);
        var back = await gateway.RestoreWmi2FanSpeedsAsync();

        new[] { change, back }.Should().OnlyContain(o => o.Rejection == Wmi2Rejection.FanTableUnusable);
        WritesAfterTest.Should().BeEmpty();
    }

    [Fact]
    public async Task A_fan_table_that_reads_differently_twice_is_not_saved()
    {
        var gateway = await TestedGateway();
        byte noise = 0;
        _ec.ReadAnswer = r => r.Sub == 0x73 ? FakeWmi2Methods.Packet((byte)(40 + (noise++ % 3))) : null;

        (await gateway.ApplyWmi2FanSpeedsAsync(Wanted)).Problem.Should().Be(Wmi2GatewayProblem.PreStateNotTaken);

        FanStore.Exists.Should().BeFalse();
        WritesAfterTest.Should().BeEmpty();
    }

    [Fact]
    public async Task The_window_reads_only_the_fan_table_and_the_fan_mode()
    {
        var table = await Gateway(OneFan).ReadFanTableAsync();

        table.Gpu.Should().BeNull();
        (table.IsEditable, table.IsOn, table.CanRestore).Should().Be((true, false, false));
        _ec.Reads.Select(r => r.Sub).Should().BeEquivalentTo(ExperimentalFanTable.Registers.Append((byte)0xD4));
        _ec.Writes.Should().BeEmpty();
    }

    // --- the session's record (17d) ---

    [Fact]
    public async Task A_curve_says_everything_it_wrote()
    {
        var outcome = await (await TestedGateway()).ApplyWmi2FanSpeedsAsync(Wanted);

        var trace = outcome.Trace!;
        trace.Writes.Select(w => w.Write.Register).Should().Equal(WritesAfterTest.Select(w => w.Register));
        trace.Writes.Should().OnlyContain(w => w.ReadBack == EcReadBack.Ok);
        (trace.Before[0x78], trace.Before[0xD4]).Should().Be((85, 0x0D));
    }

    [Fact]
    public async Task A_curve_that_wrote_nothing_has_no_trace()
    {
        var gateway = await TestedGateway();
        await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        (await gateway.ApplyWmi2FanSpeedsAsync(Wanted)).Trace.Should().BeNull("it was already there");
        (await Gateway(dryRun: true).RestoreWmi2FanSpeedsAsync()).Trace.Should().BeNull();
        (await gateway.ApplyWmi2FanSpeedsAsync(new FanSpeeds([1], null))).Trace.Should().BeNull("it was refused");
    }

    [Theory]
    [InlineData(true, EcReadBack.Failed)]
    [InlineData(false, EcReadBack.Differs)]
    public async Task A_curve_that_fails_ends_its_trace_at_the_byte_that_failed(bool throws, EcReadBack expected)
    {
        var gateway = await TestedGateway();
        _ec.WriteAnswer = request =>
        {
            if (throws && request.Register == 0x76)
            {
                throw new EcAccessException("gone");
            }

            // This one still arrives; the next one does not.
            _ec.IgnoresWrites |= !throws && request.Register == 0x77;

            return null;
        };

        var trace = (await gateway.ApplyWmi2FanSpeedsAsync(Wanted)).Trace!;

        trace.Writes.Select(w => (w.Write.Register, w.ReadBack)).Should().Equal(
            ((byte)0x78, EcReadBack.Ok), ((byte)0x77, EcReadBack.Ok), ((byte)0x76, expected));
        trace.Plan.Should().HaveCount(15);
    }

    // --- failure ---

    [Theory]
    [InlineData(0x0D)]
    [InlineData(0x8D)] // MSI Center's own curve was on
    public async Task A_speed_that_fails_puts_the_whole_table_and_the_mode_back_and_locks(byte mode)
    {
        _ec[0xD4] = mode;
        var gateway = await TestedGateway();
        _ec.WriteAnswer = w => w is { Register: 0x8C, Value: 50 } ? FakeWmi2Methods.Packet(0, status: 0) : null;

        var outcome = await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        outcome.Status.Should().Be(WriteStatus.FailedRecovered);
        outcome.Problem.Should().Be(Wmi2GatewayProblem.WriteFailed);
        outcome.Write.Should().Be(new RegisterWrite(0x8C, 50));
        (Cpu, Gpu).Should().BeEquivalentTo((OwnSpeeds, OwnSpeeds));
        _ec[0xD4].Should().Be(mode);
        (await gateway.ApplyWmi2Async(new Wmi2Change.CoolerBoost(true))).Block.Should().Be(Wmi2WriteBlock.SessionLocked);
        (await gateway.RestoreWmi2FanSpeedsAsync()).Block.Should().Be(Wmi2WriteBlock.SessionLocked);
    }

    [Fact]
    public async Task When_a_speed_cannot_be_put_back_the_laptop_runs_the_fan()
    {
        _ec[0xD4] = 0x8D;
        var gateway = await TestedGateway();
        _ec.WriteAnswer = w => w.Register == 0x8C ? FakeWmi2Methods.Packet(0, status: 0) : null;

        var outcome = await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        outcome.Status.Should().Be(WriteStatus.FailedUnrecovered);
        _ec[0xD4].Should().Be(0x0D);
    }

    [Fact]
    public async Task A_speed_set_back_by_another_program_after_its_check_is_noticed()
    {
        var gateway = await TestedGateway();
        _ec.WriteAnswer = w =>
        {
            if (w is { Register: 0xD4, Value: 0x8D })
            {
                _ec[0x78] = 85;
            }

            return null;
        };

        var outcome = await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        outcome.Status.Should().Be(WriteStatus.FailedRecovered);
        outcome.Problem.Should().Be(Wmi2GatewayProblem.ReadBackDiffers);
        (Cpu, Gpu).Should().BeEquivalentTo((OwnSpeeds, OwnSpeeds));
        _ec[0xD4].Should().Be(0x0D);
    }

    // --- going back ---

    [Fact]
    public async Task The_laptops_own_speeds_come_back_with_the_auto_fan_mode()
    {
        byte[] own = [40, 45, 50, 55, 57, 65, 70]; // report #10: breaks the rules for a new curve
        _ec.Load(0x72, own);
        var gateway = await TestedGateway();
        await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        var outcome = await gateway.RestoreWmi2FanSpeedsAsync();

        outcome.Status.Should().Be(WriteStatus.Applied);
        (Cpu, Gpu).Should().BeEquivalentTo((own, OwnSpeeds));
        _ec[0xD4].Should().Be(0x0D);
    }

    [Fact]
    public async Task Without_a_fan_snapshot_there_is_nothing_to_go_back_to()
    {
        var gateway = await TestedGateway();

        (await gateway.RestoreWmi2FanSpeedsAsync()).Block.Should().Be(Wmi2WriteBlock.NoPreState);
        (await gateway.RevertWmi2Async()).Should().HaveCount(4, "M-Tool never wrote a fan speed here");

        FanStore.Exists.Should().BeFalse();
    }

    [Fact]
    public async Task Back_to_before_m_tool_ends_with_the_saved_fan_mode()
    {
        _ec[0xD4] = 0x1D;
        var gateway = await TestedGateway();
        await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        var outcomes = await gateway.RevertWmi2Async();

        outcomes.Select(o => o.Register).Should().Equal(0x72, 0x98, 0xD2, 0xD4, 0xD7);
        outcomes.Should().OnlyContain(o => o.Status == WriteStatus.Applied);
        (Cpu, Gpu).Should().BeEquivalentTo((OwnSpeeds, OwnSpeeds));
        _ec[0xD4].Should().Be(0x1D);
    }

    [Fact]
    public async Task A_curve_cut_off_half_way_can_still_be_undone_after_a_restart()
    {
        await (await TestedGateway()).ApplyWmi2FanSpeedsAsync(Wanted);
        _ec.Load(0x72, 0, 20, 40, 50, 60, 50, 80);
        var restarted = await TestedGateway();

        (await restarted.RestoreWmi2FanSpeedsAsync()).Status.Should().Be(WriteStatus.Applied);

        (Cpu, Gpu).Should().BeEquivalentTo((OwnSpeeds, OwnSpeeds));
        _ec[0xD4].Should().Be(0x0D);
    }

    [Fact]
    public async Task A_failed_repair_of_a_half_written_curve_leaves_the_fan_to_the_laptop()
    {
        await (await TestedGateway()).ApplyWmi2FanSpeedsAsync(Wanted);
        _ec.Load(0x72, 0, 20, 40, 50, 60, 50, 80);
        var restarted = await TestedGateway();
        _ec.WriteAnswer = w => w is { Register: 0x74, Value: 48 } ? FakeWmi2Methods.Packet(0, status: 0) : null;

        var outcome = await restarted.RestoreWmi2FanSpeedsAsync();

        outcome.Status.Should().Be(WriteStatus.FailedUnrecovered);
        _ec[0xD4].Should().Be(0x0D);
    }

    [Theory]
    [InlineData(new byte[] { 38, 43, 48, 54, 60, 70, 85 }, 0x8D)]
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 0, 1 }, 0x0D)] // too slow when hot: put back, not turned on
    public async Task A_curve_msi_had_turned_on_comes_back_on_only_if_it_is_safe(byte[] own, byte mode)
    {
        _ec[0xD4] = 0x8D;
        _ec.Load(0x72, own);
        var gateway = await TestedGateway();
        await gateway.ApplyWmi2FanSpeedsAsync(Wanted);

        await gateway.RevertWmi2Async();

        Cpu.Should().Equal(own);
        _ec[0xD4].Should().Be(mode);
    }

    [Fact]
    public async Task A_refused_curve_saves_nothing_to_go_back_to()
    {
        var gateway = await TestedGateway();

        await gateway.ApplyWmi2FanSpeedsAsync(Wanted with { Gpu = [0, 0, 0, 0, 0, 0, 0] });
        await Gateway(dryRun: true).ApplyWmi2FanSpeedsAsync(Wanted);

        FanStore.Exists.Should().BeFalse();
    }

    [Fact]
    public async Task Back_to_before_m_tool_can_be_cancelled_before_the_speeds()
    {
        var gateway = await TestedGateway();
        await gateway.ApplyWmi2FanSpeedsAsync(Wanted);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var outcomes = await gateway.RevertWmi2Async(cancelled.Token);

        outcomes.Should().HaveCount(5).And.OnlyContain(o => o.Problem == Wmi2GatewayProblem.Cancelled);
        Cpu.Should().Equal(Speeds);
    }

    [Fact]
    public async Task Only_the_approved_registers_are_ever_read_or_written()
    {
        var gateway = await TestedGateway();
        await gateway.ApplyWmi2FanSpeedsAsync(Wanted);
        await gateway.RevertWmi2Async();

        _ec.Reads.Should().OnlyContain(r => r.Method == Wmi2Calls.GetData
            && (Wmi2WriteCeiling.Registers.Contains(r.Sub) || ExperimentalFanTable.Registers.Contains(r.Sub)));
        _ec.Writes.Should().OnlyContain(w => Wmi2WriteCeiling.Registers.Contains(w.Register) || ExperimentalFanTable.IsSpeedRegister(w.Register));
    }
}
