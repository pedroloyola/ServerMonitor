using System.Xml.Linq;

namespace ServerMonitor.App.Tests.Architecture;

/// <summary>
/// {x:Bind} is compiled into the code-behind class of its XAML file, so a file without x:Class (a resource dictionary)
/// fails the Windows build with WMC1119. The build only runs on Windows; this source guard catches it on any machine.
/// Use {Binding} or {TemplateBinding} in those files.
/// </summary>
public sealed class XBindCodeBehindGuardTests
{
    [Fact]
    public void NoXamlFileWithoutACodeBehindClass_UsesXBind()
    {
        var offenders = new List<string>();
        foreach (var relative in AppSourceTree.Files(".xaml"))
        {
            var document = AppSourceTree.LoadXaml(relative);
            if (document.Root?.Attribute(AppSourceTree.Xaml + "Class") is not null)
            {
                continue;
            }

            offenders.AddRange(Uses(document).Select(use => relative + ": " + use));
        }

        Assert.True(offenders.Count == 0, "{x:Bind} needs a code-behind class (WMC1119):\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void TheGuard_FindsXBindInAnAttributeOrANestedMarkupExtension()
    {
        var document = XDocument.Parse(
            "<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'"
            + " xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>"
            + "<DataTemplate><TextBlock Text='{x:Bind}' Tag='{Binding}' /></DataTemplate>"
            + "<DataTemplate><TextBlock Text='{x:Bind Name, Mode=OneWay}' /></DataTemplate>"
            + "</ResourceDictionary>");

        Assert.Equal(2, Uses(document).Count());
    }

    private static IEnumerable<string> Uses(XDocument document) =>
        document.Descendants().Attributes()
            .Where(attribute => attribute.Value.Contains("{x:Bind", StringComparison.Ordinal))
            .Select(attribute => attribute.Parent!.Name.LocalName + "." + attribute.Name.LocalName + "=\"" + attribute.Value + "\"");
}
