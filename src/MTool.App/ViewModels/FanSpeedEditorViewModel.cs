using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MTool.App.Resources;
using MTool.Core.Ec;
using MTool.Core.Profiles;

namespace MTool.App.ViewModels;

/// <summary>
/// The curve window of experimental control (plan asama17, 17b): the laptop's own table with its temperatures fixed,
/// one curve on a single-fan laptop, and "Factory" to go back. There are no profiles and nothing is saved in
/// settings.json: the laptop holds the curve, and only "Apply" or "Factory" writes. One per window.
/// </summary>
internal sealed partial class FanSpeedEditorViewModel : ObservableObject, IDisposable
{
    private readonly IFanSpeedSource _source;
    private readonly IConfirm _confirm;
    private FanCurves? _draft; // on a single-fan laptop both are the one curve
    private bool? _curveOn;
    private bool _stale; // the main window changed the laptop's table; read again as soon as the laptop is free
    private bool _disposed;

    public FanSpeedEditorViewModel(IFanSpeedSource source, IConfirm confirm)
    {
        (_source, _confirm, _curveOn) = (source, confirm, source.IsCurveOn);
        Rows = Array.AsReadOnly([.. Enumerable.Range(0, CurveValidator.PointCount).Select(i => new FanSpeedRowViewModel(i, (index, speed) => MovePoint(SelectedFan, index, speed)))]);
        source.Changed += OnSourceChanged;
        source.Reverted += OnReverted;
    }

