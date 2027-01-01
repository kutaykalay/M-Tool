using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;
using MTool.Core.Settings;
using MTool.Tests.Fakes;

namespace MTool.Tests.Ec;

/// <summary>
/// The experimental write path of WMI1 laptops (plan asama17): two mode registers, the laptop's own values as the
/// only way back, and never anything of the P65's.
/// </summary>
public sealed class EcGatewayWmi1Tests : IDisposable
{
    private const string Gf63 = "16R5EMS1.102";

    private static readonly Wmi1FirmwareList List =
        Wmi1FirmwareList.LoadEmbedded(DeviceConfigLoader.LoadEmbedded(new ListLog()), new ListLog())!;

    private readonly FakeEcRegisters _ec = Gf63Memory();
    private readonly ListLog _log = new();
    private readonly EcWorker _worker;
    private readonly string _folder = Directory.CreateTempSubdirectory("mtool-wmi1-gateway-").FullName;

    public EcGatewayWmi1Tests() => _worker = new EcWorker(_ec, new FakeEcLock(), TimeSpan.FromMilliseconds(50));

    public void Dispose()
    {
        _worker.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private PreStateStore Store => PreStateStore.ForWmi1(_folder);

    /// <summary>The bytes of report #18 (GF63 Thin 10SC, silent).</summary>
    private static FakeEcRegisters Gf63Memory()
    {
        var ec = new FakeEcRegisters();
        ec.LoadAscii(0xA0, Gf63);
        ec.Load(0x6A, 0x37, 0x40, 0x49, 0x4C, 0x52, 0x58);
        ec.Load(0x72, 0x26, 0x2B, 0x30, 0x36, 0x3C, 0x46, 0x55);
        ec.Load(0x82, 0x37, 0x3D, 0x43, 0x49, 0x4F, 0x55);
        ec.Load(0x8A, 0x26, 0x2B, 0x30, 0x36, 0x3C, 0x46, 0x55);
        ec.Load(0xF2, 0xC1);
        ec.Load(0xF4, 0x1D);
        return ec;
    }

    private EcGateway Gateway(string firmware = Gf63)
    {
        var info = new FirmwareInfo(firmware, "");
        return new EcGateway(
            _worker, new Wmi1GatewaySetup(info, List.GroupOf(info)!, Store, PreStateStore.ForWmi1Fans(_folder)), _log, EcAccessRetry.Default with { Sleep = _ => { } });
    }

    private static Wmi1Change Mode(PerformanceMode mode) => new Wmi1Change.Performance(mode);

    private static Wmi1Change Fan(FanMode mode) => new Wmi1Change.Fan(mode);

    [Fact]
    public async Task The_first_change_saves_the_laptop_tests_the_write_path_then_writes_and_reads_back()
    {
        var outcome = await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        outcome.Status.Should().Be(WriteStatus.Applied);
        outcome.IsExperimental.Should().BeTrue();
        _ec.Writes.Should().Equal((0xF2, 0xC1), (0xF2, 0xC4));
        var saved = Store.Load()!;
        saved.FirmwareVersion.Should().Be(Gf63);
        saved.Registers.Should().Contain(new RegisterValue(0xF2, 0xC1)).And.Contain(new RegisterValue(0xF4, 0x1D));
        saved.Registers.Should().HaveCount(28, "both fan tables are kept too, for the fan curve step");
    }

    [Fact]
    public async Task The_write_path_is_tested_once_per_session()
    {
        var gateway = Gateway();

        await gateway.ApplyWmi1Async(Mode(PerformanceMode.Turbo));
        await gateway.ApplyWmi1Async(Fan(FanMode.Auto));

        _ec.Writes.Should().Equal((0xF2, 0xC1), (0xF2, 0xC4), (0xF4, 0x0D));
    }

    [Fact]
    public async Task Opening_the_gateway_writes_and_reads_nothing()
    {
        var gateway = Gateway();
        await Task.Yield();

        gateway.Kind.Should().Be(EcGatewayKind.Wmi1Experimental);
        gateway.Wmi1LockReason.Should().BeNull();
        _ec.Accesses.Should().Be(0);
        Store.Exists.Should().BeFalse();
    }

    [Fact]
    public async Task A_mode_that_is_already_set_writes_nothing()
    {
        var outcome = await Gateway().ApplyWmi1Async(Fan(FanMode.Silent));

        outcome.Status.Should().Be(WriteStatus.Applied);
        _ec.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("17F2EMS1.105", 0x80, 0x0D)] // report #10
    [InlineData("17E8EMS1.101", 0x84, 0x0D)] // report #12
    public async Task A_performance_byte_no_software_has_set_is_accepted_and_the_fan_mode_carries_the_test(string firmware, byte performance, byte fan)
    {
        (_ec[0xF2], _ec[0xF4]) = (performance, fan);

        var outcome = await Gateway(firmware).ApplyWmi1Async(Mode(PerformanceMode.Balanced));

        outcome.Status.Should().Be(WriteStatus.Applied);
        _ec.Writes.Should().Equal((0xF4, fan), (0xF2, 0xC1));
    }

    [Theory]
    [InlineData("17F2EMS1.105", FanMode.Silent)] // msi-ec lists no silent mode for this group
    [InlineData(Gf63, FanMode.Advanced)] // turns on a fan table: not in this step
    public async Task A_fan_mode_the_laptop_or_this_step_does_not_have_is_refused(string firmware, FanMode mode)
    {
        var outcome = await Gateway(firmware).ApplyWmi1Async(Fan(mode));

        outcome.Status.Should().Be(WriteStatus.Rejected);
        _ec.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Turbo_is_refused_where_msi_ec_has_none()
    {
        _ec[0xF4] = 0x0C;

        var outcome = await Gateway("16P5EMS1.103").ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        outcome.Status.Should().Be(WriteStatus.Rejected);
        _ec.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task The_oldest_group_uses_its_own_auto_byte()
    {
        _ec[0xF4] = 0x8C;

        (await Gateway("16P5EMS1.103").ApplyWmi1Async(Fan(FanMode.Auto))).Status.Should().Be(WriteStatus.Applied);

        _ec[0xF4].Should().Be(0x0C);
    }

    [Theory]
    [InlineData(0xF2, 0x00)]
    [InlineData(0xF2, 0xFF)]
    [InlineData(0xF2, 0xC5)]
    [InlineData(0xF4, 0x00)]
    [InlineData(0xF4, 0x0C)] // the oldest group's byte on a newer laptop
    public async Task A_byte_the_layout_does_not_know_refuses_every_write_and_takes_no_snapshot(byte register, byte value)
    {
        _ec[register] = value;

        var outcome = await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Eco));

        outcome.Status.Should().Be(WriteStatus.Rejected);
        outcome.Message.Should().Contain($"0x{register:X2}=0x{value:X2}");
        _ec.Writes.Should().BeEmpty();
        Store.Exists.Should().BeFalse();
    }

    [Fact]
    public async Task A_write_that_does_not_hold_puts_the_old_value_back_and_locks_the_session()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Fan(FanMode.Auto)); // the test has passed
        _ec.Writes.Clear();
        _ec.AfterWrite = register => { if (register == 0xF2 && _ec[0xF2] == 0xC4) { _ec[0xF2] = 0xC2; } }; // MSI's software sets another mode

