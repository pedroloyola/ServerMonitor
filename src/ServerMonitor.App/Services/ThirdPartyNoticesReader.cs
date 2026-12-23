using Microsoft.Extensions.Logging;

namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-40: reads the packaged <c>Notices/THIRD-PARTY-NOTICES.md</c> (Content of the app, next to the executable in the
/// MSIX and in the unpackaged build) when the "Licenças de terceiros" dialog opens. Local only, never the network. The
/// read and the parse run off the UI thread. A missing, unreadable or empty file is <c>null</c> (the dialog says so in a
/// short localized line); only the exception TYPE is logged, never the path or the message.
/// </summary>
public sealed class ThirdPartyNoticesReader
{
    internal static readonly string PackagedRelativePath = Path.Combine("Notices", "THIRD-PARTY-NOTICES.md");

    private readonly ILogger<ThirdPartyNoticesReader> _logger;
    private readonly string _path;

    public ThirdPartyNoticesReader(ILogger<ThirdPartyNoticesReader> logger)
        : this(logger, Path.Combine(AppContext.BaseDirectory, PackagedRelativePath))
    {
    }

    internal ThirdPartyNoticesReader(ILogger<ThirdPartyNoticesReader> logger, string path)
    {
        _logger = logger;
        _path = path;
    }

    public Task<ThirdPartyNoticesDocument?> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Read(cancellationToken), cancellationToken);

    private ThirdPartyNoticesDocument? Read(CancellationToken cancellationToken)
    {
        string text;
        try
        {
            text = File.ReadAllText(_path);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning("The third-party notices could not be read. Exception type: {ExceptionType}.", exception.GetType().Name);
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text))
        {
            _logger.LogWarning("The third-party notices file is empty.");
            return null;
        }

        try
        {
            return ThirdPartyNoticesParser.Parse(text);
        }
        catch (Exception exception)
        {
            // Never expected; still never a crash and never a lost line: the raw text.
            _logger.LogWarning("The third-party notices could not be parsed. Exception type: {ExceptionType}.", exception.GetType().Name);
            return new ThirdPartyNoticesDocument([], text);
        }
    }
}
