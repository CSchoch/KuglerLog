using System.Globalization;
using System.IO;
using System.Text;
using KuglerLog.Models;

namespace KuglerLog.Services;

/// <summary>Writes the points of curves as a table that Excel opens with a double click.</summary>
public static class TraceExportService
{
    /// <summary>
    /// One line for each time at which a value was received. The cell of a signal that did not
    /// receive a value then stays empty.
    /// </summary>
    public static void WriteTable(string path, IReadOnlyList<TraceCurve> curves, long from, long to)
    {
        var german = CultureInfo.GetCultureInfo("de-DE"); // fits the semicolon and the German texts
        using var file = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        file.WriteLine("Zeit;" + string.Join(';', curves.Select(c => Quote(c.Signal.Label))));

        string format = curves.Any(c => c.IsFine) ? "dd.MM.yyyy HH:mm:ss,ffffff" : "dd.MM.yyyy HH:mm:ss,fff";
        int[] next = curves.Select(c => c.IndexAt(from - 1) + 1).ToArray();
        while (true)
        {
            long time = long.MaxValue;
            for (int c = 0; c < next.Length; c++)
                if (next[c] < curves[c].Count) time = Math.Min(time, curves[c].TimeOf(next[c]));
            if (time > to) return;

            file.Write(new DateTime(time).ToString(format, CultureInfo.InvariantCulture));
            for (int c = 0; c < next.Length; c++)
            {
                file.Write(';');
                if (next[c] >= curves[c].Count || curves[c].TimeOf(next[c]) != time) continue;
                double value = curves[c].ValueOf(next[c]++);
                if (double.IsNaN(value)) continue;
                file.Write(curves[c].Signal.IsBit ? (value != 0 ? "1" : "0") : value.ToString(curves[c].Signal.IsSampled ? "G7" : "G15", german));
            }
            file.WriteLine();
        }
    }

    private static string Quote(string s) => s.AsSpan().ContainsAny(';', '"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
}
