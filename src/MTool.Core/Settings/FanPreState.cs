using MTool.Core.Device;
using MTool.Core.Ec;

namespace MTool.Core.Settings;

/// <summary>An experimental laptop's own fan table, thresholds and speeds of both fans, taken right before M-Tool's first curve.</summary>
public static class FanPreStateCapture
{
    public static IReadOnlyList<byte> Registers => ExperimentalFanTable.Registers;

    /// <summary>Reads every register twice more and fails unless both passes agree with the table that was judged.</summary>
    /// <param name="judged">The table the caller read and found usable.</param>
    /// <exception cref="EcAccessException">A register differed, or a read failed.</exception>
    public static PreMToolState Read(IEcRegisters ec, FirmwareInfo firmware, DateTimeOffset now, IReadOnlyDictionary<byte, byte> judged)
    {
        var state = Wmi1PreStateCapture.ReadTwice(ec, Registers, "Fan table", firmware, now);
        return state.Registers.FirstOrDefault(r => judged[r.Register] != r.Value) is { } moved
            ? throw new EcAccessException($"Fan table backup not taken: 0x{moved.Register:X2} changed from 0x{judged[moved.Register]:X2} to 0x{moved.Value:X2}.")
            : state;
    }
}
