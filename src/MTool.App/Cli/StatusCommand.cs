using System.Text.Json;
using System.Text.Json.Serialization;
using MTool.Core.Device;
using MTool.Core.Device.Config;
using MTool.Core.Ec;

namespace MTool.App.Cli;

/// <summary>
/// <c>--status --json</c>: one reading as JSON on standard output, for scripts. Read-only and WMI only: PawnIO is never
/// opened, because a script may ask often and the raw port races Windows' own EC driver. So Cooler Boost and the charge
/// limit, which only the port reaches, are not in it. Nothing is saved to a file.
/// </summary>
internal static class StatusCommand
{
    /// <summary>Goes up when a field changes its meaning or goes away, not when one is added.</summary>
    internal const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static bool IsRequested(string[] args) => args is ["--status", "--json"];

    /// <param name="match">Finds (and logs) the record the firmware matches.</param>
    public static string Format(P65Device device, Func<FirmwareInfo?, DeviceMatch> match, IEcRegisters ec, DeviceLayout layout, string appVersion, DateTimeOffset at)
    {
        var firmware = device.ReadFirmware();
        var sensors = device.ReadSensors();
        var performance = ec.Read(layout.PerformanceMode);
        var fanMode = ec.Read(layout.FanMode);
        var found = match(firmware);
        return JsonSerializer.Serialize(
            new StatusReport(
                SchemaVersion,
                appVersion,
                at,
                new StatusFirmware(firmware.Version, firmware.Date, found.Kind, found.RecordId),
                new StatusFan(sensors.CpuTempC, sensors.CpuFanPercent, sensors.CpuRpm),
                new StatusFan(sensors.GpuTempC, sensors.GpuFanPercent, sensors.GpuRpm),
                new StatusMode<PerformanceMode>(layout.DecodePerformance(performance), Hex(performance)),
                new StatusMode<FanMode>(layout.DecodeFanMode(fanMode), Hex(fanMode))),
            Options);
    }

    private static string Hex(byte value) => $"0x{value:X2}";

    private sealed record StatusReport(
        int SchemaVersion, string AppVersion, DateTimeOffset Time, StatusFirmware Firmware, StatusFan Cpu, StatusFan Gpu,
        StatusMode<PerformanceMode> PerformanceMode, StatusMode<FanMode> FanMode);

    private sealed record StatusFirmware(string Version, string Date, MatchKind Match, string? RecordId);

    /// <param name="TemperatureC">Null when the EC gave no plausible temperature.</param>
    /// <param name="FanTargetPercent">What the curve asks for, not what the fan does.</param>
    private sealed record StatusFan(int? TemperatureC, int FanTargetPercent, int FanRpm);

    /// <param name="Mode">Null when the byte is none the record lists.</param>
    private sealed record StatusMode<T>(T? Mode, string Raw) where T : struct, Enum;
}
