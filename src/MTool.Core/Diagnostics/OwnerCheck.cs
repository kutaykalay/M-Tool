using MTool.Core.Device;
using MTool.Core.Ec;

namespace MTool.Core.Diagnostics;

/// <summary>Does HWiNFO or MSI Center show about the same values as the report?</summary>
public enum OwnerSensorsAnswer
{
    Matches,
    Differs,
    NotChecked,
}

/// <summary>The performance mode the owner says is on now. MSI's names differ by model, hence Other.</summary>
public enum OwnerModeAnswer
{
    Extreme,
    Balanced,
    Silent,
    SuperBattery,
    Other,
    Unknown,
}

/// <summary>
/// The owner's own answers in the "Send EC data" preview (plan asama16 16c), sent as schema 3's <c>ownerCheck</c>.
/// A question not answered is null and sends nothing. Fixed words only: there is no free text.
/// </summary>
public sealed record OwnerCheck(OwnerSensorsAnswer? Sensors = null, OwnerModeAnswer? PerformanceMode = null)
{
    public bool IsEmpty => Sensors is null && PerformanceMode is null;
}

/// <summary>
/// The values the report read that an owner can compare with HWiNFO or MSI Center: the temperatures, and on WMI2 the
/// fan RPM when the tach bytes read clearly. A WMI1 report has no RPM: the tach layout is known only on the P65.
/// </summary>
public sealed record ReportSensors(int? CpuTempC, int? GpuTempC, int? CpuRpm, int? GpuRpm)
{
    /// <summary>Where family A (WMI1) keeps the temperatures; the report reads them through the P65's map.</summary>
    private const byte Wmi1CpuTemperature = 0x68;
    private const byte Wmi1GpuTemperature = 0x80;

    /// <summary>Null when the report read no temperature at all, so there is nothing to compare.</summary>
    public static ReportSensors? From(DeviceReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var sensors = input.Ec.Value is { } ec ? FromEc(ec) : input.Wmi2?.Value is { } wmi2 ? FromWmi2(wmi2) : null;
        return sensors is { CpuTempC: null, GpuTempC: null } ? null : sensors;
    }

    private static ReportSensors FromEc(EcReadout ec)
    {
        var values = ec.Fields.Readouts
            .Where(f => f.Value is not null)
            .GroupBy(f => f.Register)
            .ToDictionary(g => g.Key, g => g.First().Value!.Value);
        return new ReportSensors(Temperature(values, Wmi1CpuTemperature), Temperature(values, Wmi1GpuTemperature), null, null);
    }

    /// <summary>Only when every pinned sensor register answered: a partial set is not decoded.</summary>
    private static ReportSensors? FromWmi2(Wmi2Readout readout)
    {
        var values = readout.DataValues();
        if (!Wmi2Family.SensorRegisters.All(values.ContainsKey))
        {
            return null;
        }

        return new ReportSensors(
            Temperature(values, Wmi2Family.CpuTemperature),
            Temperature(values, Wmi2Family.GpuTemperature),
            Wmi2Rpm.Resolve(values[Wmi2Family.CpuTach], values[Wmi2Family.CpuTach + 1]),
            Wmi2Rpm.Resolve(values[Wmi2Family.GpuTach], values[Wmi2Family.GpuTach + 1]));
    }

    /// <summary>The same plausibility rule as the live window: 0 (a sleeping GPU) and nonsense are no value.</summary>
    private static int? Temperature(IReadOnlyDictionary<byte, byte> values, byte register) =>
        values.ContainsKey(register) ? SensorRead.Temperature(new Values(values), register) : null;

    private sealed class Values(IReadOnlyDictionary<byte, byte> values) : IEcRegisters
    {
        public byte Read(byte register) => values[register];

        public IReadOnlyList<byte> ReadBlock(byte startRegister, int count) =>
            [.. Enumerable.Range(startRegister, count).Select(r => values[(byte)r])];
    }
}
