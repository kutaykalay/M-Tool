using MTool.App.Resources;
using MTool.App.ViewModels;
using MTool.Core.Device;
using MTool.Core.Ec;
using MTool.Core.Sensors;
using MTool.Tests.Fakes;

namespace MTool.Tests.ViewModels;

/// <summary>The curve window's side of the WMI2 window (plan asama17, 17b).</summary>
public sealed partial class Wmi2ControlsViewModelTests
{
    private static readonly FanSpeeds Speeds = new([0, 30, 50, 60, 70, 80, 100], [0, 30, 50, 60, 70, 80, 100]);

    private async Task<(Wmi2ControlsViewModel Controls, IFanSpeedSource Source)> OpenFansAsync()
    {
        _switch.ReadOnly = false;
        var controls = await ReadingAsync();
        PassMinIntervalUntil(() => controls.State == Wmi2ControlState.Open);
        SpinWait.SpinUntil(() => ((IFanSpeedSource)controls).CanWrite, Settle).Should().BeTrue();
        _control.Calls.Clear();
        return (controls, controls);
    }

    [Fact]
    public async Task The_rounds_never_read_the_fan_table_only_the_curve_window_does()
    {
        var (_, source) = await OpenFansAsync();
        Live.SetWindowShown(true); // rounds run only while the window is on screen
        SpinWait.SpinUntil(
            () =>
            {
                _time.Advance(Wmi2ReadPolicy.MinInterval);
                Thread.Sleep(1);
                return _control.Reads.SensorReads >= 3;
            },
            Settle).Should().BeTrue();
        SpinWait.SpinUntil(() => source.CanWrite, Settle).Should().BeTrue();
        _control.Calls.Should().BeEmpty();

        var (table, problem) = await source.ReadAsync();

        table.Should().Be(FakeFanSpeedSource.OwnTable);
        problem.Should().BeNull();
        _control.Calls.Should().Equal("read fans");
        (Live.IsSourceHeld, source.CanWrite).Should().Be((false, true));
    }

    [Fact]
    public async Task Fan_speeds_run_the_write_path_test_first_and_show_their_result_in_both_windows()
    {
        var (controls, source) = await OpenFansAsync();

        var message = await source.ApplyAsync(Speeds);

        _control.Calls.Should().Equal("test", "fans 0,30,50,60,70,80,100");
        message.Should().Be(new FanSpeedMessage(Strings.Wmi2_OutcomeApplied, MessageKind.Info));
        controls.Result.Should().Be(message.Text);
    }

    [Fact]
    public async Task A_refused_curve_is_a_warning_and_a_failed_one_an_error()
    {
        var (_, source) = await OpenFansAsync();
        _control.FanOutcome = new(WriteStatus.Rejected, EcGateway.FanOutcomeRegister, Rejection: Wmi2Rejection.UnsafeFanCurve);
        (await source.ApplyAsync(Speeds)).Should().Be(new FanSpeedMessage(Strings.Wmi2_RefusedFanCurve, MessageKind.Warning));

        _control.FanOutcome = new(
            WriteStatus.FailedRecovered, EcGateway.FanOutcomeRegister, 85, new RegisterWrite(0x78, 100), Problem: Wmi2GatewayProblem.ReadBackDiffers);
        (await source.RestoreAsync()).Kind.Should().Be(MessageKind.Error);
    }

    [Fact]
    public async Task A_failed_write_path_test_is_an_error_too()
    {
        // Found by trying the window: every write is locked then, but it was shown like a refusal, with the draft kept.
        var (_, source) = await OpenFansAsync();
        _control.TestOutcome = new(
            WriteStatus.FailedRecovered, Wmi2WriteCeiling.PerformanceRegister, 0xC1, new RegisterWrite(0xD2, 0xC1), Problem: Wmi2GatewayProblem.ReadBackDiffers);

        (await source.ApplyAsync(Speeds)).Kind.Should().Be(MessageKind.Error);

        _control.Calls.Should().Equal("test");
    }

    [Fact]
    public async Task Without_open_control_nothing_is_read_or_written()
    {
        var controls = await ReadingAsync();
        IFanSpeedSource source = controls;

        (await source.ReadAsync()).Table.Should().BeNull();
        (await source.ApplyAsync(Speeds)).Text.Should().Be(Strings.FanSpeeds_Busy);

        _control.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, 1)] // MSI Center's curve: only it can turn it on again
    [InlineData(true, 0)] // M-Tool's own window can
    public async Task Leaving_a_curve_asks_only_when_m_tool_cannot_bring_it_back(bool ownTable, int questions)
    {
        _control.HasOwnFanTable = ownTable;
        _readOnly.Status = _control.Reads.Status = _readOnly.Status with { FanModeRaw = 0x8D };
        var (controls, source) = await OpenFansAsync();
        source.IsCurveOn.Should().BeTrue();
        _confirm.Questions.Clear();

        await controls.SetFanModeCommand.ExecuteAsync(Wmi2FanMode.Auto);

        _confirm.Questions.Should().HaveCount(questions);
    }

    [Fact]
    public async Task After_going_back_a_curve_that_is_on_is_msi_centers_again()
    {
        _control.HasOwnFanTable = true;
        _readOnly.Status = _control.Reads.Status = _readOnly.Status with { FanModeRaw = 0x8D };
        var (controls, source) = await OpenFansAsync();
        var reverted = 0;
        source.Reverted += (_, _) => reverted++;

        await controls.RevertCommand.ExecuteAsync(null);
        SpinWait.SpinUntil(() => source.CanWrite, Settle).Should().BeTrue();
        reverted.Should().Be(1);
        _confirm.Questions.Clear();
        await controls.SetFanModeCommand.ExecuteAsync(Wmi2FanMode.Auto);

        _confirm.Questions.Should().ContainSingle();
    }
}
