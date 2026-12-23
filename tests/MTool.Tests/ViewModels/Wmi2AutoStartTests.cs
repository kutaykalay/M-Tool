using Microsoft.Extensions.Time.Testing;
using MTool.App.Resources;
using MTool.App.ViewModels;
using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Sensors;
using MTool.Tests.Fakes;

namespace MTool.Tests.ViewModels;

/// <summary>The WMI2 window reads by itself on a listed laptop only (CLAUDE.md, "WMI2 canlı okuma"; Kutay, 2026-12-23).</summary>
public sealed class Wmi2AutoStartTests : IDisposable
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);
    private static readonly Wmi2FirmwareList List = Wmi2FirmwareList.LoadEmbedded(DeviceConfigLoader.LoadEmbedded(new ListLog()));

    private readonly FakeWmi2LiveSource _source = new() { Firmware = "15M3EMS1.105" };
    private readonly FakeConfirm _confirm = new();
    private readonly FakeTimeProvider _time = new();
    private bool _gateOpen = true;
    private int _opened;
    private Wmi2LiveViewModel? _live;

    public void Dispose() => _live?.Dispose();

    private Wmi2LiveViewModel Create(Wmi2FirmwareList? list)
    {
        _live = new Wmi2LiveViewModel(
            () =>
            {
                _opened++;
                return _source;
            }, new Wmi2CircuitBreaker(), _confirm, () => _gateOpen, _time, new ListLog(), WmiInterface.Wmi2, list);
        return _live;
    }

    private static void Until(Func<bool> done) => SpinWait.SpinUntil(done, Settle).Should().BeTrue();

    [Fact]
    public void A_listed_laptop_is_read_when_the_window_is_shown_and_nobody_is_asked()
    {
        var live = Create(List);
        _opened.Should().Be(0, "making the window reads nothing");

        live.SetWindowShown(true);
        Until(() => live.IsStarted);
        (_source.FirmwareReads, _source.StatusReads, _source.SensorReads).Should().Be((1, 0, 0));
        _time.Advance(Wmi2ReadPolicy.MinInterval);
        Until(() => _source.SensorReads == 1 && live.IsPolling);

        _confirm.Questions.Should().BeEmpty();
        _opened.Should().Be(1);
    }

    [Fact]
    public async Task An_unlisted_laptop_gives_its_firmware_only_is_closed_again_and_show_asks()
    {
        _source.Firmware = "9999EMS1.101";
        var live = Create(List);

        live.SetWindowShown(true);
        Until(() => _source.Disposed);

        (_source.FirmwareReads, _source.StatusReads, _source.SensorReads).Should().Be((1, 0, 0));
        live.IsStarted.Should().BeFalse();
        live.Firmware.Should().Be("9999EMS1.101");
        live.ListMatch.Should().Be(Strings.Wmi2_ListNone);
        Until(() => live.ShowCommand.CanExecute(null));
        _confirm.Answer = false;
        await live.ShowCommand.ExecuteAsync(null);
        _confirm.Questions.Should().Equal(Strings.Wmi2_Confirm);
        _opened.Should().Be(1);
    }

    [Fact]
    public void A_window_hidden_during_the_wait_is_not_read_until_it_is_shown_again()
    {
        var live = Create(List);
        live.SetWindowShown(true);
        Until(() => live.IsStarted);
        live.SetWindowShown(false);

        _time.Advance(Wmi2ReadPolicy.MinInterval);
        Thread.Sleep(100);
        (_source.StatusReads, _source.SensorReads).Should().Be((0, 0));

        live.SetWindowShown(true);
        _time.Advance(Wmi2LiveViewModel.PollInterval);
        Until(() => _source.StatusReads == 1 && _source.SensorReads == 1);
    }

    [Fact]
    public void Without_a_list_nothing_starts_by_itself()
    {
        Create(list: null).SetWindowShown(true);

        _opened.Should().Be(0);
    }

    [Fact]
    public void Nothing_is_read_while_the_access_gate_is_closed_and_the_next_show_starts()
    {
        _gateOpen = false;
        var live = Create(List);
        live.SetWindowShown(true);
        _opened.Should().Be(0);

        _gateOpen = true;
        live.SetWindowShown(false);
        live.SetWindowShown(true);

        Until(() => live.IsStarted);
    }

    [Fact]
    public void A_firmware_read_that_fails_waits_for_the_user_and_is_not_repeated()
    {
        _source.Error = FakeWmi2LiveSource.Timeout();
        var live = Create(List);

        live.SetWindowShown(true);
        Until(() => _source.Disposed);
        live.SetWindowShown(false);
        live.SetWindowShown(true);

        _opened.Should().Be(1);
        live.IsStarted.Should().BeFalse();
        live.ShowCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task After_stop_a_listed_laptop_stays_stopped_until_show_which_does_not_ask()
    {
        var live = Create(List);
        live.SetWindowShown(true);
        Until(() => live.IsStarted);
        _time.Advance(Wmi2ReadPolicy.MinInterval);
        Until(() => live.IsPolling && !live.IsBusy);

        live.StopCommand.Execute(null);
        live.SetWindowShown(false);
        live.SetWindowShown(true);
        live.IsStarted.Should().BeFalse();

        _time.Advance(Wmi2ReadPolicy.MinInterval);
        await live.ShowCommand.ExecuteAsync(null);

        live.IsStarted.Should().BeTrue();
        _confirm.Questions.Should().BeEmpty();
    }
}
