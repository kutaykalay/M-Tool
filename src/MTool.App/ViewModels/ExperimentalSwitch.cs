using System.IO;
using MTool.Core.Settings;

namespace MTool.App.ViewModels;

/// <summary>Where the user's "only read" for experimental control in the WMI2 window is kept: <c>settings.json</c> in the app.</summary>
internal interface IExperimentalSwitch
{
    /// <summary>As last loaded or saved; false (control is on) until the user turns it off.</summary>
    bool ReadOnly { get; }

    /// <summary>Saves the choice; <see cref="ReadOnly"/> changes only when it was saved.</summary>
    /// <exception cref="IOException">The file could not be written, or this session may not save over it.</exception>
    /// <exception cref="UnauthorizedAccessException">The file or folder may not be written.</exception>
    void Save(bool readOnly);
}

/// <summary>
/// The choice in <c>settings.json</c>, for the WMI2 window: the rest of the settings are saved as they were loaded
/// (sanitized), this alone changes. Only for that window: a WMI2 laptop never opens the main window in the same run,
/// so no other saver (ProfileService) holds a copy that this one could overwrite.
/// </summary>
internal sealed class SettingsExperimentalSwitch(SettingsStore store, AppSettings loaded) : IExperimentalSwitch
{
    private AppSettings _settings = loaded;

    public bool ReadOnly => _settings.ExperimentalReadOnly;

    public void Save(bool readOnly)
    {
        var changed = _settings with { ExperimentalReadOnly = readOnly };
        store.Save(changed);
        _settings = changed;
    }
}
