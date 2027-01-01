using MTool.App.Hardware;
using MTool.App.Resources;
using MTool.App.ViewModels;
using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;
using MTool.Core.Profiles;
using MTool.Core.Resources;
using MTool.Core.Settings;
using MTool.Tests.Fakes;

namespace MTool.Tests.Device;

/// <summary>Cooler Boost and the charge limit of a listed WMI1 laptop, from the router to the main window's view model (plan asama17, 17c).</summary>
public sealed class Wmi1PortControlTests : IDisposable
{
    private static readonly IReadOnlyList<DeviceConfig> Catalog = DeviceConfigLoader.LoadEmbedded(new ListLog());
    private static readonly Wmi1FirmwareList List = Wmi1FirmwareList.LoadEmbedded(Catalog, new ListLog())!;

    private readonly FieldMemory _wmi = new();
    private readonly FakeEcRegisters _port = new();
    private readonly ListLog _log = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("mtool-wmi1-portcontrol-").FullName;
    private readonly StatusViewModel _status = new(new FakeNotifier(), new ImmediateDispatcher(), TimeProvider.System);
    private readonly List<EcWorker> _workers = [];

    public Wmi1PortControlTests()
    {
        var memory = P65Memory.FactorySnapshot();
        (memory[0xF2], memory[0xF4]) = (0xC1, 0x0D);
        foreach (var (register, field) in WmiMap.Fields)
        {
            _wmi.Values[(field.ClassName, field.Index)] = memory[register];
        }

        (_port[0x98], _port[0xEF]) = (0x02, 0xD0);
    }

