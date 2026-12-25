using System.Globalization;
using KuglerLog.Models;

namespace KuglerLog.Services;

/// <summary>
/// Watches the samples of the running recording. They are not shown in the list, so it gets a
/// message when a recording starts, and one for each kind of problem.
/// </summary>
public sealed class TraceMonitor
{
    private static readonly TimeSpan CheckAfter = TimeSpan.FromSeconds(5);

    private TraceSamples? _first; // of this recording
    private uint _next;           // number of the sample that should come next
    private bool _gapReported, _periodChecked;

    public IEnumerable<(string Text, bool IsError)> Check(string name, TraceSamples samples)
    {
        string title = name == "" ? "Trace" : $"Trace „{name}“";
        if (_first is null || samples.Recording != _first.Recording || samples.Number < _next)
        {
            _first = samples;
            _gapReported = _periodChecked = false;
            yield return (string.Create(CultureInfo.GetCultureInfo("de-DE"),
                $"{title} läuft, alle {samples.PeriodMs} ms: {string.Join(", ", samples.Signals.Select(s => s.Name))}"), false);
        }
        else if (samples.Number > _next && !_gapReported)
        {
            _gapReported = true;
            yield return ($"{title} hat Lücken: Die Steuerung konnte nicht alle Werte rechtzeitig senden", true);
        }
        _next = samples.Number + (uint)samples.Count;

        // The user enters the cycle time by hand in the controller program
        var elapsed = samples.First - _first.First;
        if (_periodChecked || elapsed < CheckAfter) yield break;
        _periodChecked = true;
        double real = elapsed.TotalMilliseconds / (samples.Number - _first.Number);
        if (Math.Abs(real / samples.PeriodMs - 1) > 0.05)
            yield return (string.Create(CultureInfo.GetCultureInfo("de-DE"),
                $"{title}: Die Zykluszeit am Baustein passt nicht. Angegeben sind {samples.PeriodMs} ms, gemessen etwa {real:0.##} ms"), true);
    }
}
