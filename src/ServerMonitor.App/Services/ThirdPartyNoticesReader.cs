using Microsoft.Extensions.Logging;

namespace ServerMonitor.App.Services;

/// <summary>
/// What the "Licenças de terceiros" dialog shows: one parsed document per packaged notices file that could be read, in
/// reading order, and whether any file could not be read (then the dialog also shows its short localized line, so a
/// missing notice is never silent).
/// </summary>
public sealed record ThirdPartyNoticesSet(IReadOnlyList<ThirdPartyNoticesDocument> Documents, bool HasUnreadableFile);

/// <summary>
/// SVA-40: reads the packaged notices (Content of the app, next to the executable in the MSIX and in the unpackaged
/// build) when the "Licenças de terceiros" dialog opens: <c>Notices/THIRD-PARTY-NOTICES.md</c> first, then every
/// additional notices file <c>Notices/THIRD-PARTY-NOTICES.*.md</c> in ordinal name order. Local only, never the network.
/// The reads and the parses run off the UI thread. Each file is parsed on its own (an unexpected shape is raw for that
/// file only); a missing, unreadable or empty file does not hide the others. Only the exception TYPE is logged, never a
/// path, a file name or a message.
/// </summary>
public sealed class ThirdPartyNoticesReader
{
    internal const string MainFileName = "THIRD-PARTY-NOTICES.md";
    internal const string FilePrefix = "THIRD-PARTY-NOTICES.";
    internal const string FileExtension = ".md";

    private readonly ILogger<ThirdPartyNoticesReader> _logger;
    private readonly string _directory;

    public ThirdPartyNoticesReader(ILogger<ThirdPartyNoticesReader> logger)
        : this(logger, Path.Combine(AppContext.BaseDirectory, "Notices"))
    {
    }

    internal ThirdPartyNoticesReader(ILogger<ThirdPartyNoticesReader> logger, string directory)
    {
        _logger = logger;
        _directory = directory;
    }

    public Task<ThirdPartyNoticesSet> ReadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Read(cancellationToken), cancellationToken);

    /// <summary>The additional notices file names among <paramref name="names"/>, in ordinal order (never the main file).</summary>
    internal static IReadOnlyList<string> AdditionalFileNames(IEnumerable<string> names) =>
        names.Where(name => name.Length > FilePrefix.Length + FileExtension.Length
                            && name.StartsWith(FilePrefix, StringComparison.Ordinal)
                            && name.EndsWith(FileExtension, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();

    private ThirdPartyNoticesSet Read(CancellationToken cancellationToken)
    {
        var documents = new List<ThirdPartyNoticesDocument>();
        var hasUnreadable = false;

        void Add(string name)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadOne(Path.Combine(_directory, name)) is { } document)
            {
                documents.Add(document);
            }
            else
            {
                hasUnreadable = true;
            }
        }

        Add(MainFileName);

        IReadOnlyList<string> additional;
        try
        {
            additional = AdditionalFileNames(Directory.EnumerateFiles(_directory).Select(Path.GetFileName).OfType<string>());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning("The additional third-party notices could not be listed. Exception type: {ExceptionType}.", exception.GetType().Name);
            additional = [];
            hasUnreadable = true;
        }

        foreach (var name in additional)
        {
            Add(name);
        }

        return new ThirdPartyNoticesSet(documents, hasUnreadable);
    }

    private ThirdPartyNoticesDocument? ReadOne(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning("A third-party notices file could not be read. Exception type: {ExceptionType}.", exception.GetType().Name);
            return null;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            _logger.LogWarning("A third-party notices file is empty.");
            return null;
        }

        try
        {
            return ThirdPartyNoticesParser.Parse(text);
        }
        catch (Exception exception)
        {
            // Never expected; still never a crash and never a lost line: the raw text of this file.
            _logger.LogWarning("A third-party notices file could not be parsed. Exception type: {ExceptionType}.", exception.GetType().Name);
            return new ThirdPartyNoticesDocument([], text);
        }
    }
}
