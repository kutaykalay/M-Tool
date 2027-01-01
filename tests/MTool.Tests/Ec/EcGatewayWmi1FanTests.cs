using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;
using MTool.Core.Settings;
using MTool.Tests.Fakes;

namespace MTool.Tests.Ec;

/// <summary>Fan speeds on a WMI1 laptop other than the P65 (plan asama17, 17b): speeds and the fan mode, never a threshold.</summary>
public sealed class EcGatewayWmi1FanTests : IDisposable
{
    private const string Gf63 = "16R5EMS1.102";
    private static readonly byte[] Speeds = [0, 30, 50, 60, 70, 80, 100];
    private static readonly byte[] OwnSpeeds = [38, 43, 48, 54, 60, 70, 85];
    private static readonly FanSpeeds Wanted = new([.. Speeds.Select(s => (int)s)], [.. Speeds.Select(s => (int)s)]);

    private static readonly Wmi1FirmwareList List =
        Wmi1FirmwareList.LoadEmbedded(DeviceConfigLoader.LoadEmbedded(new ListLog()), new ListLog())!;

    private readonly FakeEcRegisters _ec = new();
    private readonly ListLog _log = new();
    private readonly EcWorker _worker;
    private readonly string _folder = Directory.CreateTempSubdirectory("mtool-wmi1-fan-").FullName;

    public EcGatewayWmi1FanTests()
    {
        foreach (var (register, value) in ExperimentalFanTableTests.Gf63Table())
        {
            _ec[register] = value;
        }

        (_ec[0xF2], _ec[0xF4]) = (0xC1, 0x1D);
        _worker = new EcWorker(_ec, new FakeEcLock(), TimeSpan.FromMilliseconds(50));
    }

