using MTool.App.Resources;
using MTool.Core.Ec;

namespace MTool.App.Hardware;

/// <summary>Why a session that wanted the raw port opened without it.</summary>
internal enum PortFallback
{
    None,
    UnverifiedFirmware,
    PawnIoMissing,

    /// <summary>PawnIO is installed but did not open.</summary>
    PawnIoFailed,
}

/// <summary>Whether a session opens the raw port, decided from the backend asked for, the firmware and PawnIO.</summary>
internal readonly record struct PortChoice(bool UsePort, PortFallback Fallback)
{
    /// <param name="portAllowed">The firmware is one a record was verified for writes on.</param>
    /// <param name="pawnIoInstalled">Asked only when the port is allowed and wanted.</param>
    /// <param name="experimental">
    /// A listed WMI1 laptop: only the window (<see cref="EcBackends.PreferHybrid"/>) may have the port there. The command line never does.
    /// </param>
    /// <exception cref="PawnIoMissingException"><see cref="EcBackends.Hybrid"/> and PawnIO is not installed.</exception>
    public static PortChoice For(EcBackends backend, bool portAllowed, Func<bool> pawnIoInstalled, bool experimental = false)
    {
        if (backend == EcBackends.WmiOnly)
        {
            return new(UsePort: false, PortFallback.None);
        }

        if (!portAllowed && !(experimental && backend == EcBackends.PreferHybrid))
        {
            return new(UsePort: false, PortFallback.UnverifiedFirmware);
        }

        if (pawnIoInstalled())
        {
            return new(UsePort: true, PortFallback.None);
        }

        return backend == EcBackends.PreferHybrid
            ? new(UsePort: false, PortFallback.PawnIoMissing)
            : throw new PawnIoMissingException();
    }

    /// <summary>The driver is installed but did not open: the session goes on with WMI only.</summary>
    public static PortChoice DriverFailed { get; } = new(UsePort: false, PortFallback.PawnIoFailed);

    /// <summary>
    /// Opens the driver of a session that uses the port. For the window (<see cref="EcBackends.PreferHybrid"/>) one that
    /// does not open only closes the port, as a missing one does; the command line stops.
    /// </summary>
    /// <param name="failed">Told why, for the log, when the session goes on without the port.</param>
    /// <exception cref="EcAccessException">The driver did not open and <paramref name="backend"/> needs it.</exception>
    public (TPorts? Ports, PortChoice Choice) Open<TPorts>(Func<TPorts> open, EcBackends backend, Action<EcAccessException> failed)
        where TPorts : class
    {
        if (!UsePort)
        {
            return (null, this);
        }

        try
        {
            return (open(), this);
        }
        catch (EcAccessException ex) when (backend == EcBackends.PreferHybrid)
        {
            failed(ex);
            return (null, DriverFailed);
        }
    }

    /// <summary>For the window: what the user should know about how the session opened.</summary>
    public IReadOnlyList<string> Warnings(bool firmwareRead, EcBackends backend)
    {
        List<string> warnings = [];
        if (!firmwareRead && backend != EcBackends.WmiOnly)
        {
            warnings.Add(Strings.Session_FirmwareUnread);
        }

        if (Fallback == PortFallback.PawnIoMissing)
        {
            warnings.Add(string.Format(Strings.Session_PawnIoMissing, PawnIoInstallation.InstallCommand));
        }

        if (Fallback == PortFallback.PawnIoFailed)
        {
            warnings.Add(Strings.Session_PawnIoFailed);
        }

        return warnings;
    }

    /// <summary>Ends the log line that names the session's backend.</summary>
    public string LogSuffix => Fallback switch
    {
        PortFallback.UnverifiedFirmware => " (unverified firmware: port closed)",
        PortFallback.PawnIoMissing => " (PawnIO not installed: port closed)",
        PortFallback.PawnIoFailed => " (PawnIO did not open: port closed)",
        _ => "",
    };
}