    /// <summary>The laptop's table as last read; null before the first read and when that failed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTable), nameof(CanReload), nameof(HasTwoFans), nameof(IsReadOnly), nameof(StateText), nameof(RestoreTip))]
    public partial FanSpeedTable? Table { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Points), nameof(OtherCurve))]
    public partial CurveFan SelectedFan { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadOnly), nameof(CanReload))]
    public partial bool IsBusy { get; private set; }

    /// <summary>What the last write did, or why the table could not be read.</summary>
    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial MessageKind MessageKind { get; private set; }

    public IReadOnlyList<FanSpeedRowViewModel> Rows { get; }

    public bool HasTable => Table is not null;

    /// <summary>The read failed: the user may try again.</summary>
    public bool CanReload => Table is null && !IsBusy;

    public bool HasTwoFans => Table is { Gpu: not null };

    public bool IsReadOnly => Table is not { IsEditable: true } || IsBusy;

    /// <summary>Whether the fans follow the curve now, or why it cannot be changed.</summary>
    public string? StateText => Table switch
    {
        null => null,
        { IsEditable: false } => Strings.FanSpeeds_NotEditable,
        { IsOn: true } => Strings.FanSpeeds_On,
        _ => Strings.FanSpeeds_Off,
    };

    public string RestoreTip => Table is { CanRestore: false } ? Strings.FanSpeeds_FactoryNone : Strings.FanSpeeds_FactoryTip;

    public bool IsDirty => Table is { } table && _draft != CurvesOf(table);

    /// <summary>What the gateway would refuse; empty for a table that cannot be edited anyway.</summary>
    public IReadOnlyList<string> Errors => Table is not { IsEditable: true } || _draft is not { } draft ? []
        : !HasTwoFans ? CurveValidator.ValidateSpeeds(draft.Cpu)
        : [.. CurveValidator.ValidateSpeeds(draft.Cpu).Select(e => $"CPU: {e}"), .. CurveValidator.ValidateSpeeds(draft.Gpu).Select(e => $"GPU: {e}")];

    public bool HasErrors => Errors.Count > 0;

    /// <summary>The laptop's own table may break the rules for a new curve; that is a warning only once the user has changed it.</summary>
    public MessageKind ErrorsKind => IsDirty ? MessageKind.Warning : MessageKind.Info;

    public IReadOnlyList<PointViewModel>? Points
    {
        get
        {
            if (_draft is null)
            {
                return null;
            }

            var curve = CurveOf(_draft, SelectedFan);
            return [.. curve.Points.Select((p, i) => new PointViewModel(i, p.UpThresholdC, p.SpeedPercent, CurveEditing.SpeedLimits(curve, i), FixedThreshold: true))];
        }
    }

    /// <summary>The fan not being edited; null on a single-fan laptop.</summary>
    public FanCurve? OtherCurve => HasTwoFans && _draft is { } draft ? CurveOf(draft, SelectedFan == CurveFan.Cpu ? CurveFan.Gpu : CurveFan.Cpu) : null;

    /// <summary>Reads the laptop's table; the draft becomes it.</summary>
    [RelayCommand]
    public Task LoadAsync() => RunAsync(async () =>
    {
        Message = null;
        await ReadAsync();
    });

    /// <summary>Dragging, the arrow keys and the number table all come here; the speed lands on the nearest allowed value.</summary>
    public void MovePoint(CurveFan fan, int index, int speedPercent)
    {
        if (IsReadOnly || _draft is not { } draft)
        {
            return;
        }

        var moved = CurveEditing.MoveSpeed(CurveOf(draft, fan), index, speedPercent);
        SetDraft(!HasTwoFans ? new FanCurves(moved, moved) : fan == CurveFan.Cpu ? draft with { Cpu = moved } : draft with { Gpu = moved });
    }

    public void Dispose()
    {
        _disposed = true;
        _source.Changed -= OnSourceChanged;
        _source.Reverted -= OnReverted;
    }

    /// <summary>Before the window closes. Speeds that are being written are not lost, so nothing is asked then.</summary>
    public bool ConfirmClose() => !IsDirty || IsBusy || _confirm.Ask(Strings.FanSpeeds_DiscardQuestion);

    private bool CanApply() => !IsReadOnly && _source.CanWrite && Errors.Count == 0 && Table is { } table && (IsDirty || !table.IsOn);

    private bool CanRevert() => IsDirty && !IsBusy;

    private bool CanRestore() => Table is { CanRestore: true } && !IsBusy && _source.CanWrite;

    [RelayCommand(CanExecute = nameof(CanApply))]
    private Task ApplyAsync() => WriteAsync(() => _source.ApplyAsync(new FanSpeeds(SpeedsOf(_draft!.Cpu), HasTwoFans ? SpeedsOf(_draft.Gpu) : null)));

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private Task RestoreAsync() => WriteAsync(_source.RestoreAsync);

    [RelayCommand(CanExecute = nameof(CanRevert))]
    private void Revert()
    {
        Message = null;
        SetDraft(CurvesOf(Table!));
    }

    /// <summary>
    /// Shows what the laptop holds afterwards, whatever the write said. Only a refusal, which changed nothing, keeps
    /// the user's draft.
    /// </summary>
    private Task WriteAsync(Func<Task<FanSpeedMessage>> write) => RunAsync(async () =>
    {
        var draft = _draft;
        Message = null;
        var result = await write();
        if (_disposed)
        {
            return;
        }

        await ReadAsync();
        (Message, MessageKind) = (result.Text, result.Kind);
        if (result.Kind == MessageKind.Warning && Table is not null)
        {
            SetDraft(draft);
        }
    });

    private async Task ReadAsync()
    {
        var (table, problem) = await _source.ReadAsync();
        if (_disposed)
        {
            return;
        }

        if (table is { Gpu: null })
        {
            SelectedFan = CurveFan.Cpu;
        }

        Table = table;
        SetDraft(table is null ? null : CurvesOf(table));
        if (problem is not null)
        {
            (Message, MessageKind) = (problem.Text, problem.Kind);
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await action();
        }
        finally
        {
            IsBusy = false;
        }

        ReloadIfStale();
    }

    /// <summary>
    /// The main window turned the curve on or off: followed with one read. Not every event reads: the WMI2 window
    /// raises one per round.
    /// </summary>
    private void OnSourceChanged(object? sender, EventArgs e)
    {
        NotifyCommands();
        if (_source.IsCurveOn is { } on && on != _curveOn)
        {
            _curveOn = on;
            _stale |= !IsBusy && Table is { } table && table.IsOn != on; // a write of this window reads the table itself
        }

        ReloadIfStale();
    }

    private void OnReverted(object? sender, EventArgs e)
    {
        _stale = true;
        ReloadIfStale();
    }

    /// <summary>Waits while another action holds the laptop: its end raises the next event. Speeds the user has changed stay.</summary>
    private void ReloadIfStale()
    {
        if (!_stale || IsBusy || !_source.CanWrite)
        {
            return;
        }

        _stale = false;
        var draft = IsDirty ? _draft : null;
        _ = RunAsync(async () =>
        {
            Message = null;
            await ReadAsync();
            if (draft is not null && Table is not null)
            {
                SetDraft(draft);
            }
        });
    }

    private void SetDraft(FanCurves? draft)
    {
        _draft = draft;
        OnPropertyChanged(nameof(Points));
        OnPropertyChanged(nameof(OtherCurve));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Errors));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(ErrorsKind));
        ShowRows();
        NotifyCommands();
    }

    partial void OnSelectedFanChanged(CurveFan value) => ShowRows();

    partial void OnIsBusyChanged(bool value) => NotifyCommands();

    private void ShowRows()
    {
        foreach (var (row, point) in Rows.Zip(Points ?? []))
        {
            row.Show(point);
        }
    }

    private void NotifyCommands()
    {
        ApplyCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
        RevertCommand.NotifyCanExecuteChanged();
    }

    private static FanCurves CurvesOf(FanSpeedTable table) => new(table.Cpu, table.Gpu ?? table.Cpu);

    private static FanCurve CurveOf(FanCurves curves, CurveFan fan) => fan == CurveFan.Cpu ? curves.Cpu : curves.Gpu;

    private static int[] SpeedsOf(FanCurve curve) => [.. curve.Points.Select(p => p.SpeedPercent)];
}
