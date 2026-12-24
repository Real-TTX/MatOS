using MatOS.Core.Integrations;

namespace MatOS.Tests;

/// <summary>The icons of the apps' launchers fill their square: no margin of the app's own tile inside the home screen's (LauncherIcon).</summary>
public class LauncherIconTests
{
    private const string Motif = "<path d=\"M64 64h128v128H64z\" fill=\"#fff\"/>";

    [Fact]
    public void A_tile_with_a_margin_is_cut_to_the_tile()
    {
        var svg = LauncherIcon.Fill($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 256 256\"><defs><linearGradient id=\"g\"/></defs><rect x=\"16\" y=\"16\" width=\"224\" height=\"224\" rx=\"52\" fill=\"#2f6\"/>{Motif}</svg>");

        Assert.Contains("viewBox=\"16 16 224 224\"", svg);
        Assert.DoesNotContain("rx=", svg);
        Assert.Contains("M64 64h128v128H64z", svg);
        Assert.Contains("<linearGradient id=\"g\"", svg);
    }

    [Fact]
    public void A_tile_to_the_edge_only_loses_its_corners()
    {
        var svg = LauncherIcon.Fill($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 512 512\"><rect width=\"512\" height=\"512\" rx=\"112\" ry=\"112\" fill=\"url(#g)\"/>{Motif}</svg>");

        Assert.Contains("viewBox=\"0 0 512 512\"", svg);
        Assert.DoesNotContain("rx=", svg);
        Assert.DoesNotContain("ry=", svg);
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M3 3h18v18H3z\"/></svg>")] // no tile
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><rect x=\"8\" y=\"8\" width=\"8\" height=\"8\" rx=\"2\"/></svg>")] // a shape of the motif
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><rect x=\"2\" y=\"2\" width=\"20\" height=\"20\" rx=\"5\" fill=\"none\" stroke=\"#000\"/></svg>")] // an outline
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><rect x=\"0\" y=\"4\" width=\"20\" height=\"20\" rx=\"5\"/></svg>")] // not in the middle
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"24\" height=\"24\" rx=\"5\"/></svg>")] // no viewBox
    [InlineData("<svg viewBox=\"0 0 24 24\"><rect")] // broken
    [InlineData("<html><body>Not here</body></html>")]
    public void Anything_else_stays_as_it_came(string svg) => Assert.Equal(svg, LauncherIcon.Fill(svg));

    [Fact]
    public void The_logo_for_the_dock_of_a_phone_is_the_logo_cut_to_its_tile()
    {
        var img = Path.Combine(WebUiTests.WebRoot(), "wwwroot", "img");
        var tile = File.ReadAllText(Path.Combine(img, "logo-tile.svg"));

        Assert.Contains("viewBox=\"16 16 224 224\"", tile);
        Assert.DoesNotContain("rx=\"52\"", tile);
        Assert.Equal(Drawing(LauncherIcon.Fill(File.ReadAllText(Path.Combine(img, "logo.svg")))), Drawing(tile));

        static string Drawing(string svg) => svg[svg.IndexOf("<defs>", StringComparison.Ordinal)..].Replace("\r", string.Empty).Replace(" />", "/>").TrimEnd();
    }

    [Fact]
    public void A_document_type_and_its_entities_are_never_read()
    {
        const string svg = "<!DOCTYPE svg [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><rect width=\"24\" height=\"24\" rx=\"5\"/><text>&x;</text></svg>";

        Assert.DoesNotContain("root:", LauncherIcon.Fill(svg));
    }
}
