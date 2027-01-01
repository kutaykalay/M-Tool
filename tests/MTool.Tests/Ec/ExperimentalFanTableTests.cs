using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;
using MTool.Tests.Fakes;

namespace MTool.Tests.Ec;

/// <summary>The fan speed rules both experimental paths share (plan asama17 §3): speeds only, on the laptop's own thresholds.</summary>
public class ExperimentalFanTableTests
{
    private static readonly int[] Valid = [0, 30, 50, 60, 70, 80, 100];

    /// <summary>Report #18, GF63 Thin 10SC: both tables hold the same bytes.</summary>
    internal static Dictionary<byte, byte> Gf63Table() =>
        Table([55, 64, 73, 76, 82, 88], [38, 43, 48, 54, 60, 70, 85], [55, 61, 67, 73, 79, 85], [38, 43, 48, 54, 60, 70, 85]);

    internal static Dictionary<byte, byte> Table(byte[] cpuUp, byte[] cpuSpeeds, byte[] gpuUp, byte[] gpuSpeeds)
    {
        var table = new Dictionary<byte, byte>();
        Add(0x6A, cpuUp);
        Add(0x72, cpuSpeeds);
        Add(0x82, gpuUp);
        Add(0x8A, gpuSpeeds);
        return table;

        void Add(byte start, byte[] values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                table[(byte)(start + i)] = values[i];
            }
        }
    }

    [Fact]
    public void The_registers_are_the_approved_ones()
    {
        byte[] cpu = [0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78];
        byte[] gpu = [0x8A, 0x8B, 0x8C, 0x8D, 0x8E, 0x8F, 0x90];

        ExperimentalFanTable.SpeedRegisters.Should().Equal(cpu.Concat(gpu));
        ExperimentalFanTable.Registers.Should().Equal(
            new byte[] { 0x6A, 0x6B, 0x6C, 0x6D, 0x6E, 0x6F }.Concat(cpu).Concat(new byte[] { 0x82, 0x83, 0x84, 0x85, 0x86, 0x87 }).Concat(gpu));
    }

    [Fact]
    public void Only_a_speed_of_100_percent_or_less_at_a_speed_register_is_a_speed_write()
    {
        for (var register = 0; register <= byte.MaxValue; register++)
        {
            for (var value = 0; value <= byte.MaxValue; value++)
            {
                var expected = value <= 100 && (register is (>= 0x72 and <= 0x78) or (>= 0x8A and <= 0x90));
                ExperimentalFanTable.IsSpeedByte((byte)register, (byte)value).Should().Be(expected, $"0x{register:X2}=0x{value:X2}");
            }
        }
    }

    public static TheoryData<string, byte[], byte[], byte[], byte[]> RealTables => new()
    {
        { "#5 17E2EMS1.109", [50, 56, 62, 70, 75, 80], [0, 40, 50, 60, 70, 80, 90], [55, 60, 65, 70, 75, 80], [0, 45, 52, 59, 69, 79, 89] },
        { "#10 17F2EMS1.105", [55, 64, 71, 78, 85, 90], [40, 45, 50, 55, 57, 65, 70], [55, 61, 67, 73, 79, 85], [0, 35, 40, 45, 50, 55, 57] },
        { "#12 17E8EMS1.101", [50, 57, 64, 71, 78, 85], [0, 40, 47, 54, 61, 68, 75], [55, 60, 65, 70, 75, 80], [0, 45, 50, 55, 62, 70, 78] },
        { "#18 16R5EMS1.102", [55, 64, 73, 76, 82, 88], [38, 43, 48, 54, 60, 70, 85], [55, 61, 67, 73, 79, 85], [38, 43, 48, 54, 60, 70, 85] },
    };

    [Theory]
    [MemberData(nameof(RealTables))]
    public void The_tables_of_the_owners_reports_can_be_edited(string report, byte[] cpuUp, byte[] cpu, byte[] gpuUp, byte[] gpu)
    {
        ExperimentalFanTable.IsUsable(Table(cpuUp, cpu, gpuUp, gpu), singleFan: false).Should().BeTrue(report);
    }

    [Theory]
    [InlineData(0x6B, 55)] // thresholds do not rise
    [InlineData(0x6F, 200)]
    [InlineData(0x6A, 0)]
    [InlineData(0x78, 103)] // GhostDeck saw 103 % on one board: M-Tool could not write it back
    [InlineData(0x75, 20)] // speeds fall
    [InlineData(0x90, 0xFF)]
    public void A_table_m_tool_could_not_put_back_cannot_be_edited(byte register, byte value)
    {
        var table = Gf63Table();
        table[register] = value;

        ExperimentalFanTable.IsUsable(table, singleFan: false).Should().BeFalse();
    }

    [Fact]
    public void A_table_that_never_turns_the_fan_cannot_be_edited()
    {
        var table = Gf63Table();
        foreach (var register in ExperimentalFanTable.SpeedRegisters)
        {
            table[register] = 0;
        }

        ExperimentalFanTable.IsUsable(table, singleFan: false).Should().BeFalse();
    }

    [Fact]
    public void On_a_single_fan_laptop_the_second_table_does_not_count()
    {
        var table = Gf63Table();
        table[0x8A] = 0xFF;

        ExperimentalFanTable.IsUsable(table, singleFan: true).Should().BeTrue();
        ExperimentalFanTable.IsUsable(table, singleFan: false).Should().BeFalse();
    }

    [Fact]
    public void The_hottest_step_is_written_first_and_no_threshold_ever()
    {
        var writes = ExperimentalFanTable.Writes(new FanSpeeds(Valid, Valid), singleFan: false)!;

        writes.Select(w => w.Register).Should().Equal(
            0x78, 0x77, 0x76, 0x75, 0x74, 0x73, 0x72, 0x90, 0x8F, 0x8E, 0x8D, 0x8C, 0x8B, 0x8A);
        writes.Take(7).Select(w => (int)w.Value).Should().Equal(Valid.Reverse());
    }

    [Fact]
    public void A_single_fan_laptop_gets_only_the_first_table()
    {
        ExperimentalFanTable.Writes(new FanSpeeds(Valid, Gpu: null), singleFan: true)!
            .Should().HaveCount(7).And.OnlyContain(w => w.Register >= 0x72 && w.Register <= 0x78);
    }

    [Fact]
    public void Speeds_that_do_not_fit_the_laptop_make_no_write()
    {
        ExperimentalFanTable.Writes(new FanSpeeds(Valid, Gpu: null), singleFan: false).Should().BeNull();
        ExperimentalFanTable.Writes(new FanSpeeds(Valid, Valid), singleFan: true).Should().BeNull();
        ExperimentalFanTable.Writes(new FanSpeeds([.. Valid.Skip(1)], Valid), singleFan: false).Should().BeNull();
        ExperimentalFanTable.Writes(new FanSpeeds([.. Valid.SkipLast(1), 101], Valid), singleFan: false).Should().BeNull();
        ExperimentalFanTable.Writes(new FanSpeeds([-1, .. Valid.Skip(1)], Valid), singleFan: false).Should().BeNull();
        ExperimentalFanTable.Writes(new FanSpeeds([256, .. Valid.Skip(1)], Valid), singleFan: false).Should().BeNull();
    }

    [Fact]
    public void The_problem_names_the_fan()
    {
        var table = Gf63Table();
        table[0x78] = 100;
        foreach (var write in ExperimentalFanTable.Writes(new FanSpeeds(Valid, Valid), singleFan: false)!)
        {
            table[write.Register] = write.Value;
        }

        ExperimentalFanTable.Problem(table, singleFan: false).Should().BeNull();

        table[0x90] = 70;
        var problem = ExperimentalFanTable.Problem(table, singleFan: false);
        problem!.Log.Should().Contain("GPU");
        ExperimentalFanTable.Problem(table, singleFan: true).Should().BeNull();
    }

    [Theory]
    [InlineData(0x0D, true)]
    [InlineData(0x8D, false)]
    public void Both_gates_let_own_speeds_too_slow_when_hot_back_but_never_turned_on(byte mode, bool allowed)
    {
        // Whoever made the plan: the snapshot is a file a user can edit, and it says 0x8D here.
        var table = Gf63Table();
        for (var i = 0; i < 7; i++)
        {
            table[(byte)(0x72 + i)] = (byte)(i / 6);
        }

        var speeds = ExperimentalFanTable.SpeedsOf(table, singleFan: false);
        var saved = new Dictionary<byte, byte>(table) { [0xF2] = 0xC1, [0xF4] = 0x8D };
        var group = Wmi1FirmwareList.LoadEmbedded(DeviceConfigLoader.LoadEmbedded(new ListLog()), new ListLog())!.GroupOf(new FirmwareInfo("16R5EMS1.102", ""))!;

        Wmi1WriteRules.IsAllowedPlan([.. speeds, new(0xF4, mode)], group, saved, table, table, singleFan: false).Should().Be(allowed);
        Wmi2WriteRules.CheckFanPlan([.. speeds, new(0xD4, mode)], table, table, singleFan: false)
            .Should().Be(allowed ? null : Wmi2Rejection.UnsafeFanCurve);
    }
}
