using System.IO;

namespace MTool.App;

internal static class AppPaths
{
    public static string Root { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "M-Tool");

    /// <summary><see cref="Root"/> as it is shown to the user, without the profile folder.</summary>
    private static readonly string RootShown = Path.Combine("%AppData%", "M-Tool");

    public static string Logs { get; } = Path.Combine(Root, "logs");

    public static string Dumps { get; } = Path.Combine(Root, "dumps");

    public static string Reports { get; } = Path.Combine(Root, "reports");

    /// <summary>
    /// <see cref="Reports"/> as it is shown to the user: the profile folder holds the user name, which
    /// is kept out of balloons and status messages (the log has the full path).
    /// </summary>
    public static string ReportsShown { get; } = Path.Combine(RootShown, "reports");

    /// <summary>
    /// <paramref name="path"/> as it is shown to the user: under <see cref="Root"/> through %AppData%, so the
    /// user can still find the file; anywhere else by its name only. The log keeps the full path.
    /// </summary>
    public static string Shown(string path)
    {
        var relative = Path.GetRelativePath(Root, path);
        var outside = Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        if (outside)
        {
            return Path.GetFileName(path);
        }

        return relative == "." ? RootShown : Path.Combine(RootShown, relative);
    }
}
