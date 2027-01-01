using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MTool.App.Resources;
using MTool.Core.Device;
using MTool.Core.Ec;
using MTool.Core.Power;
using MTool.Core.Profiles;
using MTool.Core.Sensors;
using TooltipText = MTool.App.Tray.TrayTooltip;

namespace MTool.App.ViewModels;

/// <summary>Ties the window, the tray tooltip and the sensor poller together.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    /// <summary>1 s with the window open, 5 s for the tray tooltip.</summary>
    public static readonly TimeSpan VisibleInterval = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan HiddenInterval = TimeSpan.FromSeconds(5);

    private readonly SensorPoller _poller;
    private readonly ProfileService _service;
    private readonly IUiDispatcher _ui;
    private readonly IP65Control _control;
    private string? _autoReapplyMessage;
    private bool _windowVisible;

    public MainViewModel(
        SensorPoller poller, ProfileService service, IP65Control control, IPowerSource powerSource, INotifier notifier, IUiDispatcher ui, TimeProvider time,
        CultureInfo? windowsUi = null)
    {
        (_poller, _service, _ui, _control) = (poller, service, ui, control);
        Status = new StatusViewModel(notifier, ui, time);
        Controls = new ControlsViewModel(service, control, Status, ui);
        PowerSwitch = new PowerSwitchViewModel(service, powerSource, Status, ui, isAvailable: control is not IExperimentalControl);
        Language = new LanguageViewModel(service, Status, notifier, windowsUi ?? CultureInfo.CurrentUICulture);
        TrayTooltip = TooltipText.Format(poller.Latest, Controls.TooltipProfile, Controls.ShowGpu);

        poller.ReadingChanged += reading => ui.Post(() =>
        {
            Sensors.Apply(reading);
            UpdateTooltip();
            // One more WMI read per round, only while the window is open: the Fn key changes the backlight.
            if (_windowVisible)
            {
                _ = Controls.FollowKeyboardBacklightAsync();
            }
        });

        // The tooltip names the profile the EC holds, not the one asked for (they differ in dry-run
        // and after a reboot).
        Controls.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ControlsViewModel.ActiveProfileLabel))
            {
                UpdateTooltip();
            }
        };
    }

    public SensorsViewModel Sensors { get; } = new();

    public ControlsViewModel Controls { get; }

    public StatusViewModel Status { get; }

    public PowerSwitchViewModel PowerSwitch { get; }

    public LanguageViewModel Language { get; }

    [ObservableProperty]
    public partial string TrayTooltip { get; private set; }

    /// <summary>Does not read the port: start-up may be at sign-in, and the window reads it when opened.</summary>
    /// <param name="startupWarnings">Settings problems found while loading (shown once).</param>
    public async Task InitializeAsync(IReadOnlyList<string> startupWarnings)
    {
        if (startupWarnings.Count > 0)
        {
            Status.ShowWarning(string.Join(" ", startupWarnings));
        }

        await Controls.RefreshAsync(PortUse.None);
        UpdateTooltip();
    }

    public async Task OnWindowShownAsync()
    {
        _windowVisible = true;
        _poller.SetInterval(VisibleInterval);
        _ = _poller.PollNowAsync();
        await Controls.RefreshAsync(PortUse.Allowed);
    }

    /// <summary>
    /// Shows the result of an automatic reapply (start-up, resume, retry) on the UI thread. Success
    /// is quiet and clears an earlier automatic warning; a rejection is a warning band; a failed
    /// write is the usual error band and balloon. The controls are reread without the port.
    /// </summary>
    public async Task OnAutoReappliedAsync(AutoReapplyResult result)
    {
        var worst = ReapplySummary.Worst(result.Outcomes);
        if (worst is null || worst.Status is WriteStatus.Applied or WriteStatus.DryRun)
        {
            if (_autoReapplyMessage is { } earlier)
            {
                Status.ClearMessage(ifShowing: earlier);
                _autoReapplyMessage = null;
            }
        }
        else
        {
            Status.Report(new CommandResult(worst with { Message = string.Format(FailedFormat(result.Trigger), worst.Message) }));
            _autoReapplyMessage = Status.Message;
        }

        await Controls.RefreshAsync(PortUse.None);
    }

    public void OnWindowHidden()
    {
        _windowVisible = false;
        _poller.SetInterval(HiddenInterval);
        Controls.CancelKeyboardBacklightDrag();
    }

    /// <summary>A new editor for one editor window; the window disposes it when it closes.</summary>
    public FanCurveEditorViewModel CreateEditor(IConfirm confirm) => new(_service, Controls, Status, confirm, _ui);

    /// <summary>The curve window of experimental control; the window disposes it when it closes.</summary>
    internal FanSpeedEditorViewModel CreateFanSpeedEditor(IConfirm confirm) => _control is IExperimentalControl experimental
        ? new FanSpeedEditorViewModel(new Wmi1FanSpeedSource(Controls, Status, experimental), confirm)
        : throw new InvalidOperationException("Only experimental control has fan speeds of its own; the P65 has profiles.");

    // A whole sentence per trigger: the words around the trigger do not keep their order in every language.
    private static string FailedFormat(ReapplyTrigger trigger) => trigger switch
    {
        ReapplyTrigger.Startup => Strings.Main_ReapplyStartup,
        ReapplyTrigger.Resume => Strings.Main_ReapplyResume,
        ReapplyTrigger.PowerSource => Strings.Main_ReapplyPowerSource,
        _ => Strings.Main_ReapplyRetry,
    };

    private void UpdateTooltip() => TrayTooltip = TooltipText.Format(_poller.Latest, Controls.TooltipProfile, Controls.ShowGpu);
}
