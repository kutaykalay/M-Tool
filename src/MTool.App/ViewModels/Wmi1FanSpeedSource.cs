using System.ComponentModel;
using MTool.App.Resources;
using MTool.Core;
using MTool.Core.Device;
using MTool.Core.Ec;

namespace MTool.App.ViewModels;

/// <summary>The curve window on a listed WMI1 laptop: writes take their turn with the main window's, whose message they share.</summary>
internal sealed class Wmi1FanSpeedSource : IFanSpeedSource
{
    private readonly ControlsViewModel _controls;
    private readonly StatusViewModel _status;
    private readonly IExperimentalControl _control;

    private EventHandler? _changed;

    public Wmi1FanSpeedSource(ControlsViewModel controls, StatusViewModel status, IExperimentalControl control) =>
        (_controls, _status, _control) = (controls, status, control);

    /// <summary>Follows the main window's view model, which outlives every curve window, only while someone listens.</summary>
    public event EventHandler? Changed
    {
        add
        {
            if (_changed is null)
            {
                _controls.PropertyChanged += OnControlsChanged;
            }

            _changed += value;
        }

        remove
        {
            _changed -= value;
            if (_changed is null)
            {
                _controls.PropertyChanged -= OnControlsChanged;
            }
        }
    }

    public event EventHandler? Reverted
    {
        add => _controls.ExperimentalReverted += value;
        remove => _controls.ExperimentalReverted -= value;
    }

    public bool CanWrite => _controls.CanWrite;

    public bool? IsCurveOn => _controls.ActiveFanMode is { } mode ? mode == FanMode.Advanced : null;

    public async Task<(FanSpeedTable? Table, FanSpeedMessage? Problem)> ReadAsync()
    {
        try
        {
            return (await _control.ReadFanTableAsync(), null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, new FanSpeedMessage(string.Format(Strings.Controls_ReadFailed, ex.Message), MessageKind.Warning));
        }
    }

    public Task<FanSpeedMessage> ApplyAsync(FanSpeeds speeds) => WriteAsync(() => _controls.SetFanSpeedsAsync(speeds));

    public Task<FanSpeedMessage> RestoreAsync() => WriteAsync(_controls.RestoreFanSpeedsAsync);

    private async Task<FanSpeedMessage> WriteAsync(Func<Task<bool>> write) =>
        await write() && _status.Message is { } text
            ? new FanSpeedMessage(text, _status.MessageKind)
            : new FanSpeedMessage(Strings.FanSpeeds_Busy, MessageKind.Warning);

    private void OnControlsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ControlsViewModel.CanWrite) or nameof(ControlsViewModel.ActiveFanMode))
        {
            _changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
