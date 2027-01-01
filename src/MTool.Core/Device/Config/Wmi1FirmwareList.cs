using System.Collections.Frozen;
using System.Text.Json;
using MTool.Core.Ec;

namespace MTool.Core.Device.Config;

/// <summary>The WMI1 laptops of one msi-ec config: their firmware families and the mode bytes they use.</summary>
/// <param name="Id">msi-ec's name for the config, for the log.</param>
/// <param name="Families">10-character firmware families.</param>
/// <param name="Performance">Only modes and bytes <see cref="Wmi1WriteCeiling"/> has.</param>
/// <param name="FanModes">Auto always; silent where the laptop has it; advanced only to name what is read.</param>
/// <param name="ChargeLimit">False on the oldest group, which has none.</param>
public sealed record Wmi1Group(
    string Id,
    IReadOnlyList<string> Families,
    IReadOnlyDictionary<PerformanceMode, byte> Performance,
    IReadOnlyDictionary<FanMode, byte> FanModes,
    bool ChargeLimit);

/// <summary>
/// The WMI1 laptops with experimental control (CLAUDE.md, "Deneysel yazma"; plan asama17), from
/// <c>tools/msiec-import</c>. The registers and the write ceiling live in code (<see cref="Wmi1WriteCeiling"/>);
/// nothing here widens them, and the P65 has its own record. Use <see cref="Load"/>: a list that has not passed
/// <see cref="Validate"/> must not be used.
/// </summary>
/// <param name="Confirmed">Family → the report in which an owner said the controls work: no longer called experimental. Changes no write rule.</param>
public sealed record Wmi1FirmwareList(
    int SchemaVersion,
    IReadOnlyList<string> Sources,
    IReadOnlyList<Wmi1Group> Groups,
    IReadOnlyDictionary<string, string> Confirmed)
{
    public const int SupportedSchemaVersion = 1;

    /// <summary>Family → where it was seen: laptops with one fan, whose second fan table M-Tool never writes. Added by hand.</summary>
    public IReadOnlyDictionary<string, string> SingleFan { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The embedded <c>Devices/msi-wmi1-firmware.json</c>; outside <see cref="DeviceConfigLoader.ResourcePrefix"/> on purpose.</summary>
    public const string ResourceName = "MTool.Wmi1Firmware.json";

    /// <summary>The list built into M-Tool; null (logged) when it cannot be loaded: then no WMI1 laptop but the P65 can be written.</summary>
    public static Wmi1FirmwareList? LoadEmbedded(IReadOnlyList<DeviceConfig> catalog, IAppLog log) => TryLoad(() =>
    {
        using var stream = typeof(Wmi1FirmwareList).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException($"The embedded resource {ResourceName} is missing.");
        using var reader = new StreamReader(stream);
        return Load(reader.ReadToEnd(), catalog);
    }, log);

    internal static Wmi1FirmwareList? TryLoad(Func<Wmi1FirmwareList> load, IAppLog log)
    {
        try
        {
            return load();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Error("WMI1 firmware list could not be loaded; it is ignored (no experimental control).", ex);
            return null;
        }
    }

    /// <param name="catalog">The loaded device records: the list may not claim a write-verified one's firmware.</param>
    /// <exception cref="JsonException">The text is not a single, complete list.</exception>
    /// <exception cref="InvalidDataException">The list breaks a rule; the message names every problem.</exception>
    public static Wmi1FirmwareList Load(string json, IReadOnlyList<DeviceConfig> catalog)
    {
        var list = Parse(json);
        var errors = Validate(list, catalog);
        return errors.Count == 0 ? list : throw new InvalidDataException($"WMI1 firmware list invalid: {string.Join(" ", errors)}");
    }

    /// <exception cref="JsonException">The text is not a single, complete list.</exception>
    internal static Wmi1FirmwareList Parse(string json) =>
        JsonSerializer.Deserialize<Wmi1FirmwareList>(json, DeviceConfigLoader.Options) ?? throw new JsonException("The list is empty (null).");

    /// <summary>The group of a complete firmware string; null when its family is not listed, or for the write-verified firmware.</summary>
    public Wmi1Group? GroupOf(FirmwareInfo? firmware) =>
        Wmi2FirmwareList.IsFirmwareVersion(firmware?.Version)
        && !DeviceConfigValidator.WriteVerifiedFirmware.Contains(firmware!.Version)
        && Wmi2FirmwareList.FamilyOf(firmware.Version) is { } family
            ? Groups.FirstOrDefault(g => g.Families.Contains(family, StringComparer.Ordinal))
            : null;

    /// <summary>An owner of this family reported that the controls work.</summary>
    public bool IsConfirmed(FirmwareInfo? firmware) =>
        GroupOf(firmware) is not null && Confirmed.ContainsKey(Wmi2FirmwareList.FamilyOf(firmware!.Version)!);

    /// <summary>A source says this laptop has one fan.</summary>
    public bool IsSingleFan(FirmwareInfo? firmware) =>
        GroupOf(firmware) is not null && SingleFan.ContainsKey(Wmi2FirmwareList.FamilyOf(firmware!.Version)!);

    /// <summary>Returns the problems (English, for the log); empty when the list is valid.</summary>
    public static IReadOnlyList<string> Validate(Wmi1FirmwareList list, IReadOnlyList<DeviceConfig> catalog)
    {
        if (HasNullParts(list))
        {
            return ["The list has an empty (null) item."];
        }

        var errors = new List<string>();
        if (list.SchemaVersion != SupportedSchemaVersion)
        {
            errors.Add($"schemaVersion {list.SchemaVersion} is not supported (expected {SupportedSchemaVersion}).");
        }

        if (list.Sources.Count == 0 || list.Sources.Any(string.IsNullOrWhiteSpace))
        {
            errors.Add("sources must name where the list came from.");
        }

        if (list.Groups.Count == 0)
        {
            errors.Add("groups cannot be empty.");
        }

        foreach (var group in list.Groups)
        {
            CheckGroup(group, errors);
        }

        CheckFamilies(list, catalog, errors);
        return errors.AsReadOnly();
    }

    private static bool HasNullParts(Wmi1FirmwareList l) =>
        l.Sources is null || l.Sources.Any(s => s is null)
        || l.Confirmed is null || l.Confirmed.Values.Any(s => s is null)
        || l.SingleFan is null || l.SingleFan.Values.Any(s => s is null)
        || l.Groups is null || l.Groups.Any(g =>
            g is null || g.Id is null || g.Families is null || g.Families.Any(f => f is null) || g.Performance is null || g.FanModes is null);

    private static void CheckGroup(Wmi1Group group, List<string> errors)
    {
        var shown = ConfigText.Show(group.Id);
        if (string.IsNullOrWhiteSpace(group.Id))
        {
            errors.Add("a group has no id.");
        }

        if (group.Families.Count == 0)
        {
            errors.Add($"group \"{shown}\" has no family.");
        }

        if (!group.Performance.ContainsKey(PerformanceMode.Balanced))
        {
            errors.Add($"group \"{shown}\" has no balanced mode."); // the way back from a byte no software had set
        }

        if (!group.FanModes.ContainsKey(FanMode.Auto))
        {
            errors.Add($"group \"{shown}\" has no auto fan mode.");
        }

        foreach (var (mode, value) in group.Performance.Where(m => !Wmi1WriteCeiling.IsPerformanceByte(m.Key, m.Value)))
        {
            errors.Add($"group \"{shown}\" performance {mode}: 0x{value:X2} is not the byte the code allows.");
        }

        foreach (var (mode, value) in group.FanModes.Where(m => !IsKnownFanMode(m.Key, m.Value)))
        {
            errors.Add($"group \"{shown}\" fan mode {mode}: 0x{value:X2} is not a byte the code allows.");
        }
    }

    private static bool IsKnownFanMode(FanMode mode, byte value) =>
        Wmi1WriteCeiling.IsFanModeByte(mode, value) || (mode == FanMode.Advanced && (value is 0x8D or 0x8C));

    private static void CheckFamilies(Wmi1FirmwareList list, IReadOnlyList<DeviceConfig> catalog, List<string> errors)
    {
        var families = list.Groups.SelectMany(g => g.Families).ToList();
        foreach (var family in families)
        {
            Wmi2FirmwareList.CheckFamily("families", family, errors);
        }

        errors.AddRange(Wmi2FirmwareList.Duplicates(families).Select(f => $"family \"{ConfigText.Show(f)}\" is listed twice."));

        // The P65's family stays with its own record, also when that record did not load.
        var verified = catalog.Where(c => c.Status == DeviceStatus.WriteVerified).SelectMany(c => c.Firmware.Families)
            .Concat(DeviceConfigValidator.WriteVerifiedFirmware.Select(Wmi2FirmwareList.FamilyOf).OfType<string>())
            .ToHashSet(StringComparer.Ordinal);
        errors.AddRange(families.Where(verified.Contains).Select(f => $"family \"{ConfigText.Show(f)}\" belongs to a write-verified record."));

        Wmi2FirmwareList.CheckNotes("confirmed", list.Confirmed, errors);
        errors.AddRange(list.Confirmed.Keys.Where(f => !families.Contains(f, StringComparer.Ordinal))
            .Select(f => $"confirmed \"{ConfigText.Show(f)}\" is not in the families."));

        Wmi2FirmwareList.CheckNotes("singleFan", list.SingleFan, errors);
        errors.AddRange(list.SingleFan.Keys.Where(f => !families.Contains(f, StringComparer.Ordinal))
            .Select(f => $"singleFan \"{ConfigText.Show(f)}\" is not in the families."));
    }
}
