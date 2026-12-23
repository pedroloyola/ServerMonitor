using System.Xml.Linq;
using ServerMonitor.App.Services;
using ServerMonitor.App.Controls.Primitives;

namespace ServerMonitor.App.Tests.Architecture;

public sealed class Ui6ViewContractTests
{
    private static string? A(XElement e, string name) => (string?)e.Attribute(name);
    private static XElement Named(XDocument doc, string name) => doc.Descendants().Single(e => A(e, AppSourceTree.Xaml + "Name") == name);
    private static string? A(XElement e, XName name) => (string?)e.Attribute(name);

    [Theory]
    [InlineData(1440, 224)] [InlineData(1120, 224)] [InlineData(1040, 224)]
    [InlineData(1039, 80)] [InlineData(900, 80)] [InlineData(700, 80)] [InlineData(640, 80)] [InlineData(560, 80)]
    public void Rail_ReservesOnlyItsWidth(double window, double sidebar) => Assert.Equal(sidebar, ShellLayout.SidebarWidth(window));

    [Fact]
    public void ShellOwnsOneOffset_AndModalCoversBothPresentations()
    {
        var doc = AppSourceTree.LoadXaml("MainWindow.xaml");
        var frame = Named(doc, "ContentFrame");
        Assert.Equal("1", A(frame,"Grid.Column"));
        Assert.Null(frame.Attribute("Padding")); Assert.Null(frame.Attribute("Margin"));
        Assert.Equal("224", A(Named(doc,"SidebarColumn"),"Width")); // M15.4a owner decision (was 208)
        Assert.Null(A(Named(doc,"Sidebar"),"Background"));
        Assert.Contains(doc.Descendants(), e => e.Name.LocalName == "Border" && A(e,"Background") == "{ThemeResource SaSidebarMaterialBrush}");
        Assert.Equal("{StaticResource SaShellWindowBackgroundStyle}", A(Named(doc,"WindowBackground"),"Style"));
        // UI.8 D-UI8-12: the Compact window uses the shell's material too; the pre-UI.6 compact backdrop style is gone.
        Assert.DoesNotContain(AppSourceTree.LoadXaml("Styles/Components/Sa.Primitives.xaml").Descendants(), e => A(e,"Value")=="{ThemeResource WindowBackdropTintBrush}");
        Assert.Same(Named(doc,"RootLayout"), Named(doc,"ModalOverlayHost").Parent);
        Assert.Same(Named(doc,"StandardRoot"), Named(doc,"FirstRunView").Parent);
        Assert.Equal("32", A(Named(doc,"ShellDragRegion"),"Height"));
    }

    [Fact]
    public void Sidebar_IsNamedNavigationWithFourReadOnlySelectionItems()
    {
        var doc = AppSourceTree.LoadXaml("Controls/SaSidebar.xaml");
        Assert.Equal("Navigation", A(doc.Root!,"AutomationProperties.LandmarkType"));
        Assert.Equal("ShellNavigation", A(doc.Root!,AppSourceTree.Xaml+"Uid"));
        Assert.Single(doc.Descendants(),e=>e.Name.LocalName=="SaListHost");
        var items=doc.Descendants().Where(e=>e.Name.LocalName=="RadioButton").ToArray();
        Assert.Equal(4,items.Length);
        var names=new[]{"Overview","Servers","History","Settings"};
        for(var i=0;i<4;i++)
        {
            Assert.Equal(names[i], A(items[i],"Tag"));
            Assert.Null(A(items[i],"IsChecked"));
            Assert.Equal("OnItemKeyDown", A(items[i],"KeyDown"));
            Assert.Equal((i+1).ToString(),A(items[i],"AutomationProperties.PositionInSet"));
            Assert.Equal("4",A(items[i],"AutomationProperties.SizeOfSet"));
            Assert.Equal("46",A(items[i],"Height")); // UI.10 F02: Definições 44 -> 46, one geometry for every item
            Assert.Equal("{StaticResource SaNavItemStyle}",A(items[i],"Style"));
        }
        Assert.Equal("FocusOnly",A(Named(doc,"NavGrid"),XName.Get("SaGroupNavigation.Mode","using:ServerMonitor.App.Controls.Primitives")));
        Assert.All(items.SelectMany(e=>e.Descendants()).Where(e=>e.Name.LocalName=="TextBlock"),e=>
        { Assert.Equal("122",A(e,"MaxWidth")); Assert.Equal("CharacterEllipsis",A(e,"TextTrimming")); });
        Assert.DoesNotContain(doc.Descendants(),e=>A(e,"Tag")=="Pro");
    }

