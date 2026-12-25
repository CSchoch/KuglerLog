using System.IO;
using System.Xml;
using KuglerLog.Helpers;
using Xunit;

namespace KuglerLog.Tests.Helpers;

public class FileErrorTextTests
{
    public static TheoryData<Exception, string> Errors => new()
    {
        { new XmlException("bad", null, 7, 1), "Kein gültiges XML (Zeile 7)" },
        { new FileNotFoundException(), "Datei oder Ordner nicht gefunden" },
        { new DirectoryNotFoundException(), "Datei oder Ordner nicht gefunden" },
        { new DriveNotFoundException(), "Laufwerk nicht gefunden" },
        { new UnauthorizedAccessException(), "Zugriff verweigert" },
        { Windows(19), "Datenträger ist schreibgeschützt" },
        { Windows(21), "Laufwerk ist nicht bereit" },
        { Windows(32), "Datei wird von einem anderen Programm verwendet" },
        { Windows(33), "Datei wird von einem anderen Programm verwendet" },
        { Windows(39), "Datenträger ist voll" },
        { Windows(112), "Datenträger ist voll" },
        { Windows(1), "error 1" },
        { new FormatException("anything else"), "anything else" }
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void Errors_have_german_texts(Exception error, string expected) =>
        Assert.Equal(expected, FileErrorText.Describe(error));

    [Theory]
    [InlineData(32, true)]
    [InlineData(33, true)]
    [InlineData(112, false)]
    public void Recognizes_a_file_that_is_in_use(int code, bool expected) =>
        Assert.Equal(expected, FileErrorText.IsInUse(Windows(code)));

    private static IOException Windows(int code) => new($"error {code}", unchecked((int)0x80070000) | code);
}
