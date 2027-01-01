namespace MTool.Core.Ec;

/// <summary>How a write to the EC read back, the best first.</summary>
public enum EcReadBack
{
    /// <summary>Read back as written.</summary>
    Ok,

    /// <summary>
    /// Read back as another value after every attempt, or the register moved to a byte the rules refuse between
    /// attempts (MSI Center or the EC may have set it back).
    /// </summary>
    Differs,

    /// <summary>The write call or the read after it failed, or M-Tool undid a port write because another register moved.</summary>
    Failed,
}

public sealed record TracedWrite(RegisterWrite Write, EcReadBack ReadBack);

/// <summary>What one experimental change wrote, for the session's record (<c>ExperimentalWriteJournal</c>). The way back after a failure is not in it.</summary>
/// <param name="Before">What the laptop held right before: at least every register of <paramref name="Writes"/>, and all speeds when one is written.</param>
/// <param name="Plan">Everything the change wanted, also what was not reached.</param>
/// <param name="Writes">In the order written, the write-path test first; never empty.</param>
public sealed record EcWriteTrace(IReadOnlyDictionary<byte, byte> Before, IReadOnlyList<RegisterWrite> Plan, IReadOnlyList<TracedWrite> Writes);

/// <summary>Collects an <see cref="EcWriteTrace"/> while a change runs, inside one worker operation.</summary>
internal sealed class EcWriteTracer(IReadOnlyDictionary<byte, byte> before, IReadOnlyList<RegisterWrite> plan)
{
    private readonly List<TracedWrite> _writes = [];

    /// <summary>How <paramref name="write"/> went; a later word on the same write replaces the earlier one.</summary>
    public void Mark(RegisterWrite write, EcReadBack readBack)
    {
        var index = _writes.FindLastIndex(w => w.Write == write);
        var traced = new TracedWrite(write, readBack);
        if (index >= 0)
        {
            _writes[index] = traced;
        }
        else
        {
            _writes.Add(traced);
        }
    }

    /// <summary>
    /// A register of the plan was lost after its turn. One the change never wrote, because it already held its byte, is no
    /// write of its own, also when the write-path test wrote that same byte: the last write takes it, as failed, because
    /// the change is undone for it.
    /// </summary>
    public void Lose(RegisterWrite planned, EcReadBack readBack)
    {
        var changes = !before.TryGetValue(planned.Register, out var held) || held != planned.Value;
        if (changes && _writes.Exists(w => w.Write == planned))
        {
            Mark(planned, readBack);
        }
        else if (_writes.Count > 0)
        {
            _writes[^1] = _writes[^1] with { ReadBack = EcReadBack.Failed };
        }
    }

    public bool IsEmpty => _writes.Count == 0;

    public EcWriteTrace Result() => new(before, plan, _writes.ToList().AsReadOnly());
}