    [Theory]
    [InlineData("Dashboard")] [InlineData("Servers")] [InlineData("ServerDetail")]
    [InlineData("History")] [InlineData("Workloads")] [InlineData("Settings")] [InlineData("SettingsData")]
    public void Pages_UseContentWidth_ExactlyOneProgrammaticHeading_AndShellThemeOwnership(string page)
    {
        var doc=AppSourceTree.LoadXaml("Views/"+page+"Page.xaml");
        Assert.DoesNotContain(doc.Descendants(),e=>e.Name.LocalName=="AdaptiveTrigger");
        var triggers=doc.Descendants().Where(e=>e.Name.LocalName=="SaContentWidthTrigger").ToArray();
        Assert.NotEmpty(triggers);
        Assert.All(triggers,e=>Assert.Equal("{Binding ElementName=PageViewport}",A(e,"Source")));
        // SVA-21: one active state per group at every width and text scale (Settings has a stacking group on the scaled
        // width and a margin group on the real one).
        var groups=triggers.GroupBy(e=>e.Ancestors().First(a=>a.Name.LocalName=="VisualStateGroup")).ToArray();
        foreach(var group in groups)
        foreach(var scale in new[]{1d,1.5d,2d,2.25d})
        foreach(var width in new[]{480d,560d,600d,620d,640d,700d,832d,900d,912d,1040d,1120d,1232d,1400d,1575d,2800d})
            Assert.Single(group,e=>SaContentWidthTrigger.Matches(width,double.Parse(A(e,"MinWidth")!),A(e,"MaxWidth") is {} max?double.Parse(max):double.MaxValue,
                A(e,"ScalesWithText")=="True",scale));
        var heading=Assert.Single(doc.Descendants(),e=>A(e,"AutomationProperties.HeadingLevel")=="Level1");
        Assert.Equal("False",A(heading,"IsTabStop")); Assert.Equal("SaHeadingHost", heading.Name.LocalName);
        Assert.Equal("False", A(Assert.Single(heading.Elements()), "IsTextSelectionEnabled"));
        Assert.DoesNotContain(doc.Root!.Attributes(),a=>a.Name.LocalName=="SaThemeRefresh.IsEnabled");
    }

    [Fact]
    public void RuntimeWidthAndHeadingWiring_AreNotPassiveBindings()
    {
        var trigger=AppSourceTree.CodeWithoutComments("Controls/Primitives/SaContentWidthTrigger.cs");
        Assert.Contains("current.SizeChanged += trigger.OnSizeChanged",trigger);
        Assert.Contains("previous.SizeChanged -= trigger.OnSizeChanged",trigger);
        Assert.Contains("Width = args.NewSize.Width",trigger);
        Assert.Contains("current.Loaded += trigger.OnLoaded",trigger);
        var focus=AppSourceTree.CodeWithoutComments("Views/ShellPageFocus.cs");
        Assert.Contains("is SaHeadingHost heading) heading.FocusHeading()",focus);
        Assert.DoesNotContain("FocusTextAsync", focus);
        var onboarding=AppSourceTree.LoadXaml("Controls/OnboardingView.xaml");
        Assert.Equal("Center",A(Named(onboarding,"Scroller"),"HorizontalContentAlignment"));
        foreach(var name in new[]{"DismissButton","BackButton","NextButton"})
            Assert.Equal("Stretch",A(Named(onboarding,name),"HorizontalAlignment"));
        var view=AppSourceTree.CodeWithoutComments("Controls/OnboardingView.xaml.cs");
        Assert.Contains("Panel.Width = Math.Min(1040, ActualWidth)",view);
        Assert.Contains("DismissButton.Focus(FocusState.Keyboard)",view);
    }

