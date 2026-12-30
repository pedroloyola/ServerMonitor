using System.Globalization;
using ServerMonitor.App.Services;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;

namespace ServerMonitor.App.ViewModels;

/// <summary>
/// SVA-71: one row of the Server Detail's "Discos" list. A new reading of the same disk updates the row in place, so the
/// keyboard focus and the scroll position stay where they are.
/// </summary>
public sealed class DiskRowViewModel(string path) : ObservableObject
{
    private string _name = string.Empty;
    private double _percentValue;
    private string _percentText = string.Empty;
    private string _bytesText = string.Empty;
    private string _accessibleName = string.Empty;
    private ServerHealth _severity = ServerHealth.Healthy;

    /// <summary>The mount path: one line on screen, cut at the end when long; whole in <see cref="AccessibleName"/>.</summary>
    public string Path { get; } = path;

    public string Name { get => _name; private set => SetProperty(ref _name, value); }

    public double PercentValue { get => _percentValue; private set => SetProperty(ref _percentValue, value); }

    public string PercentText { get => _percentText; private set => SetProperty(ref _percentText, value); }

    public string BytesText { get => _bytesText; private set => SetProperty(ref _bytesText, value); }

    /// <summary>The whole row in words: name, full path, percent with its severity cue, used and total.</summary>
    public string AccessibleName { get => _accessibleName; private set => SetProperty(ref _accessibleName, value); }

    public ServerHealth Severity { get => _severity; private set => SetProperty(ref _severity, value); }

    internal void Update(ServerDiskUsage disk, ServerHealth severity, ILocalizationService localization)
    {
        Name = DiskPresentation.RowName(disk, localization);
        PercentValue = disk.UsagePercent;
        PercentText = string.Format(CultureInfo.CurrentUICulture, "{0:0}%", disk.UsagePercent);
        BytesText = string.Format(CultureInfo.CurrentUICulture, localization.GetString("ServerDetailBytesOfFormat"),
            MetricVisualPresentation.FormatBytes(disk.UsedBytes), MetricVisualPresentation.FormatBytes(disk.TotalBytes));
        Severity = severity;
        AccessibleName = string.Format(CultureInfo.CurrentUICulture, localization.GetString("ServerDetailDiskRowAccessibleFormat"),
            Name, Path, ServerMetricPresentation.WithSeverityCue(PercentText, isKnown: true, severity, localization), BytesText);
    }
}