    public void Dispose()
    {
        _status.Dispose();
        _workers.ForEach(w => w.Dispose());
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>As a session builds it: the matched record, the real router, WMI fields and a port that only holds two registers.</summary>
    private Wmi1ExperimentalControl Control(string version = "16R5EMS1.102", bool pawnIo = true, bool readOnly = false)
    {
        var firmware = new FirmwareInfo(version, "");
        var record = DeviceSelection.Choose(firmware, Catalog, EmbeddedDevices.Wmi1GenericId).Record;
        var group = List.GroupOf(firmware)!;
        var layout = DeviceLayout.From(record);
        layout = (pawnIo ? layout : layout.WithoutPortFeatures()).WithExperimentalModes(group);
        var worker = new EcWorker(new RoutedEcRegisters(_wmi, pawnIo ? _port : null, layout.Wmi), new FakeEcLock(), TimeSpan.FromMilliseconds(50));
        _workers.Add(worker);
        var gateway = new EcGateway(
            worker,
            new Wmi1GatewaySetup(
                firmware, group, PreStateStore.ForWmi1(_folder), PreStateStore.ForWmi1Fans(_folder),
                PortPreState: r => PreStateStore.ForWmi1Port(_folder, r), PortAvailable: pawnIo),
            _log);
        return new Wmi1ExperimentalControl(worker, gateway, layout, firmware, DeviceMatch.None, confirmed: false, readOnly, _log);
    }

    private (ControlsViewModel Controls, ProfileService Service) ViewModel(IP65Control control)
    {
        var service = new ProfileService(control, ProfileCatalog.BuiltIn, new SettingsStore(_folder), AppSettings.Default, _log);
        return (new ControlsViewModel(service, control, _status, new ImmediateDispatcher()), service);
    }

    [Fact]
    public async Task Opening_the_window_never_uses_the_port_and_says_why_the_state_is_unknown()
    {
        var (controls, _) = ViewModel(Control());

        await controls.RefreshAsync(PortUse.Allowed);

        _port.Accesses.Should().Be(0);
        (controls.ShowCoolerBoost, controls.ShowChargeLimit, controls.CanWritePort).Should().Be((true, true, true));
        (controls.CoolerBoostOn, controls.ChargeLimitLabel, controls.ShowPortHint).Should().Be(((bool?)null, Strings.Charge_Unknown, true));
        _status.Message.Should().BeNullOrEmpty("nothing failed");
    }

    [Fact]
    public async Task The_first_change_shows_both_settings_and_nothing_is_kept_for_later()
    {
        var (controls, service) = ViewModel(Control());
        await controls.RefreshAsync(PortUse.Allowed);

        await controls.SetCoolerBoostCommand.ExecuteAsync(true);

        (controls.CoolerBoostOn, controls.ChargeLimitActual, controls.ShowPortHint).Should().Be(((bool?)true, (int?)80, false));
        controls.ChargeLimitDraft = 60;
        await controls.ApplyChargeLimitCommand.ExecuteAsync(null);

        (_port[0x98], _port[0xEF]).Should().Be((0x82, 0xBC));
        controls.ChargeLimitActual.Should().Be(60);
        service.Desired.Should().Be(AppSettings.Default.Desired);
        _status.ShowReapply.Should().BeFalse();

        await controls.RevertExperimentalCommand.ExecuteAsync(null);

        (_port[0x98], _port[0xEF]).Should().Be((0x02, 0xD0));
        (controls.CoolerBoostOn, controls.ChargeLimitActual).Should().Be(((bool?)false, (int?)80));
        _status.MessageKind.Should().Be(MessageKind.Info);
    }

    [Fact]
    public async Task A_wake_forgets_both_and_reads_nothing()
    {
        var control = Control();
        await control.SetCoolerBoostAsync(true);
        var accesses = _port.Accesses;

        await control.ForgetPortStateAsync();

        control.CachedPortState.Should().BeNull();
        (await control.ReadControlStateAsync(PortUse.Allowed)).Port.Should().BeNull();
        _port.Accesses.Should().Be(accesses);
    }

    [Fact]
    public async Task A_result_from_before_a_wake_is_not_shown()
    {
        var control = Control();
        _port.AfterWrite = _ => control.ForgetPortStateAsync();

        (await control.SetCoolerBoostAsync(true)).Status.Should().Be(WriteStatus.Applied);

        control.CachedPortState.Should().BeNull();
    }

    [Fact]
    public async Task A_failure_makes_both_unknown_and_closes_every_write()
    {
        var control = Control();
        var (controls, _) = ViewModel(control);
        await control.SetCoolerBoostAsync(false);
        control.CachedPortState.Should().NotBeNull();
        _port.StuckRegisters.Add(0xEF);

        await controls.ApplyChargeLimitCommand.ExecuteAsync(null);

        _status.MessageKind.Should().Be(MessageKind.Error);
        control.CachedPortState.Should().BeNull();
        (controls.CanWrite, controls.CanWritePort, controls.ShowPortHint).Should().Be((false, false, false));
    }

    [Fact]
    public async Task Without_PawnIO_both_are_hidden_and_the_rest_works()
    {
        var control = Control(pawnIo: false);
        var (controls, _) = ViewModel(control);
        await controls.RefreshAsync(PortUse.Allowed);

        (controls.ShowCoolerBoost, controls.ShowChargeLimit, controls.CanWritePort, controls.ShowPortHint).Should().Be((false, false, false, false));
        (await control.SetCoolerBoostAsync(true)).Status.Should().Be(WriteStatus.Rejected);
        (await control.SetPerformanceAsync(PerformanceMode.Eco)).Status.Should().Be(WriteStatus.Applied);
        (await control.RevertAsync()).Status.Should().Be(WriteStatus.Applied);
    }

    [Fact]
    public async Task When_the_laptop_stops_answering_the_last_known_state_is_not_kept()
    {
        var control = Control();
        await control.SetCoolerBoostAsync(true);
        _port.AccessError = new EcAccessException("gone");

        (await control.SetCoolerBoostAsync(false)).Status.Should().Be(WriteStatus.Rejected);

        control.CachedPortState.Should().BeNull();
    }

    [Fact]
    public async Task Going_back_without_PawnIO_says_that_the_modes_went_back_and_the_limit_did_not()
    {
        await Control().SetChargeLimitAsync(60);
        var control = Control(pawnIo: false);
        await control.SetPerformanceAsync(PerformanceMode.Eco);

        var outcome = await control.RevertAsync();

        outcome.Status.Should().Be(WriteStatus.Rejected);
        outcome.Message.Should().StartWith(CoreStrings.Write_Applied).And.Contain("PawnIO");
    }

    [Fact]
    public async Task Read_only_refuses_both_and_the_way_back()
    {
        var control = Control(readOnly: true);

        (await control.SetCoolerBoostAsync(true)).Status.Should().Be(WriteStatus.Rejected);
        (await control.SetChargeLimitAsync(60)).Status.Should().Be(WriteStatus.Rejected);
        (await control.RevertAsync()).Status.Should().Be(WriteStatus.Rejected);

        _port.Accesses.Should().Be(0);
    }

    [Fact]
    public void Every_listed_laptop_offers_a_port_setting_only_where_its_record_routes_it()
    {
        foreach (var (group, family) in List.Groups.SelectMany(g => g.Families.Select(f => (g, f))))
        {
            var record = DeviceSelection.Choose(new FirmwareInfo(family + "01", ""), Catalog, EmbeddedDevices.Wmi1GenericId).Record;
            var layout = DeviceLayout.From(record).WithExperimentalModes(group);

            layout.Wmi.PortRegisters.Should().Contain(Wmi1PortRules.Registers(group.ChargeLimit), family);
            (layout.Capabilities.CoolerBoost, layout.Capabilities.ChargeLimit).Should().Be((true, group.ChargeLimit), family);
        }
    }

    [Fact]
    public async Task The_oldest_laptops_show_cooler_boost_only()
    {
        _wmi.Values[(WmiMap.Fields[0xF4].ClassName, WmiMap.Fields[0xF4].Index)] = 0x0C;
        var (controls, _) = ViewModel(Control("16P5EMS1.103"));
        await controls.RefreshAsync(PortUse.Allowed);

        await controls.SetCoolerBoostCommand.ExecuteAsync(true);

        (controls.ShowCoolerBoost, controls.ShowChargeLimit, controls.CoolerBoostOn).Should().Be((true, false, (bool?)true));
    }

    [Theory]
    [InlineData(nameof(EcBackends.PreferHybrid), true)]
    [InlineData(nameof(EcBackends.Hybrid), false)] // the command line: as before, WMI only
    [InlineData(nameof(EcBackends.WmiOnly), false)]
    public void Only_the_window_gets_the_port_on_a_listed_laptop(string backend, bool expected)
    {
        PortChoice.For(Enum.Parse<EcBackends>(backend), portAllowed: false, () => true, experimental: true).UsePort.Should().Be(expected);
        PortChoice.For(Enum.Parse<EcBackends>(backend), portAllowed: false, () => true, experimental: false).UsePort.Should().BeFalse();
    }

    [Fact]
    public void A_listed_laptop_without_PawnIO_or_with_one_that_does_not_open_says_so()
    {
        var missing = PortChoice.For(EcBackends.PreferHybrid, portAllowed: false, () => false, experimental: true);

        missing.Should().Be(new PortChoice(UsePort: false, PortFallback.PawnIoMissing));
        PortChoice.DriverFailed.UsePort.Should().BeFalse();
        PortChoice.DriverFailed.Warnings(firmwareRead: true, EcBackends.PreferHybrid).Should().Equal(Strings.Session_PawnIoFailed);
        PortChoice.DriverFailed.LogSuffix.Should().Be(" (PawnIO did not open: port closed)");
    }

    private sealed class FieldMemory : IWmiFields
    {
        public Dictionary<(string Class, int Index), int> Values { get; } = [];

        public IReadOnlyList<int> Read(string className, IReadOnlyList<int> indexes) => [.. indexes.Select(i => Values[(className, i)])];

        public void Write(string className, int index, byte value) => Values[(className, index)] = value;
    }
}
