using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;
using MTool.Core.Resources;
using MTool.Core.Settings;
using MTool.Tests.Fakes;

namespace MTool.Tests.Ec;

/// <summary>
/// Cooler Boost and the charge limit on a listed WMI1 laptop (plan asama17, 17c): the raw port only on a click, one
/// register at a time, with everything WMI can read compared around it.
/// </summary>
public sealed class EcGatewayWmi1PortTests : IDisposable
{
    private const string Gf63 = "16R5EMS1.102";
    private const string Oldest = "16P5EMS1.103"; // no charge limit
    private const byte Boost = 0x98;
    private const byte Charge = 0xEF;

    private static readonly Wmi1FirmwareList List =
        Wmi1FirmwareList.LoadEmbedded(DeviceConfigLoader.LoadEmbedded(new ListLog()), new ListLog())!;

    private static readonly Wmi1PortChange BoostOn = new Wmi1PortChange.CoolerBoost(On: true);
    private static readonly Wmi1PortChange BoostOff = new Wmi1PortChange.CoolerBoost(On: false);

    private readonly FakeEcRegisters _ec = new();
    private readonly List<byte> _reads = [];
    private readonly ListLog _log = new();
    private readonly EcWorker _worker;
    private readonly string _folder = Directory.CreateTempSubdirectory("mtool-wmi1-port-").FullName;

    public EcGatewayWmi1PortTests()
    {
        _ec.Load(0x6A, 0x37, 0x40, 0x49, 0x4C, 0x52, 0x58);
        _ec.Load(0x72, 0x26, 0x2B, 0x30, 0x36, 0x3C, 0x46, 0x55);
        _ec.Load(0x82, 0x37, 0x3D, 0x43, 0x49, 0x4F, 0x55);
        _ec.Load(0x8A, 0x26, 0x2B, 0x30, 0x36, 0x3C, 0x46, 0x55);
        (_ec[0xF2], _ec[0xF4], _ec[Boost], _ec[Charge]) = (0xC1, 0x0D, 0x02, 0xD0);
        _ec.ReadHook = register =>
        {
            _reads.Add(register);
            return null;
        };
        _worker = new EcWorker(_ec, new FakeEcLock(), TimeSpan.FromMilliseconds(50));
    }