    [Fact]
    public void HeadingFocus_UsesNativeHostWithPlainTextOnEverySurface()
    {
        foreach (var path in new[] { "Views/DashboardPage.xaml", "Views/ServersPage.xaml", "Views/ServerDetailPage.xaml",
            "Views/HistoryPage.xaml", "Views/WorkloadsPage.xaml", "Views/SettingsPage.xaml", "Views/SettingsDataPage.xaml", "Controls/OnboardingView.xaml" })
        {
            var doc = AppSourceTree.LoadXaml(path);
            var host = Assert.Single(doc.Descendants(), e => A(e, "AutomationProperties.HeadingLevel") == "Level1");
            Assert.Equal("SaHeadingHost", host.Name.LocalName);
            Assert.Equal("False", A(host, "IsTabStop"));
            var text = Assert.Single(host.Elements());
            Assert.Equal("TextBlock", text.Name.LocalName);
            Assert.Equal("False", A(text, "IsTextSelectionEnabled"));
            Assert.Equal("Raw", A(text, "AutomationProperties.AccessibilityView"));
        }
        var primitive = AppSourceTree.CodeWithoutComments("Controls/Primitives/SaHeadingHost.cs");
        Assert.Contains("SaHeadingHost : ContentControl", primitive);
        Assert.Contains("UseSystemFocusVisuals = true", primitive);
        Assert.Contains("var focused = Focus(FocusState.Programmatic)", primitive);
        Assert.Contains("LostFocus += (_, _) => IsTabStop = false", primitive);
        Assert.Contains("Unloaded += (_, _) => IsTabStop = false", primitive);
        Assert.Contains("(owner.Content as TextBlock)?.Text", primitive);
        var shell = AppSourceTree.CodeWithoutComments("Views/ShellPageFocus.cs");
        Assert.Contains("is SaHeadingHost heading) heading.FocusHeading()", shell);
        Assert.DoesNotContain("TryFocusAsync", shell);
        var onboarding = AppSourceTree.CodeWithoutComments("Controls/OnboardingView.xaml.cs");
        Assert.Contains("HeadingHost.FocusHeading()", onboarding);
        Assert.DoesNotContain("FocusTextAsync", onboarding);
    }

