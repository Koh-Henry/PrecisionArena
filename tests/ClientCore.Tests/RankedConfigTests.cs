using System;
using System.IO;
using System.Text;
using Xunit;

namespace PrecisionArena.ClientCore.Tests;

public class RankedConfigTests
{
    private const string Pin = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void Executable_location_beats_working_directory()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var exeDir = root.CreateSubdirectory("game").FullName;
            var editorDir = root.CreateSubdirectory("dev-certificate").FullName;
            var packaged = Path.Combine(exeDir, "ranked_server.json");
            var editor = Path.Combine(editorDir, "ranked_server.json");
            File.WriteAllText(Path.Combine(root.FullName, "ranked_server.json"), Json(buildId: "decoy"));
            File.WriteAllText(packaged, Json(buildId: "packaged").PadRight(4096));
            File.WriteAllText(editor, Json(buildId: "dev"));

            Assert.Equal("packaged", RankedConfig.Read(exeDir, null).BuildId);
            Assert.Equal("dev", RankedConfig.Read(exeDir, editorDir).BuildId);

            File.WriteAllText(editor, "{}");
            Assert.Throws<InvalidDataException>(() => RankedConfig.Read(exeDir, editorDir));
            File.WriteAllText(packaged, Json().PadRight(4097));
            Assert.Throws<InvalidDataException>(() => RankedConfig.Read(exeDir, null));
            File.Delete(packaged);
            Assert.Throws<FileNotFoundException>(() => RankedConfig.Read(exeDir, null));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Strict_four_field_endpoint()
    {
        var id = new string('a', 62) + " ~";
        var json = Json(host: "Ranked-1.example.org", port: "65535", buildId: id).PadRight(4096);
        var config = RankedConfig.Parse(Encoding.UTF8.GetBytes(json));
        Assert.Equal(65535, config.Endpoint.Port);
        Assert.Equal("Ranked-1.example.org", config.Endpoint.Host);
        Assert.Equal(Pin, config.Endpoint.CertificatePin);
        Assert.Equal(id, config.BuildId);
        Assert.Equal(new RankedServerEndpoint("127.0.0.1", 1, Pin),
            RankedConfig.Parse(Encoding.UTF8.GetBytes(Json(port: "1"))).Endpoint);

        Reject(json + " ");
        Reject("");
        Reject("null");
        Reject("[]");
        Reject(Json() + "{}");
        Reject(Json().Replace("\"host\"", "\"Host\""));
        Reject(Json().Replace("\"port\":7443,", ""));
        Reject(Json().Replace("\"127.0.0.1\"", "null"));
        Reject(Json().Replace("\"dev\"", "null"));
        Reject(Json().Replace("\"dev\"", "123"));
        Reject(Json().Insert(1, "\"other\":false,"));
        Reject(Json().Insert(1, "\"host\":\"decoy\","));
        Reject(Json().Insert(1, "\"\\u0070ort\":443,"));
        Reject(Json(pin: ""));
        Reject(Json(pin: Pin.ToUpperInvariant()));
        Reject(Json(pin: Pin[1..]));
        Reject(Json(pin: Pin + "a"));
        Reject(Json(pin: "g" + Pin[1..]));
        Reject(Json(buildId: ""));
        Reject(Json(buildId: @"dev\u001f"));
        Reject(Json(buildId: @"dev\u007f"));
        Reject(Json(buildId: @"dev\ud800"));
        Reject(Json(buildId: "développement"));
        Reject(Json(buildId: new string('x', 65)));

        var bytes = Encoding.UTF8.GetBytes(Json());
        bytes[^3] = 0xff; // Invalid UTF-8 inside the otherwise valid buildId.
        Assert.Throws<InvalidDataException>(() => RankedConfig.Parse(bytes));
        bytes = Encoding.UTF8.GetBytes(Json());
        bytes[2] = 0xff; // A malformed property name must also fail with InvalidDataException.
        Assert.Throws<InvalidDataException>(() => RankedConfig.Parse(bytes));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("1.0")]
    [InlineData("1e2")]
    [InlineData("\"7443\"")]
    [InlineData("null")]
    public void Port_must_be_an_integer_in_range(string port) => Reject(Json(port: port));

    [Theory]
    [InlineData("")]
    [InlineData("wss://example.org")]
    [InlineData("player@example.org")]
    [InlineData("example.org/path")]
    [InlineData("example.org:443")]
    [InlineData("[::1]")]
    [InlineData("::1")]
    [InlineData("127.1")]
    [InlineData("2130706433")]
    [InlineData("0x7f000001")]
    [InlineData("0x7f.0.0.1")]
    [InlineData("0177.0.0.1")]
    [InlineData("127.0.0.256")]
    [InlineData("ranked..org")]
    [InlineData("ranked.org.")]
    [InlineData("-ranked.org")]
    [InlineData("ranked-.org")]
    [InlineData("ranked_server")]
    [InlineData(" ranked.org")]
    [InlineData("éxample.org")]
    public void Host_must_be_bare_dns_or_dotted_decimal_ipv4(string host) => Reject(Json(host: host));

    [Fact]
    public void Dns_names_limit_each_label_and_the_whole_host()
    {
        Assert.Equal("12-34", RankedConfig.Parse(Encoding.UTF8.GetBytes(Json(host: "12-34"))).Endpoint.Host);
        var label = new string('x', 63);
        var host = $"{label}.{label}.{label}.{label[..61]}";
        Assert.Equal(host, RankedConfig.Parse(Encoding.UTF8.GetBytes(Json(host: host))).Endpoint.Host);
        Reject(Json(host: label + "x.org"));
        Reject(Json(host: host + "x"));
    }

    private static void Reject(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        Assert.Throws<InvalidDataException>(() => RankedConfig.Parse(bytes));
    }

    private static string Json(string host = "127.0.0.1", string port = "7443", string pin = Pin, string buildId = "dev") =>
        $$"""{"host":"{{host}}","port":{{port}},"pin":"{{pin}}","buildId":"{{buildId}}"}""";
}