    public void Dispose()
    {
        _worker.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private PreStateStore ChargeStore => PreStateStore.ForWmi1Port(_folder, Charge);

    private PreStateStore BoostStore => PreStateStore.ForWmi1Port(_folder, Boost);

    private EcGateway Gateway(string firmware = Gf63, bool portAvailable = true)
    {
        var info = new FirmwareInfo(firmware, "");
        var group = List.GroupOf(info)!;
        return new EcGateway(
            _worker,
            new Wmi1GatewaySetup(
                info, group, PreStateStore.ForWmi1(_folder), PreStateStore.ForWmi1Fans(_folder),
                PortPreState: r => PreStateStore.ForWmi1Port(_folder, r), PortAvailable: portAvailable),
            _log, EcAccessRetry.Default with { Sleep = _ => { } });
    }

    private static Wmi1PortChange Limit(int percent) => new Wmi1PortChange.ChargeLimit(percent);

    private bool PortTouched => _reads.Any(r => r is Boost or Charge) || _ec.Writes.Any(w => w.Register is Boost or Charge);

    [Fact]
    public async Task The_first_change_saves_its_register_tests_the_port_then_writes_and_reads_back()
    {
        var result = await Gateway().ApplyWmi1PortAsync(Limit(60));

        result.Outcome.Status.Should().Be(WriteStatus.Applied);
        result.Outcome.IsExperimental.Should().BeTrue();
        result.Wrote.Should().BeTrue();
        _ec.Writes.Should().Equal((Charge, 0xD0), (Charge, 0xBC));
        result.State.Should().Be(new PortState(0x02, 0xBC));
        ChargeStore.Load()!.Registers.Should().Equal(new RegisterValue(Charge, 0xD0));
        BoostStore.Exists.Should().BeFalse("M-Tool did not change it");
        PreStateStore.ForWmi1(_folder).Load().Should().NotBeNull("the laptop's tables and modes are saved before the port is used");
    }

    [Fact]
    public async Task Cooler_boost_changes_bit_7_only_and_the_port_is_tested_once()
    {
        var gateway = Gateway();

        (await gateway.ApplyWmi1PortAsync(BoostOn)).State!.CoolerBoostOn.Should().BeTrue();
        (await gateway.ApplyWmi1PortAsync(BoostOff)).State!.CoolerBoostOn.Should().BeFalse();

        _ec.Writes.Should().Equal((Boost, 0x02), (Boost, 0x82), (Boost, 0x02));
    }

    [Fact]
    public async Task Everything_wmi_can_read_is_read_before_the_first_port_access()
    {
        await Gateway().ApplyWmi1PortAsync(BoostOn);

        var firstPort = _reads.FindIndex(r => r is Boost or Charge);
        _reads.Take(firstPort).Should().Contain(ExperimentalFanTable.Registers).And.Contain([(byte)0xF2, (byte)0xF4]);
    }

    [Fact]
    public async Task Low_bits_that_move_by_themselves_after_the_write_are_no_failure()
    {
        _ec.AfterWrite = r => { if (r == Boost) { _ec[Boost] ^= 0x01; } };

        (await Gateway().ApplyWmi1PortAsync(BoostOn)).Outcome.Status.Should().Be(WriteStatus.Applied);

        (_ec[Boost] & 0x80).Should().Be(0x80);
    }

    [Fact]
    public async Task What_is_already_set_is_not_written()
    {
        var result = await Gateway().ApplyWmi1PortAsync(Limit(80));

        result.Outcome.Status.Should().Be(WriteStatus.Applied);
        result.Wrote.Should().BeFalse();
        result.State!.ChargeLimitPercent.Should().Be(80);
        _ec.Writes.Should().BeEmpty();
        ChargeStore.Exists.Should().BeFalse();
    }

    [Theory]
    [InlineData(49)]
    [InlineData(101)]
    [InlineData(-1)]
    public async Task A_limit_outside_50_to_100_never_reaches_the_laptop(int percent)
    {
        (await Gateway().ApplyWmi1PortAsync(Limit(percent))).Outcome.Status.Should().Be(WriteStatus.Rejected);

        _ec.Accesses.Should().Be(0);
    }

    [Fact]
    public async Task Without_the_port_nothing_is_touched()
    {
        var gateway = Gateway(portAvailable: false);

        (await gateway.ApplyWmi1PortAsync(BoostOn)).Outcome.Status.Should().Be(WriteStatus.Rejected);
        (await gateway.ApplyWmi1PortAsync(Limit(60))).Outcome.Status.Should().Be(WriteStatus.Rejected);

        gateway.IsWmi1PortAvailable.Should().BeFalse();
        _ec.Accesses.Should().Be(0);
    }

    [Fact]
    public async Task The_oldest_group_has_cooler_boost_but_its_charge_register_is_never_touched()
    {
        _ec[0xF4] = 0x0C;
        var gateway = Gateway(Oldest);

        (await gateway.ApplyWmi1PortAsync(Limit(80))).Outcome.Status.Should().Be(WriteStatus.Rejected);
        _ec.Accesses.Should().Be(0, "the limit is refused before the laptop is touched");
        (await gateway.ApplyWmi1PortAsync(BoostOn)).Outcome.Status.Should().Be(WriteStatus.Applied);
        await gateway.RevertWmi1PortAsync();

        _ec[Boost].Should().Be(0x02);
        _reads.Should().NotContain(Charge);
        _ec.Writes.Should().OnlyContain(w => w.Register == Boost);
    }

    [Theory]
    [InlineData(0x00)] // its meaning is not known
    [InlineData(0x50)] // no enable bit
    [InlineData(0xFF)]
    [InlineData(0x85)]
    public async Task A_charge_byte_of_unknown_meaning_closes_the_limit_but_not_cooler_boost(byte raw)
    {
        _ec[Charge] = raw;
        var gateway = Gateway();

        var limit = await gateway.ApplyWmi1PortAsync(Limit(80));

        limit.Outcome.Status.Should().Be(WriteStatus.Rejected);
        limit.Outcome.Message.Should().Contain($"0xEF=0x{raw:X2}");
        _ec.Writes.Should().BeEmpty();
        (await gateway.ApplyWmi1PortAsync(BoostOn)).Outcome.Status.Should().Be(WriteStatus.Applied);
    }

    [Theory]
    [InlineData(0xF2, 0x00)]
    [InlineData(0xF4, 0xFF)]
    public async Task A_laptop_with_an_unknown_mode_byte_never_sees_the_port(byte register, byte value)
    {
        _ec[register] = value;

        (await Gateway().ApplyWmi1PortAsync(BoostOn)).Outcome.Status.Should().Be(WriteStatus.Rejected);

        PortTouched.Should().BeFalse();
    }

    [Fact]
    public async Task Reads_that_never_agree_write_nothing_and_do_not_lock()
    {
        byte noise = 0;
        _ec.ReadHook = r => r == Boost ? noise++ : null;
        var gateway = Gateway();

        (await gateway.ApplyWmi1PortAsync(BoostOn)).Outcome.Status.Should().Be(WriteStatus.Rejected);

        _ec.Writes.Should().BeEmpty();
        gateway.Wmi1LockReason.Should().BeNull();
    }

    [Fact]
    public async Task A_read_that_disturbs_another_register_puts_it_back_and_locks()
    {
        var disturbed = false;
        _ec.ReadHook = r =>
        {
            if (r == Boost && !disturbed)
            {
                disturbed = true;
                _ec[0xF2] = 0x00;
            }

            return null;
        };
        var gateway = Gateway();

        var result = await gateway.ApplyWmi1PortAsync(Limit(80)); // already set: it would have written nothing

        result.Outcome.Status.Should().Be(WriteStatus.FailedRecovered);
        result.State.Should().BeNull();
        _ec.Writes.Should().Equal((0xF2, 0xC1));
        result.Outcome.Message.Should().Contain(CoreStrings.Write_PortReadDisturbed);
        gateway.Wmi1LockReason.Should().NotBeNull();
    }

    [Fact]
    public async Task A_read_that_fails_after_disturbing_another_register_is_a_failure_too()
    {
        _ec.ReadHook = r =>
        {
            if (r != Boost)
            {
                return null;
            }

            _ec[0xF2] = 0x00;
            throw new EcAccessException("gone");
        };
        var gateway = Gateway();

        (await gateway.ApplyWmi1PortAsync(BoostOn)).Outcome.Status.Should().Be(WriteStatus.FailedRecovered);

        _ec[0xF2].Should().Be(0xC1);
        gateway.Wmi1LockReason.Should().NotBeNull();
    }

    [Fact]
    public async Task A_disturbed_speed_and_mode_come_back_and_the_port_is_left_alone()
    {
        _ec.AfterWrite = r =>
        {
            if (r == Boost && (_ec[Boost] & 0x80) != 0)
            {
                (_ec[0x78], _ec[0xF4]) = (0x01, 0x8D);
            }
        };
        var gateway = Gateway();

        var result = await gateway.ApplyWmi1PortAsync(BoostOn);

        result.Outcome.Status.Should().Be(WriteStatus.FailedUnrecovered, "cooler boost is still on: the port that did this is not used again");
        result.Outcome.Message.Should().Contain("Cooler Boost: on");
        (_ec[0x78], _ec[0xF4]).Should().Be((0x55, 0x0D));
        _ec.Writes.Where(w => w.Register == Boost).Should().Equal((Boost, 0x02), (Boost, 0x82));
        _ec.Writes.Clear();
        (await gateway.ApplyWmi1PortAsync(BoostOff)).Outcome.Status.Should().Be(WriteStatus.Rejected);
        (await gateway.ApplyWmi1Async(new Wmi1Change.Performance(PerformanceMode.Eco))).Status.Should().Be(WriteStatus.Rejected);
        _ec.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task A_disturbed_threshold_is_never_written_and_the_laptop_gets_its_fans_back()
    {
        _ec[0xF4] = 0x8D; // a curve is on
        _ec.AfterWrite = r => { if (r == Charge) { _ec[0x6A] = 0x00; } };

        var result = await Gateway().ApplyWmi1PortAsync(Limit(60));

        result.Outcome.Status.Should().Be(WriteStatus.FailedUnrecovered);
        result.Outcome.Message.Should().Contain("0x6A=0x00");
        _ec[0xF4].Should().Be(0x0D);
        _ec.Writes.Should().NotContain(w => w.Register == 0x6A);
    }

    [Fact]
    public async Task A_write_that_does_not_hold_gets_the_old_value_back_and_locks()
    {
        _ec.AfterWrite = r => { if (_ec[Charge] == 0xBC) { _ec[Charge] = 0xE4; } }; // another program sets 100 %
        var gateway = Gateway();

        var result = await gateway.ApplyWmi1PortAsync(Limit(60));

        result.Outcome.Status.Should().Be(WriteStatus.FailedRecovered);
        _ec[Charge].Should().Be(0xD0);
        gateway.Wmi1LockReason.Should().Contain("60%");
    }

    [Fact]
    public async Task A_value_another_program_sets_back_right_after_the_read_back_is_a_failure()
    {
        var readBacks = 0;
        _ec.ReadHook = r =>
        {
            if (r == Charge && _ec[Charge] == 0xBC && ++readBacks == 2)
            {
                _ec[Charge] = 0xE4;
            }

            return null;
        };

        (await Gateway().ApplyWmi1PortAsync(Limit(60))).Outcome.Status.Should().Be(WriteStatus.FailedRecovered);

        _ec[Charge].Should().Be(0xD0);
    }

    [Fact]
    public async Task A_port_that_ignores_writes_fails_without_a_factory_table_or_cooler_boost()
    {
        _ec.StuckRegisters.Add(Charge);

        var result = await Gateway().ApplyWmi1PortAsync(Limit(60));

        result.Outcome.Status.Should().Be(WriteStatus.FailedRecovered, "the register still holds what it held");
        _ec.Writes.Should().OnlyContain(w => w.Register == Charge);
    }

    [Fact]
    public async Task A_laptop_that_stops_answering_after_the_write_is_unrecovered_and_locked()
    {
        var gateway = Gateway();
        _ec.AfterWrite = r => { if (_ec[Charge] == 0xBC) { _ec.AccessError = new EcAccessException("gone"); } };

        (await gateway.ApplyWmi1PortAsync(Limit(60))).Outcome.Status.Should().Be(WriteStatus.FailedUnrecovered);

        gateway.Wmi1LockReason.Should().NotBeNull();
    }

    [Fact]
    public async Task A_damaged_or_foreign_backup_refuses_the_write()
    {
        File.WriteAllText(BoostStore.FilePath, "{}");

        (await Gateway().ApplyWmi1PortAsync(BoostOn)).Outcome.Status.Should().Be(WriteStatus.Rejected);

        _ec.Writes.Should().BeEmpty();
        File.ReadAllText(BoostStore.FilePath).Should().Be("{}");
    }

    [Theory]
    [InlineData(0xD0)]
    [InlineData(0x94)] // 20 %: M-Tool never sets it, but puts it back
    public async Task Going_back_restores_both_registers(byte saved)
    {
        _ec[Charge] = saved;
        var gateway = Gateway();
        await gateway.ApplyWmi1PortAsync(Limit(60));
        await gateway.ApplyWmi1PortAsync(BoostOn);

        var result = await gateway.RevertWmi1PortAsync();

        result!.Outcome.Status.Should().Be(WriteStatus.Applied);
        result.Wrote.Should().BeTrue();
        (_ec[Boost], _ec[Charge]).Should().Be((0x02, saved));
        result.State.Should().Be(new PortState(0x02, saved));
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0xD0)]
    public async Task Going_back_never_writes_a_charge_limit_m_tool_did_not_change(byte charge)
    {
        _ec[Charge] = charge;
        var gateway = Gateway();
        await gateway.ApplyWmi1PortAsync(BoostOn);
        _ec[Charge] = 0xBC; // the owner sets another limit in MSI Center

        (await gateway.RevertWmi1PortAsync())!.Outcome.Status.Should().Be(WriteStatus.Applied);

        (_ec[Boost], _ec[Charge]).Should().Be((0x02, 0xBC));
        (await Gateway(portAvailable: false).RevertWmi1PortAsync()).Should().BeNull("only Cooler Boost was ever changed");
    }

    [Fact]
    public async Task A_charge_limit_that_cannot_go_back_does_not_keep_cooler_boost_on()
    {
        var gateway = Gateway();
        await gateway.ApplyWmi1PortAsync(Limit(60));
        await gateway.ApplyWmi1PortAsync(BoostOn);
        File.WriteAllText(ChargeStore.FilePath, "{}");

        var result = await gateway.RevertWmi1PortAsync();

        result!.Outcome.Status.Should().Be(WriteStatus.Rejected);
        result.Outcome.Message.Should().Contain(CoreStrings.Write_LockNoBackup);
        result.State.Should().Be(new PortState(0x02, 0xBC));
        (_ec[Boost], _ec[Charge]).Should().Be((0x02, 0xBC));
    }

    [Fact]
    public async Task Going_back_without_a_backup_leaves_the_port_alone()
    {
        (await Gateway().RevertWmi1PortAsync()).Should().BeNull();

        _ec.Accesses.Should().Be(0);
    }

    [Fact]
    public async Task Going_back_says_so_when_the_charge_limit_cannot_be_reached_any_more()
    {
        await Gateway().ApplyWmi1PortAsync(Limit(60));
        _ec.Writes.Clear();

        var result = await Gateway(portAvailable: false).RevertWmi1PortAsync();

        result!.Outcome.Status.Should().Be(WriteStatus.Rejected);
        _ec.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0x98, 0x82, 0x02, true)]
    [InlineData(0x98, 0x83, 0x02, false)] // another bit
    [InlineData(0xEF, 0xB2, 0xD0, true)]
    [InlineData(0xEF, 0xB1, 0xD0, false)] // 49 %
    [InlineData(0xEF, 0x50, 0xD0, false)] // no enable bit
    [InlineData(0xEF, 0xE5, 0xD0, false)] // 101 %
    [InlineData(0xF2, 0xC1, 0xC1, false)]
    [InlineData(0x6A, 0x37, 0x37, false)]
    public void The_byte_level_gate_knows_two_registers(byte register, byte value, byte current, bool allowed) =>
        Wmi1PortRules.IsAllowed(new RegisterWrite(register, value), current, restoring: false).Should().Be(allowed);

    [Fact]
    public async Task A_p65_or_wmi2_gateway_has_no_such_path()
    {
        var gateway = new EcGateway(_worker, new WritePolicy(true, true, false, PortAvailable: true), _log);

        (await gateway.ApplyWmi1PortAsync(BoostOn)).Outcome.Status.Should().Be(WriteStatus.Rejected);
        (await gateway.RevertWmi1PortAsync()).Should().BeNull();
        _ec.Accesses.Should().Be(0);
    }
}
