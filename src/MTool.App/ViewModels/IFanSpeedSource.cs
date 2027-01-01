using MTool.Core.Ec;

namespace MTool.App.ViewModels;

/// <summary>What a fan speed write, or a read that failed, says in the curve window.</summary>
internal sealed record FanSpeedMessage(string Text, MessageKind Kind);

/// <summary>The curve window's laptop: experimental control over WMI1 or WMI2. Every write goes through the gateway.</summary>
internal interface IFanSpeedSource
{
    /// <summary>A write may start now.</summary>
    bool CanWrite { get; }

    /// <summary>The fans follow the table, as the main window last read it; null when unknown.</summary>
    bool? IsCurveOn { get; }

    /// <summary><see cref="CanWrite"/> or <see cref="IsCurveOn"/> may have changed; raised on the UI thread.</summary>
    event EventHandler? Changed;

    /// <summary>"Back to before M-Tool" ran in the main window: the table there may be another one now. Raised on the UI thread.</summary>
    event EventHandler? Reverted;

    /// <summary>One read, asked for by opening the window, by a write or by the main window changing the curve: never periodic. A null table comes with the reason.</summary>
    Task<(FanSpeedTable? Table, FanSpeedMessage? Problem)> ReadAsync();

    Task<FanSpeedMessage> ApplyAsync(FanSpeeds speeds);

    /// <summary>The speeds from before M-Tool's first curve, and the auto fan mode.</summary>
    Task<FanSpeedMessage> RestoreAsync();
}
