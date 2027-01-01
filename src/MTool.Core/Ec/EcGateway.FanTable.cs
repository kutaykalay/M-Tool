using MTool.Core.Profiles;

namespace MTool.Core.Ec;

/// <summary>What the curve window of experimental control shows.</summary>
/// <param name="Gpu">Null on a single-fan laptop.</param>
/// <param name="IsEditable">False for a table M-Tool could not put back (<see cref="ExperimentalFanTable.IsUsable"/>): a new curve would be refused.</param>
/// <param name="IsOn">The fans follow this table; otherwise the laptop runs them itself.</param>
/// <param name="CanRestore">M-Tool saved the laptop's own table before its first curve, so there is something to go back to.</param>
public sealed record FanSpeedTable(FanCurve Cpu, FanCurve? Gpu, bool IsEditable, bool IsOn, bool CanRestore);

public sealed partial class EcGateway
{
    private const byte FanTableOnBit = 0x80;

    /// <summary>Reads both fan tables and the fan mode of an experimental laptop, once; writes nothing and takes no snapshot.</summary>
    /// <exception cref="InvalidOperationException">The P65's gateway: its curves are profiles.</exception>
    /// <exception cref="EcAccessException">The laptop could not be read.</exception>
    public Task<FanSpeedTable> ReadFanTableAsync(CancellationToken cancellationToken = default)
    {
        var (singleFan, modeRegister, saved) = (_wmi1, _wmi2) switch
        {
            ({ } wmi1, _) => (wmi1.SingleFan, Wmi1WriteCeiling.FanModeRegister, wmi1.FanPreState),
            (_, { } wmi2) => (wmi2.List.IsSingleFan(wmi2.Firmware), Wmi2WriteCeiling.FanModeRegister, wmi2.FanPreState),
            _ => throw new InvalidOperationException("Only an experimental gateway has a fan table to read."),
        };
        return _worker.RunRetryingAsync(
            ec =>
            {
                var table = ExperimentalFanTable.Registers.ToDictionary(r => r, ec.Read);
                var (cpu, gpu) = ExperimentalFanTable.Curves(table, singleFan);
                return new FanSpeedTable(
                    cpu, gpu, ExperimentalFanTable.IsUsable(table, singleFan), IsOn: (ec.Read(modeRegister) & FanTableOnBit) != 0, CanRestore: saved.Exists);
            },
            _retry, message => SafeLog(log => log.Warn(message)), cancellationToken);
    }
}
