namespace ServerMonitor.App.Services;

/// <summary>SVA-16: where the notified problems live (next to <c>notification-settings.json</c>).</summary>
public sealed record AlertStateStorageOptions
{
    public required string FilePath { get; init; }

    public static AlertStateStorageOptions ForCurrentUser()
    {
        var localApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        return new AlertStateStorageOptions
        {
            FilePath = Path.Combine(localApplicationData, "ServerMonitor", "alert-state.json")
        };
    }
}
