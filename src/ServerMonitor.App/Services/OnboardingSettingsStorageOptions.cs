namespace ServerMonitor.App.Services;

/// <summary>SVA-66: where the welcome screen's remembered dismissal ("Not now" / "Explore first") lives (next to <c>theme-settings.json</c>).</summary>
public sealed record OnboardingSettingsStorageOptions
{
    public required string FilePath { get; init; }

    public static OnboardingSettingsStorageOptions ForCurrentUser()
    {
        var localApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        return new OnboardingSettingsStorageOptions
        {
            FilePath = Path.Combine(localApplicationData, "ServerMonitor", "onboarding-settings.json")
        };
    }
}
