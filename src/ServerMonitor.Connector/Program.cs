namespace ServerMonitor.Connector;

/// <summary>
/// Answers an AI client that ran the package's command-line alias: ServerAlyzer cannot take the call, so it says so
/// and exits. Nothing is read and nothing is opened.
/// </summary>
internal static class Program
{
    internal const string Unavailable = "ServerAlyzer is not running or the AI connection is off";

    internal const int ExitUnavailable = 1;

    private static int Main() => Run(Console.Error);

    internal static int Run(TextWriter error)
    {
        error.WriteLine(Unavailable);
        error.Flush();
        return ExitUnavailable;
    }
}
