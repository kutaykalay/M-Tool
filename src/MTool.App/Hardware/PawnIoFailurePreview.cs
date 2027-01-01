#if DEBUG
using MTool.Core.Ec;

namespace MTool.App.Hardware;

/// <summary>
/// Debug builds only: with MTOOL_PAWNIO_FAIL=1 a session acts as if PawnIO were installed but did not open, so what the
/// user sees then can be checked on a laptop where it works. The driver is never opened; nothing else changes. Release
/// builds have no such type.
/// </summary>
internal static class PawnIoFailurePreview
{
    public const string Variable = "MTOOL_PAWNIO_FAIL";

    public static bool IsOn => Parse(Environment.GetEnvironmentVariable(Variable));

    public static bool Parse(string? value) => value?.Trim() == "1";

    /// <exception cref="EcAccessException">The preview is on.</exception>
    public static void ThrowIf(bool previewOn)
    {
        if (previewOn)
        {
            throw new EcAccessException($"{Variable}: PawnIO is not opened (Debug preview).");
        }
    }
}
#endif
