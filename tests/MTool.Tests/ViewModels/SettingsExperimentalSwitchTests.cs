using MTool.App.ViewModels;
using MTool.Core.Device;
using MTool.Core.Profiles;
using MTool.Core.Settings;

namespace MTool.Tests.ViewModels;

/// <summary>The WMI2 window keeps "only read" in settings.json and changes nothing else there.</summary>
public sealed class SettingsExperimentalSwitchTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mtool-switch-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Control_is_on_until_turned_off_and_saving_changes_nothing_else()
    {
        var store = new SettingsStore(_folder);
        var loaded = AppSettings.Default with { DryRun = false, Language = "tr", Desired = new DesiredState("Cool", PerformanceMode.Eco) };
        var experimental = new SettingsExperimentalSwitch(store, loaded);
        experimental.ReadOnly.Should().BeFalse();

        experimental.Save(true);

        experimental.ReadOnly.Should().BeTrue();
        store.Load().Settings.Should().Be(loaded with { ExperimentalReadOnly = true });

        experimental.Save(false);

        store.Load().Settings.Should().Be(loaded);
    }

    [Fact]
    public void A_choice_that_could_not_be_saved_does_not_count()
    {
        File.WriteAllText(Path.Combine(_folder, "settings.json"), """{ "schemaVersion": 99 }""");
        var store = new SettingsStore(_folder);
        var loaded = store.Load().Settings; // a newer M-Tool's file: this session may not save over it
        var experimental = new SettingsExperimentalSwitch(store, loaded);

        var save = () => experimental.Save(true);

        save.Should().Throw<IOException>();
        experimental.ReadOnly.Should().BeFalse();
    }
}
