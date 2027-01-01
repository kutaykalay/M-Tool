using MTool.App.Hardware;
using MTool.App.Resources;
using MTool.App.ViewModels;
using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;
using MTool.Core.Profiles;
using MTool.Core.Settings;
using MTool.Tests.Fakes;

namespace MTool.Tests.Device;

/// <summary>Experimental control on a listed WMI1 laptop, from the control to the main window's view model (plan asama17).</summary>
public sealed class Wmi1ExperimentalControlTests : IDisposable
{
    private static readonly FirmwareInfo Gf63 = new("16R5EMS1.102", "03112021");
    private static readonly IReadOnlyList<DeviceConfig> Catalog = DeviceConfigLoader.LoadEmbedded(new ListLog());
    private static readonly Wmi1FirmwareList List = Wmi1FirmwareList.LoadEmbedded(Catalog, new ListLog())!;

    private readonly FakeEcRegisters _ec = P65Memory.FactorySnapshot();
    private readonly EcWorker _worker;
    private readonly ListLog _log = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("mtool-wmi1-control-").FullName;
    private readonly StatusViewModel _status = new(new FakeNotifier(), new ImmediateDispatcher(), TimeProvider.System);

    public Wmi1ExperimentalControlTests()
    {
        _worker = new EcWorker(_ec, new FakeEcLock(), TimeSpan.FromMilliseconds(50));
        (_ec[0xF2], _ec[0xF4]) = (0xC1, 0x1D);
    }

