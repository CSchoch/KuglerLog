namespace PLCScribe.Models;

/// <summary>One signal of a trace.</summary>
public sealed record TraceSignalInfo(string Name, string Unit, bool IsBit);

/// <summary>
/// A group of samples that a controller took in a fixed cycle (block AddDebugTrace or Add_Debug_Trace).
/// </summary>
/// <param name="First">Time of the first sample.</param>
/// <param name="Recording">Number of the recording; the controller counts it up at each start.</param>
/// <param name="Number">Number of the first sample within the recording.</param>
/// <param name="PeriodMs">Time between two samples.</param>
/// <param name="Values">Sample by sample, one value for each signal.</param>
public sealed record TraceSamples(DateTime First, uint Recording, uint Number, double PeriodMs,
                                  IReadOnlyList<TraceSignalInfo> Signals, float[] Values)
{
    /// <summary>Time of the PC when the group arrived.</summary>
    public DateTime Arrived { get; init; }

    /// <summary>Number of samples.</summary>
    public int Count => Values.Length / Signals.Count;
}
