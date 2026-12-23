using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// UI.2 navigable list row (Figma 112:1057 simple: icon 20 + name + trailing + chevron 18, h48; 112:1933 rich: icon
/// 22 + title/detail + chevron 16, h70). A Button, so it is focusable, invokable and announced as a button. The
/// automation name is an explicit AutomationProperties.Name when one is set (UI.5 Beacon C1 M1: "Histórico de
/// prod-web-01" - the title must never overwrite it), else the title (<see cref="SaListRowAutomationPeer"/>).
/// Hover / pressed / focus are DERIVED.
/// </summary>
[TemplateVisualState(Name = "Simple", GroupName = "VariantStates")]
[TemplateVisualState(Name = "Rich", GroupName = "VariantStates")]
public sealed class SaListRow : Button
{
    public static readonly DependencyProperty IconDataProperty = DependencyProperty.Register(
        nameof(IconData), typeof(string), typeof(SaListRow), new PropertyMetadata(null));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(SaListRow), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail), typeof(string), typeof(SaListRow), new PropertyMetadata(string.Empty, (d, _) => ((SaListRow)d).UpdateDetail()));

    public static readonly DependencyProperty TrailingProperty = DependencyProperty.Register(
        nameof(Trailing), typeof(object), typeof(SaListRow), new PropertyMetadata(null));

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(SaListRowVariant), typeof(SaListRow),
        new PropertyMetadata(SaListRowVariant.Simple, (d, _) => ((SaListRow)d).UpdateVariant()));

    private TextBlock? _detail;

    public SaListRow()
    {
        DefaultStyleKey = typeof(SaListRow);
    }

    /// <summary>UI.4 (Beacon r1 SHOULD-2): a Button that also says "x of N" when it is a row of a list.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new SaListRowAutomationPeer(this);

    /// <summary>Path data of the leading icon (a SaIcon*Data resource).</summary>
    public string? IconData
    {
        get => (string?)GetValue(IconDataProperty);
        set => SetValue(IconDataProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Second line of the Rich variant; empty, it collapses and the title stands alone.</summary>
    public string Detail
    {
        get => (string)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    /// <summary>Content before the chevron (e.g. a status indicator) in the Simple variant.</summary>
    public object? Trailing
    {
        get => GetValue(TrailingProperty);
        set => SetValue(TrailingProperty, value);
    }

    public SaListRowVariant Variant
    {
        get => (SaListRowVariant)GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (_detail is not null)
        {
            _detail.IsTextTrimmedChanged -= OnDetailTrimmedChanged;
        }

        _detail = GetTemplateChild("PART_Detail") as TextBlock;
        if (_detail is not null)
        {
            _detail.IsTextTrimmedChanged += OnDetailTrimmedChanged;
        }

        UpdateVariant();
    }

    private void UpdateVariant()
    {
        VisualStateManager.GoToState(this, Variant == SaListRowVariant.Rich ? "Rich" : "Simple", useTransitions: false);
        UpdateDetail();
    }

    private void UpdateDetail()
    {
        if (_detail is not null)
        {
            _detail.Visibility = SaListRowRules.ShowsDetail(Variant, Detail) ? Visibility.Visible : Visibility.Collapsed;
            UpdateDetailToolTip();
        }
    }

    private void OnDetailTrimmedChanged(TextBlock sender, IsTextTrimmedChangedEventArgs args) => UpdateDetailToolTip();

    // SVA-73: the detail stops at 2 lines; when that cuts it, the whole detail is the tooltip.
    private void UpdateDetailToolTip()
    {
        if (_detail is not null)
        {
            ToolTipService.SetToolTip(_detail, SaTrimmedTextRules.ToolTipFor(_detail.IsTextTrimmed, Detail));
        }
    }
}

/// <summary>Pure rules of <see cref="SaListRow"/>, outside the control so runtime-free tests can call them.</summary>
internal static class SaListRowRules
{
    /// <summary>The second line shows only in the Rich variant, and only with text.</summary>
    public static bool ShowsDetail(SaListRowVariant variant, string? detail) =>
        variant == SaListRowVariant.Rich && !string.IsNullOrEmpty(detail);
}

/// <summary>
/// SaListRow stays a Button for UI Automation (invokable, announced as a button); inside an ItemsRepeater it adds its
/// position and the list total (Beacon r1 SHOULD-2: the overview summary list had -1/-1).
/// </summary>
public sealed class SaListRowAutomationPeer(SaListRow owner) : ButtonAutomationPeer(owner)
{
    /// <summary>An explicit AutomationProperties.Name wins; otherwise the row is named by its title.</summary>
    protected override string GetNameCore() => NameFor(AutomationProperties.GetName(Owner), ((SaListRow)Owner).Title, base.GetNameCore);

    /// <summary>Pure rule (unit-tested): explicit name, else title, else whatever the button peer would say.</summary>
    internal static string NameFor(string? explicitName, string? title, Func<string> fallback) =>
        !string.IsNullOrEmpty(explicitName) ? explicitName : !string.IsNullOrEmpty(title) ? title : fallback();

    protected override int GetPositionInSetCore() =>
        SaRepeaterPosition.PositionInSet((UIElement)Owner) is var position and > 0 ? position : base.GetPositionInSetCore();

    protected override int GetSizeOfSetCore() =>
        SaRepeaterPosition.SizeOfSet((UIElement)Owner) is var size and > 0 ? size : base.GetSizeOfSetCore();
}