    [Fact]
    public void HeadingFocus_ReachesAPageOwnedPlainHeading()
    {
        // ServerPageHeading.OwnedByPage: the shell's host leaves the tree and the view marks its own plain TextBlock as level
        // 1. The focus used to act only on a SaHeadingHost, so it landed nowhere. Pinned by source; the focus at run time
        // (keyboard and Narrator on a page-owned heading) is the Windows QA's.
        var shell = AppSourceTree.CodeWithoutComments("Views/ShellPageFocus.cs");
        var focus = shell[shell.IndexOf("public static void FocusHeading(", StringComparison.Ordinal)..shell.IndexOf("public static FrameworkElement? FindHeading(", StringComparison.Ordinal)];
        Assert.Contains("var found = FindHeading(page, visibleOnly);", focus);
        Assert.Contains("if (found is not null and not SaHeadingHost) found = SaHeadingHost.Wrap(found) ?? found;", focus);
        Assert.True(focus.IndexOf("SaHeadingHost.Wrap(found)", StringComparison.Ordinal) < focus.IndexOf("is SaHeadingHost heading) heading.FocusHeading()", StringComparison.Ordinal));

        var primitive = AppSourceTree.CodeWithoutComments("Controls/Primitives/SaHeadingHost.cs");
        var wrap = primitive[primitive.IndexOf("internal static SaHeadingHost? Wrap(FrameworkElement heading)", StringComparison.Ordinal)..primitive.IndexOf("protected override AutomationPeer OnCreateAutomationPeer()", StringComparison.Ordinal)];
        // In place: the host takes the heading's slot in a panel, a border or a content control, and the heading goes inside.
        Assert.Contains("panel.Children.RemoveAt(index);", wrap);
        Assert.Contains("panel.Children.Insert(index, host);", wrap);
        Assert.Contains("border.Child = host;", wrap);
        Assert.Contains("control.Content = host;", wrap);
        Assert.Contains("host.Content = heading;", wrap);
        Assert.Contains("if (place is null) return null;", wrap);
        Assert.Contains("if (parent is RelativePanel) return null;", wrap);
        // A content control's content may report its ContentPresenter (or nothing) as parent: the owner is found up the tree.
        Assert.Contains("if (parent is null or ContentPresenter) parent = ContentOwner(heading) ?? parent;", wrap);
        Assert.Contains("if (node is ContentControl control) return ReferenceEquals(control.Content, heading) ? control : null;", wrap);
        // The layout slot moves with it.
        foreach (var slot in new[] { "Grid.SetRow(wrapper, Grid.GetRow(heading));", "Grid.SetColumn(wrapper, Grid.GetColumn(heading));",
            "Grid.SetRowSpan(wrapper, Grid.GetRowSpan(heading));", "Grid.SetColumnSpan(wrapper, Grid.GetColumnSpan(heading));",
            "Margin = heading.Margin", "heading.Margin = new Thickness(0);" })
            Assert.Contains(slot, wrap);
        // One level 1 heading afterwards, the host, so a later visit focuses it directly and Narrator reads it once.
        Assert.Contains("AutomationProperties.SetHeadingLevel(wrapper, AutomationHeadingLevel.Level1);", wrap);
        Assert.Contains("AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.None);", wrap);
        Assert.Contains("if (heading is TextBlock) AutomationProperties.SetAccessibilityView(heading, AccessibilityView.Raw);", wrap);
        Assert.Contains("AutomationProperties.SetName(wrapper, AutomationProperties.GetName(heading));", wrap);
        Assert.True(wrap.IndexOf("place(wrapper);", StringComparison.Ordinal) < wrap.IndexOf("AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.None);", StringComparison.Ordinal));
    }

    [Fact]
    public void TemporaryNavigation_IsRemoved_AndReturnSlotIsMigrated()
    {
        // Build strings from parts so the zero-use search also covers this guard's production-facing literals.
        var removed=new[]{"View"+"AllButton","Dashboard"+"SettingsButton","Settings"+"BackButton","Servers"+"Breadcrumb"};
        foreach(var file in new[]{"Views/DashboardPage.xaml","Views/SettingsPage.xaml","Views/ServersPage.xaml"})
        {
            var text=File.ReadAllText(AppSourceTree.Full(file));
            Assert.All(removed,name=>Assert.DoesNotContain(name,text));
        }
        Assert.DoesNotContain("View"+"All",Enum.GetNames<ServerMonitor.App.ViewModels.OverviewReturnTarget>());
        Assert.Contains("DirectoryLink",Enum.GetNames<ServerMonitor.App.ViewModels.OverviewReturnTarget>());
        var history=AppSourceTree.LoadXaml("Views/HistoryPage.xaml");
        Assert.StartsWith("{Binding ShowDetailBack,",A(history.Descendants().Single(e=>A(e,AppSourceTree.Xaml+"Uid")=="HistoryBackButton"),"Visibility"));
        Assert.Contains("ShellPageFocus.FocusHeading(this)",AppSourceTree.CodeWithoutComments("Views/DashboardPage.xaml.cs"));
        Assert.Contains("DirectoryLinkButton.Focus(",AppSourceTree.CodeWithoutComments("Views/DashboardPage.xaml.cs"));
    }