    public void Dispose()
    {
        _worker.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private PreStateStore Store => PreStateStore.ForWmi1(_folder);

    private PreStateStore FanStore => PreStateStore.ForWmi1Fans(_folder);

    private void SaveOwnTable(byte register, byte value)
    {
        var table = ExperimentalFanTableTests.Gf63Table();
        table[register] = value;
        FanStore.SaveIfMissing(new PreMToolState(Gf63, "", DateTimeOffset.UnixEpoch, [.. table.Select(r => new RegisterValue(r.Key, r.Value))]));
    }

    private EcGateway Gateway(string firmware = Gf63, bool singleFan = false)
    {
        var info = new FirmwareInfo(firmware, "");
        return new EcGateway(
            _worker, new Wmi1GatewaySetup(info, List.GroupOf(info)!, Store, FanStore, SingleFan: singleFan), _log, EcAccessRetry.Default with { Sleep = _ => { } });
    }

    private static Wmi1Change Curve(FanSpeeds? speeds = null) => new Wmi1Change.Curve(speeds ?? Wanted);

    private byte[] Cpu => [.. _ec.ReadBlock(0x72, 7)];

    private byte[] Gpu => [.. _ec.ReadBlock(0x8A, 7)];

    private void NoThresholdWasWritten() =>
        _ec.Writes.Should().OnlyContain(w => ExperimentalFanTable.SpeedRegisters.Contains(w.Register) || w.Register == 0xF2 || w.Register == 0xF4);

    [Fact]
    public async Task The_speeds_are_written_hottest_first_and_the_fan_mode_last()
    {
        var outcome = await Gateway().ApplyWmi1Async(Curve());

        outcome.Status.Should().Be(WriteStatus.Applied);
        (Cpu, Gpu).Should().BeEquivalentTo((Speeds, Speeds));
        _ec[0xF4].Should().Be(0x8D);
        _ec.Writes[0].Should().Be(((byte)0xF2, (byte)0xC1), "the write path is tested first");
        _ec.Writes[1].Should().Be(((byte)0x78, (byte)100));
        _ec.Writes[^1].Should().Be(((byte)0xF4, (byte)0x8D));
        NoThresholdWasWritten();
        FanStore.Load()!.Registers.Should().HaveCount(26).And.Contain(new RegisterValue(0x78, 85), "the laptop's own speeds are saved first");
    }

    [Fact]
    public async Task The_oldest_group_uses_its_own_advanced_byte()
    {
        _ec[0xF4] = 0x0C;

        (await Gateway("16P5EMS1.103").ApplyWmi1Async(Curve())).Status.Should().Be(WriteStatus.Applied);

        _ec[0xF4].Should().Be(0x8C);
    }

    [Fact]
    public async Task On_a_single_fan_laptop_the_second_table_is_left_alone()
    {
        _ec[0x8A] = 0xFF; // nobody reads it as a table

        var outcome = await Gateway(singleFan: true).ApplyWmi1Async(Curve(Wanted with { Gpu = null }));

        outcome.Status.Should().Be(WriteStatus.Applied);
        Cpu.Should().Equal(Speeds);
        _ec.Writes.Should().NotContain(w => w.Register >= 0x8A && w.Register <= 0x90);
    }

    [Fact]
    public async Task Speeds_for_the_wrong_number_of_fans_are_refused()
    {
        (await Gateway().ApplyWmi1Async(Curve(Wanted with { Gpu = null }))).Status.Should().Be(WriteStatus.Rejected);
        (await Gateway(singleFan: true).ApplyWmi1Async(Curve())).Status.Should().Be(WriteStatus.Rejected);

        _ec.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_curve_that_is_slow_when_hot_is_refused_with_the_reason()
    {
        var outcome = await Gateway().ApplyWmi1Async(Curve(Wanted with { Gpu = [0, 10, 20, 30, 40, 50, 60] }));

        outcome.Status.Should().Be(WriteStatus.Rejected);
        outcome.Message.Should().Contain("GPU").And.Contain("75");
        _ec.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0x6B, 0x10)] // not a fan table
    [InlineData(0x78, 130)] // over 100 %: M-Tool could not put it back
    public async Task A_table_m_tool_could_not_put_back_closes_only_the_curve(byte register, byte value)
    {
        _ec[register] = value;
        var gateway = Gateway();

        (await gateway.ApplyWmi1Async(Curve())).Status.Should().Be(WriteStatus.Rejected);
        _ec.Writes.Should().BeEmpty();

        (await gateway.ApplyWmi1Async(new Wmi1Change.Performance(PerformanceMode.Eco))).Status.Should().Be(WriteStatus.Applied);
        (await gateway.RevertWmi1Async()).Status.Should().Be(WriteStatus.Applied);
        (_ec[0xF2], _ec[register]).Should().Be((0xC1, value));
    }

    [Fact]
    public async Task A_saved_table_that_could_not_be_put_back_closes_the_curve_too()
    {
        SaveOwnTable(0x78, 130);

        (await Gateway().ApplyWmi1Async(Curve())).Status.Should().Be(WriteStatus.Rejected);

        _ec.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0x1D)]
    [InlineData(0x8D)]
    public async Task A_speed_that_does_not_hold_puts_the_whole_table_and_the_mode_back(byte mode)
    {
        _ec[0xF4] = mode;
        var gateway = Gateway();
        _ec.AfterWrite = register => { if (register == 0x8C && _ec[0x8C] == 50) { _ec[0x8C] = 49; } };

        var outcome = await gateway.ApplyWmi1Async(Curve());

        outcome.Status.Should().Be(WriteStatus.FailedRecovered);
        (Cpu, Gpu).Should().BeEquivalentTo((OwnSpeeds, OwnSpeeds));
        _ec[0xF4].Should().Be(mode);
        gateway.Wmi1LockReason.Should().NotBeNull();
        NoThresholdWasWritten();
    }

    [Fact]
    public async Task When_a_speed_cannot_be_put_back_the_laptop_runs_the_fan()
    {
        _ec[0xF4] = 0x8D;
        _ec.AfterWrite = register => { if (register == 0x8C) { _ec[0x8C] = 1; } };

        var outcome = await Gateway().ApplyWmi1Async(Curve());

        outcome.Status.Should().Be(WriteStatus.FailedUnrecovered);
        _ec[0xF4].Should().Be(0x0D);
    }

    [Fact]
    public async Task A_failure_never_writes_the_p65s_factory_table_or_a_port_register()
    {
        _ec.StuckRegisters.UnionWith(ExperimentalFanTable.SpeedRegisters);

        await Gateway().ApplyWmi1Async(Curve());

        NoThresholdWasWritten();
        var own = ExperimentalFanTableTests.Gf63Table();
        var wanted = ExperimentalFanTable.Writes(Wanted, singleFan: false)!.ToDictionary(w => w.Register, w => w.Value);
        _ec.Writes.Where(w => ExperimentalFanTable.IsSpeedRegister(w.Register)).Should()
            .OnlyContain(w => w.Value == wanted[w.Register] || w.Value == own[w.Register]);
    }

