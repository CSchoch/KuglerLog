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

        int[] next = curves.Select(c => TraceCurve.FirstAtOrAfter(c.Times, from)).ToArray();
        while (true)
        {
            long time = long.MaxValue;
            for (int c = 0; c < next.Length; c++)
                if (next[c] < curves[c].Times.Length) time = Math.Min(time, curves[c].Times[next[c]]);
            if (time > to) return;

            file.Write(new DateTime(time).ToString("dd.MM.yyyy HH:mm:ss,fff", CultureInfo.InvariantCulture));
            for (int c = 0; c < next.Length; c++)
            {
                file.Write(';');
                if (next[c] >= curves[c].Times.Length || curves[c].Times[next[c]] != time) continue;
                double value = curves[c].Values[next[c]++];
                file.Write(curves[c].Signal.IsBit ? (value != 0 ? "1" : "0") : value.ToString("G15", german));
            }
            file.WriteLine();
        }
    }

    private static string Quote(string s) => s.AsSpan().ContainsAny(';', '"') ? $"\"{s.Replace("\"", "\"\"")}\"" : s;
}
