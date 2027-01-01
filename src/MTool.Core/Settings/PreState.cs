using System.Text.Json;
using MTool.Core.Device;
using MTool.Core.Ec;

namespace MTool.Core.Settings;

public sealed record RegisterValue(byte Register, byte Value);

/// <summary>
/// Every writable register as it was before M-Tool's first write. Not the factory
/// state: YAMDCC had already written some of these values.
/// </summary>
public sealed record PreMToolState(
    string FirmwareVersion,
    string FirmwareDate,
    DateTimeOffset CapturedAt,
    IReadOnlyList<RegisterValue> Registers);

public static class PreStateCapture
{
    /// <summary>
    /// Reads every writable register twice and fails if the passes disagree, so a byte mangled by
    /// concurrent EC traffic can never become the permanent backup.
    /// </summary>
    public static PreMToolState Read(IEcRegisters ec, FirmwareInfo firmware, DateTimeOffset now)
    {
        var registers = EcWriteRules.WritableRegisters;
        var first = registers.Select(ec.Read).ToArray();
        var second = registers.Select(ec.Read).ToArray();

        var mismatch = registers.Zip(first, second).FirstOrDefault(t => t.Second != t.Third);
        if (mismatch != default)
        {
            throw new EcAccessException(
                $"Backup not taken: 0x{mismatch.First:X2} differed between two reads (0x{mismatch.Second:X2} / 0x{mismatch.Third:X2}).");
        }

        var values = registers.Zip(first, (register, value) => new RegisterValue(register, value)).ToArray();
        return new PreMToolState(firmware.Version, firmware.Date, now, Array.AsReadOnly(values));
    }
}

/// <summary>
/// Stores the pre-M-Tool snapshot once; an existing file is never overwritten. Only a complete,
/// readable snapshot for the running firmware counts as saved.
/// </summary>
public sealed class PreStateStore
{
    private const string FileName = "pre-mtool-state.json";
    private const string Wmi1FileName = "pre-mtool-state-wmi1.json";
    private const string Wmi1FanFileName = "pre-mtool-state-wmi1-fans.json";
    private const string Wmi1BoostFileName = "pre-mtool-state-wmi1-boost.json";
    private const string Wmi1ChargeFileName = "pre-mtool-state-wmi1-charge.json";
    private const string Wmi2FileName = "pre-mtool-state-wmi2.json";
    public const string Wmi2FanFileName = "pre-mtool-state-wmi2-fans.json";

    private readonly string _directory;
    private readonly string _fileName;
    private readonly IReadOnlyCollection<byte> _required;

    public PreStateStore(string directory)
        : this(directory, FileName, RequiredRegisters)
    {
    }

    private PreStateStore(string directory, string fileName, IReadOnlyCollection<byte> required)
    {
        _directory = directory;
        _fileName = fileName;
        _required = required;
    }

    /// <summary>The store for WMI2 experimental writes: its own file, and the ceiling registers are required.</summary>
    public static PreStateStore ForWmi2(string directory) =>
        new(directory, Wmi2FileName, [.. Wmi2WriteCeiling.Registers]);

    /// <summary>The store for a WMI2 laptop's own fan table, taken before M-Tool's first curve: its own file.</summary>
    public static PreStateStore ForWmi2Fans(string directory) => new(directory, Wmi2FanFileName, FanPreStateCapture.Registers);

    /// <summary>The store for experimental writes on a WMI1 laptop that is not the P65: its own file.</summary>
    public static PreStateStore ForWmi1(string directory) => new(directory, Wmi1FileName, Wmi1PreStateCapture.Registers);

    /// <summary>The same as <see cref="ForWmi2Fans"/>, for a WMI1 laptop that is not the P65.</summary>
    public static PreStateStore ForWmi1Fans(string directory) => new(directory, Wmi1FanFileName, FanPreStateCapture.Registers);

    /// <summary>
    /// The store for one port register of such a laptop (Cooler Boost or the charge limit): a file each, taken right
    /// before M-Tool first changes that one. While there is none, M-Tool never wrote the register.
    /// </summary>
    public static PreStateStore ForWmi1Port(string directory, byte register) => register switch
    {
        Wmi1PortRules.CoolerBoostRegister => new(directory, Wmi1BoostFileName, [register]),
        Wmi1PortRules.ChargeLimitRegister => new(directory, Wmi1ChargeFileName, [register]),
        _ => throw new ArgumentOutOfRangeException(nameof(register), register, "Not a port register."),
    };

    /// <summary>The snapshot file, for messages that name it.</summary>
    public string FilePath => Path.Combine(_directory, _fileName);

    public bool Exists => File.Exists(FilePath);

    /// <summary>The saved snapshot, or null when there is none or it is unreadable/incomplete.</summary>
    public PreMToolState? Load()
    {
        if (!Exists)
        {
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<PreMToolState>(File.ReadAllText(FilePath), JsonDefaults.Options);
            return IsComplete(state) ? state : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool HasValidSnapshot(string firmwareVersion) => Load()?.FirmwareVersion == firmwareVersion;

    /// <returns>True when saved; false when a snapshot file already existed.</returns>
    public bool SaveIfMissing(PreMToolState state)
    {
        Directory.CreateDirectory(_directory);
        var temporary = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state, JsonDefaults.Options));
        try
        {
            // Rename is atomic: the snapshot is either complete or absent, never half-written.
            File.Move(temporary, FilePath, overwrite: false);
            return true;
        }
        catch (IOException) when (Exists)
        {
            File.Delete(temporary);
            return false;
        }
    }

    /// <summary>
    /// Every writable register but the keyboard backlight. Snapshots from 0.14 and older predate it,
    /// and it is never restored: the Fn key sets it too. New snapshots still hold it.
    /// </summary>
    private static readonly byte[] RequiredRegisters =
        [.. EcWriteRules.WritableRegisters.Where(r => r != EcMap.KeyboardBacklight)];

    /// <summary>
    /// Every required register must be present. Extra registers are allowed: snapshots taken by older
    /// versions also hold the down offsets, which are no longer writable.
    /// </summary>
    private bool IsComplete(PreMToolState? state) =>
        state is { FirmwareVersion: not null, FirmwareDate: not null, Registers: not null }
        && state.Registers.All(r => r is not null)
        && state.Registers.Select(r => r.Register).ToHashSet() is var saved
        && saved.Count == state.Registers.Count
        && saved.IsSupersetOf(_required);
}
