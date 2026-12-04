using System.Globalization;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// Light-theme QA: the translucent white rest fills (input .34, secondary .5) vanished on the light card surfaces, so
/// fields, selectors and secondary buttons were nearly invisible. Figma light draws them as the opaque interior grey
/// #E8E8E8 (variable 61:192): the fields 116:7859 / 116:7863 / 116:7867 and the secondary button 116:7874 in
/// frame 116:7641. Light only: the Dark and High Contrast entries stay as they were.
/// </summary>
public sealed class LightRestFillTests
{
    private static readonly string[] LightCardSurfaces = ["SaColorSurfaceLight", "SaColorElevatedSurfaceLight", "SaColorModalSurfaceLight"];

    [Fact]
    public void LightInputAndSecondaryFillsAreTheOpaqueInteriorGrey()
    {
        var colours = Primitives();
        Assert.Equal("#E8E8E8", colours["SaColorInteriorLight"]);
        Assert.Equal("#E8E8E8", colours["SaColorInputFillLight"]);

        var light = Brushes()["Light"];
        Assert.Equal("{StaticResource SaColorInputFillLight}", light["SaInputFillBrush"]);
        Assert.Equal("{StaticResource SaColorInteriorLight}", light["SaSecondaryFillBrush"]);
    }

    [Fact]
    public void DarkAndHighContrastRestFillsAreUnchanged()
    {
        Assert.Equal("#A6242424", Primitives()["SaColorInputFillDark"]);

        var brushes = Brushes();
        Assert.Equal("{StaticResource SaColorInputFillDark}", brushes["Dark"]["SaInputFillBrush"]);
        Assert.Equal("{StaticResource SaColorSelectedDark}", brushes["Dark"]["SaSecondaryFillBrush"]);
        Assert.Equal("{ThemeResource SystemColorWindowColor}", brushes["HighContrast"]["SaInputFillBrush"]);
        Assert.Equal("{ThemeResource SystemColorButtonFaceColor}", brushes["HighContrast"]["SaSecondaryFillBrush"]);
    }

    /// <summary>The old .34 / .5 white composited to within 1.04:1 of every light card; the interior grey stands apart.</summary>
    [Theory]
    [InlineData("SaColorInputFillLight")]
    [InlineData("SaColorInteriorLight")]
    public void LightRestFillStandsApartFromEveryLightCard(string fill)
    {
        var colours = Primitives();
        foreach (var surface in LightCardSurfaces)
        {
            var composed = Over(colours[fill], colours[surface]);
            Assert.True(Contrast(composed, colours[surface]) >= 1.1, $"{fill} on {surface}: {Contrast(composed, colours[surface]):0.00}:1");
        }
    }

    private static Dictionary<string, Dictionary<string, string>> Brushes() =>
        AppSourceTree.LoadXaml("Styles/Tokens/Color.Semantic.xaml").Descendants()
            .Where(e => e.Name.LocalName == "ResourceDictionary" && e.Attribute(AppSourceTree.Xaml + "Key") is not null)
            .ToDictionary(
                e => (string)e.Attribute(AppSourceTree.Xaml + "Key")!,
                e => e.Elements()
                    .Where(b => b.Name.LocalName == "SolidColorBrush" && b.Attribute(AppSourceTree.Xaml + "Key") is not null)
                    .ToDictionary(b => (string)b.Attribute(AppSourceTree.Xaml + "Key")!, b => (string)b.Attribute("Color")!, StringComparer.Ordinal),
                StringComparer.Ordinal);

    private static Dictionary<string, string> Primitives() =>
        AppSourceTree.LoadXaml("Styles/Tokens/Color.Primitives.xaml").Descendants()
            .Where(e => e.Name.LocalName == "Color")
            .ToDictionary(e => (string)e.Attribute(AppSourceTree.Xaml + "Key")!, e => e.Value.Trim().ToUpperInvariant(), StringComparer.Ordinal);

    // Source-over of #AARRGGBB on an opaque #RRGGBB (or #FFRRGGBB) background; returns opaque #RRGGBB.
    private static string Over(string top, string bottom)
    {
        var (a, tr, tg, tb) = Argb(top);
        var (_, br, bg, bb) = Argb(bottom);
        int Mix(int t, int b) => (int)Math.Round((t * a) + (b * (1 - a)));
        return $"#{Mix(tr, br):X2}{Mix(tg, bg):X2}{Mix(tb, bb):X2}";
    }

    private static (double A, int R, int G, int B) Argb(string hex)
    {
        var v = hex.TrimStart('#');
        var alpha = v.Length == 8 ? Hex(v[..2]) / 255.0 : 1.0;
        v = v.Length == 8 ? v[2..] : v;
        return (alpha, Hex(v[..2]), Hex(v[2..4]), Hex(v[4..6]));
    }

    private static int Hex(string s) => int.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        var (_, r, g, b) = Argb(hex);
        static double Channel(int value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(r)) + (0.7152 * Channel(g)) + (0.0722 * Channel(b));
    }
}
