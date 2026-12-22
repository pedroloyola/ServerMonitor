namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-66: whether the user closed the welcome screen with "Not now" or "Explore first" on this device (<c>onboarding-settings.json</c>).
/// A device-local UI preference, like <see cref="IThemePreferenceStore"/>: not part of a backup, not behind the restore
/// write gate, and independent of the server list (adding or removing servers never resets it).
/// </summary>
public interface IOnboardingDismissalStore
{
    /// <summary>
    /// True only when a record the app wrote says the welcome screen was dismissed. Never throws: a missing, unknown,
    /// corrupt, oversized or unreadable record reads as false (the welcome screen may show).
    /// </summary>
    bool ReadDismissed();

    /// <summary>Records the dismissal atomically; false (logged, type only) when it could not be written. Never throws for I/O.</summary>
    bool TryWriteDismissed();
}
