using System.Net;
using System.Text;

namespace YeelightClient.Tests;

public class ParsingTests
{
    // The example from the Yeelight inter-operation spec.
    private const string SpecExample =
        "HTTP/1.1 200 OK\r\nCache-Control: max-age=3600\r\nDate:\r\nExt:\r\nLocation: yeelight://192.168.1.239:55443\r\n" +
        "Server: POSIX UPnP/1.0 YGLC/1\r\nid: 0x000000000015243f\r\nmodel: color\r\nfw_ver: 18\r\n" +
        "support: get_prop set_default set_power toggle set_bright set_ct_abx set_rgb\r\npower: on\r\nbright: 100\r\n" +
        "color_mode: 2\r\nct: 4000\r\nrgb: 16711680\r\nhue: 100\r\nsat: 35\r\nname: my_bulb\r\n";

    [Fact]
    public void Reads_the_example_from_the_spec()
    {
        Assert.True(SsdpResponse.TryParse(SpecExample, out var response));
        Assert.Equal("0x000000000015243f", response.Id);
        Assert.Equal(IPEndPoint.Parse("192.168.1.239:55443"), response.EndPoint);
        Assert.Equal("color", response.Model);
        Assert.Contains("set_ct_abx", response.Support);
        Assert.Equal("my_bulb", response.Properties["name"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("HTTP/1.1 200 OK\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nid: 0x1")]
    [InlineData("HTTP/1.1 200 OK\r\nid:\r\nLocation: yeelight://192.168.1.2:55443")]
    [InlineData("HTTP/1.1 200 OK\r\nid: 0x1\r\nLocation: http://192.168.1.2:80")]
    [InlineData("HTTP/1.1 200 OK\r\nid: 0x1\r\nLocation: yeelight://")]
    [InlineData("HTTP/1.1 200 OK\r\nid: 0x1\r\nLocation: yeelight://nonsense:99999999")]
    public void Ignores_other_answers(string text) => Assert.False(SsdpResponse.TryParse(text, out _));

    [Theory]
    [InlineData("192.168.1.20", "192.168.1.20:55443")]
    [InlineData(" 192.168.1.20:1234 ", "192.168.1.20:1234")]
    [InlineData("5", null)]
    [InlineData("192.168.1", null)]
    [InlineData("192.168.1.300", null)]
    [InlineData("lamp", null)]
    public void Reads_typed_addresses(string text, string? expected)
    {
        Assert.Equal(expected is not null, SsdpResponse.TryParseEndPoint(text, out var endPoint));
        Assert.Equal(expected, endPoint?.ToString());
    }

    [Theory]
    [InlineData("my_bulb")]
    [InlineData("Desk")] // Valid Base64, but not an encoded name.
    [InlineData("Lamp1234")]
    [InlineData("")]
    public void Keeps_plain_names(string name) => Assert.Equal(name, BulbName.Decode(name));

    [Fact]
    public void Decodes_names_with_special_letters() =>
        Assert.Equal("Salon Işığı", BulbName.Decode(Convert.ToBase64String(Encoding.UTF8.GetBytes("Salon Işığı"))));

    [Fact]
    public void Color_mode_decides_which_values_count()
    {
        var rgb = new BulbState().With(new Dictionary<string, string>
            { ["color_mode"] = "1", ["rgb"] = "255", ["hue"] = "10", ["sat"] = "10" });
        Assert.Equal((LightMode.Color, 240, 100), (rgb.Mode, rgb.Hue, rgb.Saturation));

        var hsv = new BulbState().With(new Dictionary<string, string>
            { ["color_mode"] = "3", ["rgb"] = "255", ["hue"] = "10", ["sat"] = "20" });
        Assert.Equal((LightMode.Color, 10, 20), (hsv.Mode, hsv.Hue, hsv.Saturation));
    }

    [Fact]
    public void Bad_values_change_nothing()
    {
        var state = new BulbState { Power = true, Brightness = 40 };
        Assert.Equal(state, state.With(new Dictionary<string, string> { ["power"] = "?", ["bright"] = "", ["ct"] = "x", ["new"] = "1" }));
    }

    [Theory]
    [InlineData(0xFF0000, 0, 100)]
    [InlineData(0x00FF00, 120, 100)]
    [InlineData(0x0000FF, 240, 100)]
    [InlineData(0xFFFFFF, 0, 0)]
    [InlineData(0xFF8080, 0, 50)]
    public void Converts_colors_both_ways(int rgb, int hue, int saturation)
    {
        Assert.Equal((hue, saturation), LightColor.ToHueSaturation(rgb));
        int back = LightColor.FromHueSaturation(hue, saturation);
        for (int shift = 0; shift <= 16; shift += 8)
            Assert.InRange((back >> shift & 0xFF) - (rgb >> shift & 0xFF), -1, 1);
    }
}
