using MTool.App.ViewModels;
using MTool.Core.Ec;
using MTool.Core.Profiles;

namespace MTool.Tests.Fakes;

/// <summary>A laptop for the curve window: holds a table in memory and records every read and write.</summary>
internal sealed class FakeFanSpeedSource : IFanSpeedSource
{
    /// <summary>Report #18's tables (GF63 Thin 10SC), which pass the rules for a new curve.</summary>
    public static FanSpeedTable OwnTable { get; } = new(
        FanCurve.Of((0, 38), (55, 43), (64, 48), (73, 54), (76, 60), (82, 70), (88, 85)),
        FanCurve.Of((0, 38), (55, 43), (61, 48), (67, 54), (73, 60), (79, 70), (85, 85)),
        IsEditable: true, IsOn: false, CanRestore: false);

    public FanSpeedTable? Table { get; set; } = OwnTable;

    public FanSpeedMessage Answer { get; set; } = new("done", MessageKind.Info);

    public List<string> Calls { get; } = [];

    public FanSpeeds? Applied { get; private set; }

    /// <summary>When set, a write waits for it.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public bool CanWrite { get; set; } = true;

    public bool? IsCurveOn { get; set; }

    public event EventHandler? Changed;

    public event EventHandler? Reverted;

    public bool HasListener => Changed is not null || Reverted is not null;

    public void RaiseReverted() => Reverted?.Invoke(this, EventArgs.Empty);

    public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public Task<(FanSpeedTable? Table, FanSpeedMessage? Problem)> ReadAsync()
    {
        Calls.Add("read");
        return Task.FromResult((Table, Table is null ? new FanSpeedMessage("unreadable", MessageKind.Warning) : null));
    }

    public async Task<FanSpeedMessage> ApplyAsync(FanSpeeds speeds)
    {
        Calls.Add("apply");
        Applied = speeds;
        if (Hold is { } hold)
        {
            await hold.Task;
        }

        if (Answer.Kind == MessageKind.Info)
        {
            Table = new FanSpeedTable(
                With(Table!.Cpu, speeds.Cpu), speeds.Gpu is { } gpu ? With(Table.Gpu!, gpu) : null, IsEditable: true, IsOn: true, CanRestore: true);
        }

        return Answer;
    }

    public Task<FanSpeedMessage> RestoreAsync()
    {
        Calls.Add("restore");
        Table = OwnTable with { CanRestore = true };
        return Task.FromResult(Answer);
    }

    private static FanCurve With(FanCurve curve, IReadOnlyList<int> speeds) =>
        new([.. curve.Points.Zip(speeds, (point, speed) => point with { SpeedPercent = speed })]);
}