    [Fact]
    public async Task Own_speeds_come_back_with_the_auto_fan_mode()
    {
        // Real tables break the hot-end rules for new curves (report #10: 70 % at the top): going back must still work.
        byte[] own = [40, 45, 50, 55, 57, 65, 70];
        _ec.Load(0x72, own);
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Curve());

        var outcome = await gateway.ApplyWmi1Async(new Wmi1Change.OwnFanSpeeds());

        outcome.Status.Should().Be(WriteStatus.Applied);
        (Cpu, Gpu).Should().BeEquivalentTo((own, OwnSpeeds));
        _ec[0xF4].Should().Be(0x0D);
    }

    [Fact]
    public async Task Back_to_before_m_tool_restores_the_speeds_and_both_modes()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Curve());
        await gateway.ApplyWmi1Async(new Wmi1Change.Performance(PerformanceMode.Turbo));

        (await gateway.RevertWmi1Async()).Status.Should().Be(WriteStatus.Applied);

        (Cpu, Gpu).Should().BeEquivalentTo((OwnSpeeds, OwnSpeeds));
        (_ec[0xF2], _ec[0xF4]).Should().Be((0xC1, 0x1D));
        NoThresholdWasWritten();
    }

    [Fact]
    public async Task Back_to_before_m_tool_does_not_claim_success_over_a_table_that_no_longer_reads_as_one()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Curve());
        _ec[0x6B] = 0x10;
        _ec.Writes.Clear();

        (await gateway.RevertWmi1Async()).Status.Should().Be(WriteStatus.Rejected);

        _ec.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_curve_cut_off_half_way_can_still_be_undone_after_a_restart()
    {
        // Power loss in the middle: speeds that fall, in a table that is on.
        await Gateway().ApplyWmi1Async(Curve());
        _ec.Load(0x72, 0, 20, 40, 50, 60, 50, 80);
        (await Gateway().ApplyWmi1Async(Curve())).Status.Should().Be(WriteStatus.Rejected, "a new curve needs a table M-Tool could put back");

        (await Gateway().RevertWmi1Async()).Status.Should().Be(WriteStatus.Applied);

        (Cpu, Gpu).Should().BeEquivalentTo((OwnSpeeds, OwnSpeeds));
        _ec[0xF4].Should().Be(0x1D);
    }

    [Fact]
    public async Task A_failed_repair_of_a_half_written_curve_leaves_the_fan_to_the_laptop()
    {
        await Gateway().ApplyWmi1Async(Curve());
        _ec.Load(0x72, 0, 20, 40, 50, 60, 50, 80);
        _ec.StuckRegisters.Add(0x74);

        var outcome = await Gateway().RevertWmi1Async();

        outcome.Status.Should().Be(WriteStatus.FailedUnrecovered);
        _ec[0xF4].Should().Be(0x0D);
    }

    [Fact]
    public async Task A_curve_m_tool_never_wrote_is_not_undone()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(new Wmi1Change.Performance(PerformanceMode.Turbo));
        (await gateway.ApplyWmi1Async(Curve(Wanted with { Gpu = [0, 0, 0, 0, 0, 0, 0] }))).Status.Should().Be(WriteStatus.Rejected);
        FanStore.Exists.Should().BeFalse("a refused curve saves nothing");
        _ec[0x78] = 130; // set in MSI Center

        (await gateway.RevertWmi1Async()).Status.Should().Be(WriteStatus.Applied);
        (await gateway.ApplyWmi1Async(new Wmi1Change.OwnFanSpeeds())).Status.Should().Be(WriteStatus.Rejected);

        (_ec[0xF2], _ec[0x78]).Should().Be((0xC1, 130));
    }

    [Fact]
    public async Task Own_speeds_too_slow_when_hot_are_put_back_but_not_turned_on()
    {
        _ec[0xF4] = 0x8D;
        _ec.Load(0x72, 0, 0, 0, 0, 0, 0, 1);
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Curve());

        (await gateway.RevertWmi1Async()).Status.Should().Be(WriteStatus.Applied);

        Cpu.Should().Equal(0, 0, 0, 0, 0, 0, 1);
        _ec[0xF4].Should().Be(0x0D);
    }

    [Fact]
    public async Task A_mode_that_moves_while_the_speeds_are_written_is_noticed()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Curve());
        var once = false;
        _ec.AfterWrite = register => { if (register == 0x72 && !once) { once = true; _ec[0xF4] = 0x0D; } };

        var outcome = await gateway.ApplyWmi1Async(Curve(Wanted with { Cpu = [10, 30, 50, 60, 70, 80, 100] }));

        outcome.Status.Should().Be(WriteStatus.FailedRecovered);
        (_ec[0x72], _ec[0xF4]).Should().Be((0, 0x8D));
    }

    [Fact]
    public async Task A_mode_change_reads_no_fan_table_after_the_snapshot()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(new Wmi1Change.Performance(PerformanceMode.Eco));
        var read = new List<byte>();
        _ec.ReadHook = register => { read.Add(register); return null; };

        await gateway.ApplyWmi1Async(new Wmi1Change.Performance(PerformanceMode.High));

        read.Should().OnlyContain(r => r == 0xF2 || r == 0xF4);
    }

    // --- what the curve window reads ---

    [Fact]
    public async Task The_window_reads_the_table_without_writing()
    {
        var table = await Gateway().ReadFanTableAsync();

        table.Cpu.Points.Select(p => p.UpThresholdC).Should().Equal(0, 55, 64, 73, 76, 82, 88);
        table.Gpu!.Points.Select(p => p.SpeedPercent).Should().Equal(OwnSpeeds.Select(s => (int)s));
        (table.IsEditable, table.IsOn, table.CanRestore).Should().Be((true, false, false));
        _ec.Writes.Should().BeEmpty();
        Store.Exists.Should().BeFalse();
    }

    [Fact]
    public async Task After_a_curve_the_window_says_it_is_on_and_can_be_undone()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Curve());

        var table = await gateway.ReadFanTableAsync();

        (table.IsEditable, table.IsOn, table.CanRestore).Should().Be((true, true, true));
    }

    [Fact]
    public async Task A_single_fan_laptop_has_no_second_curve_and_an_odd_table_is_not_editable()
    {
        _ec[0x78] = 130;

        var table = await Gateway(singleFan: true).ReadFanTableAsync();

        table.Gpu.Should().BeNull();
        table.IsEditable.Should().BeFalse();
    }

    [Fact]
    public async Task The_p65s_gateway_has_no_such_table()
    {
        var p65 = new EcGateway(_worker, new WritePolicy(FirmwareSupported: true, PreStateSaved: true, DryRun: false, PortAvailable: false), _log);

        await p65.Invoking(g => g.ReadFanTableAsync()).Should().ThrowAsync<InvalidOperationException>();
        _ec.Accesses.Should().Be(0);
    }

    // --- the second gate, whoever made the plan ---

    private static bool Allowed(IReadOnlyList<RegisterWrite> plan, bool singleFan = false, byte savedMode = 0x0D)
    {
        var table = ExperimentalFanTableTests.Gf63Table();
        (table[0xF2], table[0xF4]) = (0xC1, savedMode);
        return Wmi1WriteRules.IsAllowedPlan(plan, List.GroupOf(new FirmwareInfo(Gf63, ""))!, table, table, table, singleFan);
    }

    private static List<RegisterWrite> FullPlan() =>
        [.. ExperimentalFanTable.Writes(Wanted, singleFan: false)!, new RegisterWrite(0xF4, 0x8D)];

    [Fact]
    public void The_gate_lets_a_safe_curve_through_and_the_saved_speeds()
    {
        Allowed(FullPlan()).Should().BeTrue();
        Allowed([new(0x78, 85), new(0xF4, 0x0D)]).Should().BeTrue();
    }

    [Theory]
    [InlineData(0x78, 101)]
    [InlineData(0x78, 20)] // the curve falls
    [InlineData(0x6A, 55)] // a threshold, even its own value
    [InlineData(0x7A, 3)] // a down offset
    [InlineData(0x98, 0x80)]
    [InlineData(0xEF, 0xD0)]
    public void The_gate_refuses_one_bad_byte_in_a_good_plan(byte register, byte value)
    {
        var plan = FullPlan();
        plan.RemoveAll(w => w.Register == register);
        plan.Add(new RegisterWrite(register, value));

        Allowed(plan).Should().BeFalse();
    }

    [Fact]
    public void The_gate_refuses_the_curve_mode_alone_and_the_second_table_of_a_single_fan_laptop()
    {
        Allowed([new(0xF4, 0x8D)]).Should().BeFalse();
        Allowed(FullPlan(), singleFan: true).Should().BeFalse();
        Allowed([new(0x78, 85), new(0xF4, 0x8D)]).Should().BeTrue("this laptop's own table passes the rules for a new curve");
    }
}
