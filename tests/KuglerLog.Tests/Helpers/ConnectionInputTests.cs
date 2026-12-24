using KuglerLog.Helpers;
using Xunit;

namespace KuglerLog.Tests.Helpers;

public class ConnectionInputTests
{
    [Theory]
    [InlineData("192.168.0.1", true)]
    [InlineData(" 10.0.0.5 ", true)]
    [InlineData("plc-linie1", true)]
    [InlineData("plc.example.com", true)]
    [InlineData("", false)]
    [InlineData("192.168.0", false)]
    [InlineData("192.168.0.300", false)]
    [InlineData("192.168.0.1.", false)]
    [InlineData("a b", false)]
    public void Address_is_an_ip_address_or_a_host_name(string text, bool valid) =>
        Assert.Equal(valid ? "" : "Die IP-Adresse ist ungültig. Beispiel: 192.168.0.1", ConnectionInput.CheckAddress(text));

    [Theory]
    [InlineData("1", true)]
    [InlineData(" 65535 ", true)]
    [InlineData("0", false)]
    [InlineData("65536", false)]
    [InlineData("-5", false)]
    [InlineData("5000x", false)]
    [InlineData("", false)]
    public void Port_is_a_number_up_to_65535(string text, bool valid) =>
        Assert.Equal(valid ? "" : "Der Port muss eine Zahl von 1 bis 65535 sein.", ConnectionInput.CheckPort(text));
}