    public void Dispose()
    {
        _status.Dispose();
        _worker.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static DeviceLayout Layout(FirmwareInfo firmware) =>
        DeviceLayout.From(Catalog.Single(c => c.Id == EmbeddedDevices.Wmi1GenericId)).WithoutPortFeatures().WithExperimentalModes(List.GroupOf(firmware)!);

    private Wmi1ExperimentalControl Control(bool readOnly = false, bool confirmed = false, FirmwareInfo? firmware = null)
    {
        firmware ??= Gf63;
        var gateway = new EcGateway(_worker, new Wmi1GatewaySetup(firmware, List.GroupOf(firmware)!, PreStateStore.ForWmi1(_folder), PreStateStore.ForWmi1Fans(_folder)), _log);
        return new Wmi1ExperimentalControl(_worker, gateway, Layout(firmware), firmware, DeviceMatch.None, confirmed, readOnly, _log);
    }

    private (ControlsViewModel Controls, ProfileService Service) ViewModel(IP65Control control)
    {
        var service = new ProfileService(control, ProfileCatalog.BuiltIn, new SettingsStore(_folder), AppSettings.Default, _log);
        return (new ControlsViewModel(service, control, _status, new ImmediateDispatcher()), service);
    }

    [Fact]
    public void The_window_offers_exactly_what_the_laptop_has_in_this_step()
    {
        var (controls, _) = ViewModel(Control());

        controls.PerformanceOptions.Select(o => o.Mode)
            .Should().Equal(PerformanceMode.Turbo, PerformanceMode.High, PerformanceMode.Balanced, PerformanceMode.Eco);
        controls.FanModeOptions.Select(o => o.Mode).Should().Equal(FanMode.Auto, FanMode.Silent);
        (controls.IsExperimental, controls.ShowFanModes).Should().Be((true, true));
        controls.TooltipProfile.Should().BeNull("the tooltip names no P65 profile");
        (controls.ShowFanProfiles, controls.ShowCoolerBoost, controls.ShowChargeLimit, controls.ShowKeyboardBacklight).Should().Be((false, false, false, false));
    }

    [Fact]
    public void A_laptop_without_a_silent_or_turbo_mode_does_not_show_one()
    {
        Layout(new("17F2EMS1.105", "")).Capabilities.FanModes.Should().Equal(FanMode.Auto);
        Layout(new("16P5EMS1.103", "")).Capabilities.PerformanceModes.Should().Equal(PerformanceMode.High, PerformanceMode.Balanced, PerformanceMode.Eco);
    }

    [Fact]
    public async Task It_is_on_from_the_start_says_experimental_and_a_click_writes()
    {
        var (controls, service) = ViewModel(Control());
        await controls.RefreshAsync(PortUse.None);

        (controls.ActivePerformance, controls.ActiveFanMode).Should().Be((PerformanceMode.Balanced, FanMode.Silent));
        controls.CanWrite.Should().BeTrue();
        _status.AccessBanner.Should().Be(string.Format(Strings.Status_ExperimentalControl, Gf63.Version));
        _ec.Writes.Should().BeEmpty("starting writes nothing");

        await controls.SetPerformanceCommand.ExecuteAsync(PerformanceMode.Turbo);
        await controls.SetFanModeCommand.ExecuteAsync(FanMode.Auto);

        (_ec[0xF2], _ec[0xF4]).Should().Be((0xC4, 0x0D));
        (controls.ActivePerformance, controls.ActiveFanMode).Should().Be((PerformanceMode.Turbo, FanMode.Auto));
        _status.ShowReapply.Should().BeFalse();
        service.Desired.Should().Be(AppSettings.Default.Desired, "nothing is kept to be applied later");

        await controls.RevertExperimentalCommand.ExecuteAsync(null);

        (_ec[0xF2], _ec[0xF4]).Should().Be((0xC1, 0x1D));
    }

    [Fact]
    public async Task On_a_confirmed_model_the_experimental_band_is_gone()
    {
        var (controls, _) = ViewModel(Control(confirmed: true));

        await controls.RefreshAsync(PortUse.None);

        _status.AccessBanner.Should().BeNull();
    }

    [Fact]
    public async Task Turning_it_off_closes_every_write_is_kept_and_turning_it_on_opens_them_again()
    {
        var control = Control();
        var (controls, _) = ViewModel(control);
        await controls.RefreshAsync(PortUse.None);

        await controls.SetExperimentalReadOnlyCommand.ExecuteAsync(true);

        controls.CanWrite.Should().BeFalse();
        (controls.ShowTurnOnExperimental, controls.ShowTurnOffExperimental).Should().Be((true, false));
        _status.AccessBanner.Should().Be(string.Format(Strings.Status_ExperimentalReadOnly, Gf63.Version));
        new SettingsStore(_folder).Load().Settings.ExperimentalReadOnly.Should().BeTrue();
        (await control.SetPerformanceAsync(PerformanceMode.Eco)).Status.Should().Be(WriteStatus.Rejected);
        (await control.RevertAsync()).Status.Should().Be(WriteStatus.Rejected);
        _ec.Writes.Should().BeEmpty();

        await controls.SetExperimentalReadOnlyCommand.ExecuteAsync(false);

        controls.CanWrite.Should().BeTrue();
        new SettingsStore(_folder).Load().Settings.ExperimentalReadOnly.Should().BeFalse();
    }

    [Fact]
    public async Task Nothing_but_the_two_modes_can_be_written_and_no_saved_state_is_applied()
    {
        var control = Control();

        WriteOutcome[] refused =
        [
            await control.ApplyFanProfileAsync(Presets.Cool), await control.SetCoolerBoostAsync(true), await control.SetChargeLimitAsync(80),
            await control.SetKeyboardBacklightAsync(1),
        ];
        var desired = await control.ApplyDesiredAsync(new DesiredState("Cool", PerformanceMode.Eco, 80, FanMode.Advanced), ProfileCatalog.BuiltIn);

        refused.Should().OnlyContain(o => o.Status == WriteStatus.Rejected);
        desired.Should().BeEmpty("a start, a wake or a power source change never writes here");
        _ec.Accesses.Should().Be(0);
    }

    [Fact]
    public async Task A_failure_is_told_without_the_p65s_factory_table_or_unlock_command()
    {
        var control = Control();
        var (controls, _) = ViewModel(control);
        await controls.RefreshAsync(PortUse.None);
        _ec.AfterWrite = register => { if (_ec[0xF2] == 0xC4) { _ec[0xF2] = 0xC2; } };

        await controls.SetPerformanceCommand.ExecuteAsync(PerformanceMode.Turbo);

        _status.MessageKind.Should().Be(MessageKind.Error);
        _status.Message.Should().NotContain("--unlock");
        controls.CanWrite.Should().BeFalse();
        _status.AccessBanner.Should().NotBe(string.Format(Strings.Status_ExperimentalControl, Gf63.Version));
    }

    [Fact]
    public void The_p65_never_becomes_experimental()
    {
        var firmware = new FirmwareInfo("16Q4EMS2.107", "05132019");
        var selection = DeviceSelection.Choose(firmware, Catalog, EmbeddedDevices.Wmi1GenericId);

        Wmi1Experimental.For(firmware, selection, () => throw new InvalidOperationException("the list is not even loaded")).Should().BeNull();
        TestLayouts.P65.Capabilities.FanModes.Should().BeEmpty();
        TestLayouts.P65.DecodePerformance(0xC4).Should().BeNull();
        TestLayouts.P65.DecodeFanMode(0x1D).Should().BeNull();
    }

    [Theory]
    [InlineData("16R5EMS1.102", true)]
    [InlineData("16P5EMS1.103", true)] // reads with the older record, writes with its own group
    [InlineData("17E2EMS1.109", false)]
    [InlineData("16Q4EMS2.108", false)] // the P65's family: read only, as before
    public void Only_a_listed_laptop_is_experimental(string version, bool expected)
    {
        var firmware = new FirmwareInfo(version, "");
        var selection = DeviceSelection.Choose(firmware, Catalog, EmbeddedDevices.Wmi1GenericId);

        (Wmi1Experimental.For(firmware, selection, () => List) is not null).Should().Be(expected);
        Wmi1Experimental.For(firmware, selection, () => null).Should().BeNull("without the list nothing is offered");
        Wmi1Experimental.For(null, selection, () => List).Should().BeNull();
        selection.PortAllowed.Should().BeFalse();
    }

    [Fact]
    public void A_hand_edited_silent_fan_mode_never_reaches_the_p65()
    {
        var warnings = new List<string>();

        var kept = TestLayouts.P65.Capabilities.Restrict(new DesiredState("Cool", PerformanceMode.Turbo, null, FanMode.Silent), warnings);

        (kept.Performance, kept.FanMode).Should().Be(((PerformanceMode?)null, (FanMode?)null));
        warnings.Should().HaveCount(2);
    }

    [Fact]
    public async Task Fan_speeds_reach_the_laptop_through_the_wmi_fields_and_come_back()
    {
        // The real router over the real field map: a speed that has no WMI field would throw here.
        var fields = new Dictionary<(string, int), int>();
        foreach (var (register, field) in WmiMap.Fields)
        {
            fields[(field.ClassName, field.Index)] = _ec[register];
        }

        var wmi = new FieldMemory(fields);
        using var worker = new EcWorker(RoutedEcRegisters.Create(wmi, null, Layout(Gf63).Wmi), new FakeEcLock(), TimeSpan.FromMilliseconds(50));
        var gateway = new EcGateway(worker, new Wmi1GatewaySetup(Gf63, List.GroupOf(Gf63)!, PreStateStore.ForWmi1(_folder), PreStateStore.ForWmi1Fans(_folder)), _log);
        var control = new Wmi1ExperimentalControl(worker, gateway, Layout(Gf63), Gf63, DeviceMatch.None, confirmed: false, readOnly: false, _log);
        var before = await control.ReadControlStateAsync(PortUse.None);

        (await control.SetFanSpeedsAsync(new FanSpeeds([0, 30, 50, 60, 70, 80, 100], [10, 30, 50, 60, 70, 80, 90]))).Status.Should().Be(WriteStatus.Applied);
        var curve = await control.ReadControlStateAsync(PortUse.None);
        (await control.RestoreFanSpeedsAsync()).Status.Should().Be(WriteStatus.Applied);
        var after = await control.ReadControlStateAsync(PortUse.None);

        curve.FanCurves.Cpu.Points.Select(p => p.SpeedPercent).Should().Equal(0, 30, 50, 60, 70, 80, 100);
        curve.FanCurves.Cpu.Points.Select(p => p.UpThresholdC).Should().Equal(before.FanCurves.Cpu.Points.Select(p => p.UpThresholdC));
        curve.FanMode.Should().Be(FanMode.Advanced);
        after.FanCurves.Should().Be(before.FanCurves);
        after.FanMode.Should().Be(FanMode.Auto);
    }

    [Fact]
    public async Task The_curve_window_applies_and_goes_back_through_the_main_windows_commands()
    {
        // The made-up memory holds the P65's own table: a fan table like any other here.
        var control = Control();
        var (controls, _) = ViewModel(control);
        await controls.RefreshAsync(PortUse.None);
        using var editor = new FanSpeedEditorViewModel(new Wmi1FanSpeedSource(controls, _status, control), new FakeConfirm());
        await editor.LoadAsync();
        editor.MovePoint(CurveFan.Cpu, 6, 100);

        await editor.ApplyCommand.ExecuteAsync(null);

        (_ec[0x78], _ec[0xF4], controls.IsFanCurveOn).Should().Be((100, 0x8D, true));
        (editor.StateText, editor.MessageKind).Should().Be((Strings.FanSpeeds_On, MessageKind.Info));
        editor.Message.Should().Be(_status.Message);

        // The main window's way back, with the curve window open: it shows what the laptop holds now.
        await controls.RevertExperimentalCommand.ExecuteAsync(null);
        SpinWait.SpinUntil(() => editor.Rows[6].Speed == "80", TimeSpan.FromSeconds(5)).Should().BeTrue();
        SpinWait.SpinUntil(() => !editor.IsBusy, TimeSpan.FromSeconds(5)).Should().BeTrue();
        editor.MovePoint(CurveFan.Cpu, 6, 100);
        await editor.ApplyCommand.ExecuteAsync(null);

        await editor.RestoreCommand.ExecuteAsync(null);

        (_ec[0x78], _ec[0xF4], controls.ActiveFanMode).Should().Be((80, 0x0D, FanMode.Auto));
        _ec.Writes.Should().OnlyContain(w => w.Register == 0xF2 || w.Register == 0xF4 || ExperimentalFanTable.IsSpeedRegister(w.Register));
    }

    [Fact]
    public async Task Turned_off_control_can_look_at_the_curve_but_not_write_it()
    {
        var control = Control(readOnly: true);
        var (controls, _) = ViewModel(control);
        await controls.RefreshAsync(PortUse.None);
        using var editor = new FanSpeedEditorViewModel(new Wmi1FanSpeedSource(controls, _status, control), new FakeConfirm());

        await editor.LoadAsync();

        editor.HasTable.Should().BeTrue();
        editor.ApplyCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task Read_only_refuses_the_fan_speeds()
    {
        var control = Control(readOnly: true);

        (await control.SetFanSpeedsAsync(new FanSpeeds([0, 30, 50, 60, 70, 80, 100], [0, 30, 50, 60, 70, 80, 100]))).Status.Should().Be(WriteStatus.Rejected);
        (await control.RestoreFanSpeedsAsync()).Status.Should().Be(WriteStatus.Rejected);

        _ec.Writes.Should().BeEmpty();
    }

    private sealed class FieldMemory(Dictionary<(string Class, int Index), int> fields) : IWmiFields
    {
        public IReadOnlyList<int> Read(string className, IReadOnlyList<int> indexes) => [.. indexes.Select(i => fields[(className, i)])];

        public void Write(string className, int index, byte value) => fields[(className, index)] = value;
    }
}
