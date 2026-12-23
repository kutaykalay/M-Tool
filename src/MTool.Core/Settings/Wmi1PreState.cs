using MTool.Core.Device;
using MTool.Core.Ec;

namespace MTool.Core.Settings;

public static class Wmi1PreStateCapture
{
    /// <summary>
    /// The mode registers and both whole fan tables. The tables are not written yet (plan asama17, 17b); they are
    /// kept from the first write on, so the laptop's own curve is never lost.
    /// </summary>
    public static IReadOnlyList<byte> Registers { get; } =
        Array.AsReadOnly([.. EcMap.FanTableRegisters.Concat(Wmi1WriteCeiling.Registers).Order()]);

    /// <summary>Reads every register twice and fails if the passes disagree, so a mangled byte can never become the permanent backup.</summary>
    /// <exception cref="EcAccessException">A register differed between the passes, or a read failed.</exception>
    public static PreMToolState Read(IEcRegisters ec, FirmwareInfo firmware, DateTimeOffset now)
    {
        var first = Registers.Select(ec.Read).ToArray();
        var second = Registers.Select(ec.Read).ToArray();
        for (var i = 0; i < first.Length; i++)
        {
            if (first[i] != second[i])
            {
                throw new EcAccessException($"WMI1 backup not taken: 0x{Registers[i]:X2} differed between two reads (0x{first[i]:X2} / 0x{second[i]:X2}).");
            }
        }

        return new PreMToolState(firmware.Version, firmware.Date, now, Array.AsReadOnly([.. Registers.Zip(first, (r, v) => new RegisterValue(r, v))]));
    }
}
