namespace ServerMonitor.App.Controls.Primitives;

/// <summary>
/// SVA-73: the tooltip of a text that stops at a few lines (SaKeyValueRow's inline value, SaListRow's detail): its
/// whole text when the cap cuts it, else none. Outside the controls so runtime-free tests can call it.
/// </summary>
internal static class SaTrimmedTextRules
{
    public static string? ToolTipFor(bool isTrimmed, string? text) => isTrimmed && !string.IsNullOrEmpty(text) ? text : null;
}