    [Fact]
    public void BrandAndButtonVariants_PreserveVectorGeometryAndThemeTokens()
    {
        var styles=AppSourceTree.LoadXaml("Styles/Components/Sa.Primitives.xaml");
        var brand=Assert.Single(styles.Descendants(),e=>A(e,"TargetType")=="primitives:SaBrandMark" && e.Name.LocalName=="Style");
        var asset=System.IO.Path.GetFullPath(System.IO.Path.Combine(AppSourceTree.Full("App.xaml"),"..","..","..","assets","brand","Logo_Symbol_White.svg"));
        var expected="F1 "+string.Join(" ",XDocument.Load(asset).Descendants().Where(e=>e.Name.LocalName=="path").Select(e=>A(e,"d")));
        Assert.Equal(expected,A(brand.Descendants().Single(e=>e.Name.LocalName=="Path"),"Data"));
        Assert.Equal("{TemplateBinding Foreground}",A(brand.Descendants().Single(e=>e.Name.LocalName=="Path"),"Fill"));
        Assert.Contains(brand.Descendants(),e=>A(e,"Property")=="Foreground" && A(e,"Value")=="{ThemeResource SaTextBrush}");
        var buttons=AppSourceTree.LoadXaml("Styles/Components/Sa.Buttons.xaml");
        var variant=buttons.Descendants().Single(e=>A(e,AppSourceTree.Xaml+"Key")=="SaOnboardingSecondaryButtonStyle");
        // UI.10 F06 (Figma UI.10B RB-1): the onboarding buttons moved from h46 r15 to the 44 pill tier.
        Assert.Contains(variant.Descendants(),e=>A(e,"Property")=="Height" && A(e,"Value")=="44");
        Assert.Contains(variant.Descendants(),e=>A(e,"Property")=="CornerRadius" && A(e,"Value")=="{StaticResource SaRadiusButton44}");
        var elevation=AppSourceTree.LoadXaml("Styles/Tokens/Elevation.xaml");
        foreach(var key in new[]{"SaWindowMaterialBrush","SaOnboardingPrimaryBrush","SaOnboardingPrimaryTextBrush","SaOnboardingBenefitBrush"})
            Assert.Equal(3,elevation.Descendants().Count(e=>A(e,AppSourceTree.Xaml+"Key")==key));
        Assert.Contains(AppSourceTree.LoadXaml("Qa/Gallery/QaNavigationPage.xaml").Descendants(),e=>e.Name.LocalName=="SaBrandMark");
    }

    [Fact]
    public void OnboardingGeometryAndEmptyStates_UseTheApprovedPrimitives()
    {
        var doc=AppSourceTree.LoadXaml("Controls/OnboardingView.xaml");
        Assert.Equal("1040",A(Named(doc,"Panel"),"MaxWidth")); Assert.Equal("780",A(Named(doc,"Panel"),"MinHeight"));
        Assert.Equal("Disabled",A(Named(doc,"Scroller"),"HorizontalScrollMode"));
        Assert.Single(doc.Descendants(),e=>A(e,"AutomationProperties.HeadingLevel")=="Level1");
        var code=AppSourceTree.CodeWithoutComments("Controls/OnboardingView.xaml.cs");
        Assert.Contains("BackButton.IsTabStop = BackButton.IsHitTestVisible = step != 1",code);
        Assert.Contains("AccessibilityView.Raw",code); Assert.Contains("Grid.SetColumnSpan(Method1,wide ? 1 : 2)",code);
        var overview=AppSourceTree.LoadXaml("Views/DashboardPage.xaml");
        var notice=Assert.Single(overview.Descendants(),e=>A(e,AppSourceTree.Xaml+"Uid")=="ConfigurationUnavailableNotice");
        Assert.Equal("Error",A(notice,"Severity")); Assert.Equal("True",A(notice,"AnnouncePolitely"));
        Assert.Equal("Polite",A(notice,"AutomationProperties.LiveSetting"));
        Assert.Contains(overview.Descendants(),e=>(A(e,"Visibility")??"").Contains("ShowAllHiddenState"));
        Assert.Contains(overview.Descendants(),e=>(A(e,"Visibility")??"").Contains("ShowFirstServerState"));
    }
}
