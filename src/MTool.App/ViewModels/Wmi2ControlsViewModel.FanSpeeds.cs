using System.ComponentModel;
using MTool.App.Resources;
using MTool.Core.Device;
using MTool.Core.Ec;

namespace MTool.App.ViewModels;

/// <summary>The curve window on a WMI2 laptop: its writes are this window's writes, with the same test, hold and result.</summary>
internal sealed partial class Wmi2ControlsViewModel : IFanSpeedSource
{
    bool IFanSpeedSource.CanWrite => CanWrite();

    bool? IFanSpeedSource.IsCurveOn => FanMode is { } mode ? mode == Wmi2FanMode.Advanced : null;

    event EventHandler? IFanSpeedSource.Changed
    {
        add => _fanSpeedsChanged += value;
        remove => _fanSpeedsChanged -= value;
    }

    event EventHandler? IFanSpeedSource.Reverted
    {
        add => _reverted += value;
        remove => _reverted -= value;
    }

    private event EventHandler? _fanSpeedsChanged;

    private event EventHandler? _reverted;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(FanMode))
        {
            _fanSpeedsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Holds the source like a write, so it is not closed under the read. A round that is running does not matter: they take turns.</summary>
    async Task<(FanSpeedTable? Table, FanSpeedMessage? Problem)> IFanSpeedSource.ReadAsync()
    {
        if (Control is not { } control || IsWriting || IsSwitching || _live.IsStopped)
        {
            return (null, new FanSpeedMessage(Strings.Wmi2_ProblemUnreachable, MessageKind.Warning));
        }

        (IsWriting, _live.IsSourceHeld) = (true, true);
        try
        {
            return (await control.ReadFanTableAsync(_closing.Token), null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error("WMI2 fan table could not be read", ex);
            return (null, new FanSpeedMessage(Strings.Wmi2_ProblemUnreachable, MessageKind.Warning));
        }
        finally
        {
            (IsWriting, _live.IsSourceHeld) = (false, false);
        }
    }

    Task<FanSpeedMessage> IFanSpeedSource.ApplyAsync(FanSpeeds speeds) =>
        WriteFanSpeedsAsync("fan speeds", control => control.ApplyFanSpeedsAsync(speeds, _closing.Token));

    Task<FanSpeedMessage> IFanSpeedSource.RestoreAsync() =>
        WriteFanSpeedsAsync("the laptop's own fan speeds", control => control.RestoreFanSpeedsAsync(_closing.Token));

    private async Task<FanSpeedMessage> WriteFanSpeedsAsync(string what, Func<IWmi2Control, Task<Wmi2WriteOutcome>> write)
    {
        if (!CanWrite())
        {
            return new FanSpeedMessage(Strings.FanSpeeds_Busy, MessageKind.Warning);
        }

        _shownOutcome = null; // the write-path test may fail before the speeds are tried
        await RunWriteAsync(what, warning: null, async control => Show(await write(control)));
        var outcome = _shownOutcome;

        _msiCurveRestored &= outcome?.Status != WriteStatus.Applied;

        // A failed write is an error here: the laptop's table is shown again then, not the user's draft.
        var kind = outcome?.Status is WriteStatus.FailedRecovered or WriteStatus.FailedUnrecovered ? MessageKind.Error
            : Result is null ? MessageKind.Warning
            : ResultKind;
        return new FanSpeedMessage(Result ?? Strings.Wmi2_ProblemUnreachable, kind);
    }
}
