using System.IO;

namespace KuglerLog.Tests.Support;

/// <summary>Empty folder that is deleted after the test.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("KuglerLogTest").FullName;

    /// <summary>Full path of a file in the folder; written if a content is given.</summary>
    public string File(string name, string? content = null)
    {
        string path = System.IO.Path.Combine(Path, name);
        if (content is not null) System.IO.File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); }
        catch (IOException) { /* still open in a failed test */ }
    }
}