        var outcome = await gateway.ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        outcome.Status.Should().Be(WriteStatus.FailedRecovered);
        outcome.IsExperimental.Should().BeTrue();
        _ec[0xF2].Should().Be(0xC1);
        _ec.Writes.Should().Equal((0xF2, 0xC4), (0xF2, 0xC4), (0xF2, 0xC4), (0xF2, 0xC1));
        gateway.Wmi1LockReason.Should().Contain("Turbo");

        _ec.Writes.Clear();
        (await gateway.ApplyWmi1Async(Fan(FanMode.Silent))).Status.Should().Be(WriteStatus.Rejected);
        (await gateway.RevertWmi1Async()).Status.Should().Be(WriteStatus.Rejected);
        _ec.Writes.Should().BeEmpty();
        Directory.GetFiles(_folder).Should().OnlyContain(f => f.EndsWith("pre-mtool-state-wmi1.json"), "the lock ends with the session");
    }

    [Fact]
    public async Task When_the_old_value_cannot_be_written_back_the_fan_mode_goes_to_auto()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Mode(PerformanceMode.Eco));
        _ec.Writes.Clear();
        _ec.AfterWrite = register => { if (register == 0xF2) { _ec[0xF2] = 0xC0; } };

        var outcome = await gateway.ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        outcome.Status.Should().Be(WriteStatus.FailedUnrecovered);
        _ec[0xF4].Should().Be(0x0D);
    }

    [Theory]
    [InlineData(PerformanceMode.Turbo)]
    [InlineData(PerformanceMode.Eco)]
    public async Task No_failure_ever_touches_a_fan_table_or_the_port_registers(PerformanceMode mode)
    {
        // The P65's recovery writes its factory fan table and turns on Cooler Boost: here that would be wrong.
        _ec.StuckRegisters.UnionWith([0xF2, 0xF4]);

        var outcome = await Gateway().ApplyWmi1Async(Mode(mode));

        outcome.Status.Should().BeOneOf(WriteStatus.FailedRecovered, WriteStatus.FailedUnrecovered);
        _ec.Writes.Should().OnlyContain(w => w.Register == 0xF2 || w.Register == 0xF4);
    }

    [Fact]
    public async Task A_failed_fan_mode_does_not_turn_an_unset_performance_byte_into_balanced()
    {
        (_ec[0xF2], _ec[0xF4]) = (0x80, 0x0D);
        _ec.AfterWrite = register => { if (_ec[0xF4] == 0x1D) { _ec[0xF4] = 0x4D; } };

        var outcome = await Gateway().ApplyWmi1Async(Fan(FanMode.Silent));

        outcome.Status.Should().Be(WriteStatus.FailedRecovered);
        _ec[0xF2].Should().Be(0x80);
        _ec[0xF4].Should().Be(0x0D);
    }

    [Fact]
    public async Task When_the_test_fails_an_unset_performance_byte_that_was_never_written_stays_as_it_was()
    {
        (_ec[0xF2], _ec[0xF4]) = (0x80, 0x0D);
        _ec.AfterWrite = register => { if (register == 0xF4) { _ec[0xF4] = 0x4D; } };

        var outcome = await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Eco));

        outcome.Status.Should().Be(WriteStatus.FailedUnrecovered);
        _ec[0xF2].Should().Be(0x80);
        _ec.Writes.Should().NotContain(w => w.Register == 0xF2);
    }

    [Fact]
    public async Task Balanced_in_place_of_an_unset_byte_is_not_called_the_old_value()
    {
        (_ec[0xF2], _ec[0xF4]) = (0x80, 0x0D);
        _ec.AfterWrite = _ => { if (_ec[0xF2] == 0xC2) { _ec[0xF2] = 0xC0; } };

        var outcome = await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Eco));

        outcome.Status.Should().Be(WriteStatus.FailedUnrecovered);
        _ec[0xF2].Should().Be(0xC1);
        _ec.Writes.Where(w => w.Register == 0xF4).Should().ContainSingle("the test only: the fan mode had no trouble");
    }

    [Fact]
    public async Task A_write_that_throws_is_put_back_and_locks()
    {
        var gateway = Gateway();
        var thrown = false;
        _ec.AfterWrite = _ => { if (_ec[0xF2] == 0xC4 && !thrown) { thrown = true; throw new InvalidOperationException("WMI fault"); } };

        var outcome = await gateway.ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        outcome.Status.Should().Be(WriteStatus.FailedRecovered);
        _ec[0xF2].Should().Be(0xC1);
        gateway.Wmi1LockReason.Should().NotBeNull();
    }

    [Fact]
    public async Task A_failed_write_path_test_stops_before_the_change()
    {
        _ec.AfterWrite = _ => _ec[0xF2] = 0xC2;

        var outcome = await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        outcome.Status.Should().NotBe(WriteStatus.Applied);
        _ec.Writes.Should().NotContain((0xF2, 0xC4));
    }

    [Fact]
    public async Task Back_to_before_m_tool_restores_both_modes_even_a_curve_msi_had_turned_on()
    {
        _ec[0xF4] = 0x8D;
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Mode(PerformanceMode.Turbo));
        await gateway.ApplyWmi1Async(Fan(FanMode.Auto));

        var outcome = await gateway.RevertWmi1Async();

        outcome.Status.Should().Be(WriteStatus.Applied);
        (_ec[0xF2], _ec[0xF4]).Should().Be((0xC1, 0x8D));
    }

    [Fact]
    public async Task Back_to_before_m_tool_gives_balanced_where_no_software_had_set_a_mode()
    {
        _ec[0xF2] = 0x80;
        var gateway = Gateway();
        await gateway.ApplyWmi1Async(Mode(PerformanceMode.Eco));

        (await gateway.RevertWmi1Async()).Status.Should().Be(WriteStatus.Applied);

        _ec[0xF2].Should().Be(0xC1);
    }

    [Fact]
    public async Task The_snapshot_is_never_replaced_and_a_bios_update_of_the_same_family_keeps_it()
    {
        await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Turbo));

        var updated = Gateway("16R5EMS1.104");
        (await updated.RevertWmi1Async()).Status.Should().Be(WriteStatus.Applied);

        _ec[0xF2].Should().Be(0xC1);
        Store.Load()!.FirmwareVersion.Should().Be(Gf63);
    }

    [Fact]
    public async Task A_snapshot_of_another_laptop_or_an_unreadable_one_refuses_every_write()
    {
        await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Turbo));
        _ec.Writes.Clear();

        _ec[0xF4] = 0x0D;
        (await Gateway("17F2EMS1.105").ApplyWmi1Async(Mode(PerformanceMode.Eco))).Status.Should().Be(WriteStatus.Rejected);
        File.WriteAllText(Store.FilePath, "{");
        (await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Eco))).Status.Should().Be(WriteStatus.Rejected);

        _ec.Writes.Should().BeEmpty();
        File.ReadAllText(Store.FilePath).Should().Be("{");
    }

    [Fact]
    public async Task A_snapshot_whose_two_passes_differ_is_not_taken()
    {
        var reads = 0;
        _ec.ReadHook = register => register == 0x72 ? (byte)reads++ : null;

        var outcome = await Gateway().ApplyWmi1Async(Mode(PerformanceMode.Eco));

        outcome.Status.Should().Be(WriteStatus.Rejected);
        Store.Exists.Should().BeFalse();
        _ec.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task An_unreachable_ec_changes_nothing_and_does_not_lock()
    {
        var gateway = Gateway();
        _ec.AccessError = new EcAccessException("busy");

        (await gateway.ApplyWmi1Async(Mode(PerformanceMode.Eco))).Status.Should().Be(WriteStatus.Rejected);

        gateway.Wmi1LockReason.Should().BeNull();
        _ec.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Each_gateway_refuses_the_other_paths_plans_untouched()
    {
        var experimental = Gateway();
        (await experimental.ApplyAsync(WritePlans.FanCurves(FactoryDefaults.FanCurves, "Default"))).Status.Should().Be(WriteStatus.Rejected);
        (await experimental.ApplyAsync(WritePlans.Performance(PerformanceMode.Eco))).Status.Should().Be(WriteStatus.Rejected);
        experimental.IsWriteEnabled.Should().BeFalse();

        var p65 = new EcGateway(_worker, new WritePolicy(FirmwareSupported: true, PreStateSaved: true, DryRun: false, PortAvailable: true), _log);
        (await p65.ApplyWmi1Async(Mode(PerformanceMode.Eco))).Status.Should().Be(WriteStatus.Rejected);
        (await p65.RevertWmi1Async()).Status.Should().Be(WriteStatus.Rejected);

        _ec.Accesses.Should().Be(0);
    }

    [Fact]
    public void Every_byte_the_rules_can_plan_is_inside_the_ceiling()
    {
        foreach (var group in List.Groups)
        {
            var plans = Enum.GetValues<PerformanceMode>().Select(Mode).Concat(Enum.GetValues<FanMode>().Select(Fan))
                .Select(c => Wmi1WriteRules.Plan(c, group)).OfType<IReadOnlyList<RegisterWrite>>().SelectMany(p => p);

            plans.Should().OnlyContain(w =>
                (w.Register == 0xF2 && new byte[] { 0xC0, 0xC1, 0xC2, 0xC4 }.Contains(w.Value))
                || (w.Register == 0xF4 && new byte[] { 0x0C, 0x0D, 0x1D }.Contains(w.Value)));
        }
    }

    [Theory]
    [InlineData(0x98, 0x82)]
    [InlineData(0xEF, 0xD0)]
    [InlineData(0x72, 0x26)]
    [InlineData(0x6A, 0x37)]
    [InlineData(0xF3, 0x80)]
    [InlineData(0xF4, 0x8D)]
    [InlineData(0xF2, 0x80)]
    public void The_second_gate_refuses_every_other_write(byte register, byte value)
    {
        var saved = new Dictionary<byte, byte> { [0xF2] = 0x80, [0xF4] = 0x0D };

        Wmi1WriteRules.IsAllowed(new RegisterWrite(register, value), List.GroupOf(new FirmwareInfo(Gf63, ""))!, saved).Should().BeFalse();
    }
}
