using MTool.Core.Device;
using MTool.Core.Ec;

namespace MTool.App.ViewModels;

/// <summary>
/// The live WMI2 values plus experimental control, on a listed laptop (CLAUDE.md, "Deneysel yazma").
/// Every write goes through the WMI2 gateway, which checks it, takes the "before M-Tool" snapshot and reads it back.
/// </summary>
internal interface IWmi2Control : IWmi2LiveSource
{
    /// <summary>The session's layout check, read when control opened; when it failed, every write of the session is refused.</summary>
    Wmi2LayoutResult Layout { get; }

    /// <summary>The write-path test (K5) passed in this session; until then a real change is refused.</summary>
    bool IsWritePathTested { get; }

    /// <summary>K5: writes the current performance byte again and reads it back.</summary>
    Task<Wmi2WriteOutcome> TestWritePathAsync(CancellationToken cancellationToken);

    Task<Wmi2WriteOutcome> ApplyAsync(Wmi2Change change, CancellationToken cancellationToken);

    /// <summary>The fan curves for the curve window: read when it opens and after a write, never by a round.</summary>
    Task<FanSpeedTable> ReadFanTableAsync(CancellationToken cancellationToken);

    /// <summary>M-Tool saved the laptop's own fan table, so it has written a curve on this laptop.</summary>
    bool HasOwnFanTable { get; }

    /// <summary>New fan speeds on the laptop's own thresholds, one outcome for the whole curve.</summary>
    Task<Wmi2WriteOutcome> ApplyFanSpeedsAsync(FanSpeeds speeds, CancellationToken cancellationToken);

    /// <summary>The fan speeds from before M-Tool, and the auto fan mode.</summary>
    Task<Wmi2WriteOutcome> RestoreFanSpeedsAsync(CancellationToken cancellationToken);

    /// <summary>"Back to before M-Tool": the fan speeds if M-Tool changed them, then one outcome per ceiling register, in ceiling order.</summary>
    Task<IReadOnlyList<Wmi2WriteOutcome>> RevertAsync(CancellationToken cancellationToken);
}
