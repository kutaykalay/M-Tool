using MTool.App.Hardware;
using MTool.App.ViewModels;
using MTool.Core.Device.Config;

namespace MTool.App.Startup;

/// <summary>What the WMI2 window needs for experimental control: where "only read" is kept, how control opens, and the snapshot file it names, as <see cref="AppPaths.Shown"/> gives it.</summary>
/// <param name="Open">
/// Opens control for the firmware the window read, with the window's access gate and the msi-ec list it loaded; it runs off
/// the UI thread.
/// </param>
internal sealed record Wmi2ControlWiring(
    IExperimentalSwitch Switch, Func<Func<bool>, Wmi2FirmwareList, string, CancellationToken, Task<Wmi2ControlOpening>> Open, string PreStatePath);
