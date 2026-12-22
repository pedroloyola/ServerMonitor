using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using ServerMonitor.Core.Enums;

namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-16: the last problem notified per server, in the style of <see cref="JsonOnboardingDismissalStore"/> - one small
/// document, a size cap, atomic replace and a schema version. The only content is
/// <c>{"schemaVersion":1,"problems":[{"serverId":"…","health":"offline","notifiedAtUtc":"…"}]}</c>: a server Id, the
/// problem (Offline or Critical) and when it was shown. No name, address, metric or credential.
/// <para>
/// Reading is strict and never throws: exact camelCase names, no unknown properties, the exact schema version, only
/// Offline or Critical and each Id at most once. Anything else - missing, malformed, oversized, unreadable path - reads
/// as empty, so the app always starts and at worst an ongoing problem alerts once more.
/// </para>
/// <para>
/// Not part of a backup and not behind the restore write gate: it describes notifications shown on this device. Builds
/// before SVA-16 do not know the file and ignore it.
/// </para>
/// </summary>
public sealed class JsonAlertStateStore : IAlertStateStore
{
    internal const int MaxFileBytes = 1024 * 1024;

    internal const int SchemaVersion = 1;

    private const string OfflineName = "offline";

    private const string CriticalName = "critical";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    private readonly AlertStateStorageOptions _storageOptions;
    private readonly ILogger<JsonAlertStateStore> _logger;
    private readonly object _sync = new();
    private readonly Action<string>? _beforeReplace;

    public JsonAlertStateStore(AlertStateStorageOptions storageOptions, ILogger<JsonAlertStateStore> logger)
        : this(storageOptions, logger, beforeReplace: null)
    {
    }

    /// <summary>
    /// Test seam: <paramref name="beforeReplace"/> runs inside the lock, with the complete temporary file on disk and
    /// the old records not yet replaced - the exact point an interrupted save stops at.
    /// </summary>
    internal JsonAlertStateStore(
        AlertStateStorageOptions storageOptions,
        ILogger<JsonAlertStateStore> logger,
        Action<string>? beforeReplace)
    {
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _beforeReplace = beforeReplace;
    }

    public IReadOnlyList<NotifiedProblem> Read()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_storageOptions.FilePath))
                {
                    return [];
                }

                if (new FileInfo(_storageOptions.FilePath).Length > MaxFileBytes)
                {
                    _logger.LogWarning("Alert state exceeds {MaxBytes} bytes; read as empty.", MaxFileBytes);
                    return [];
                }

                if (Parse(File.ReadAllBytes(_storageOptions.FilePath)) is { } problems)
                {
                    return problems;
                }

                _logger.LogWarning("Alert state is not understood; read as empty.");
                return [];
            }
            catch (Exception exception) when (JsonLanguageSettingsStore.IsFileSystemFailure(exception))
            {
                _logger.LogWarning("Alert state could not be read ({Type}); read as empty.", exception.GetType().Name);
                return [];
            }
        }
    }

    public bool TryWrite(IReadOnlyCollection<NotifiedProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(problems);
        var content = Render(problems);
        if (content.Length > MaxFileBytes)
        {
            _logger.LogWarning("Alert state would exceed {MaxBytes} bytes; not saved.", MaxFileBytes);
            return false;
        }

        lock (_sync)
        {
            try
            {
                WriteAtomically(content);
                return true;
            }
            catch (Exception exception) when (JsonLanguageSettingsStore.IsFileSystemFailure(exception))
            {
                _logger.LogWarning(
                    "Alert state could not be saved ({Type}); it is kept for this session only.",
                    exception.GetType().Name);
                return false;
            }
        }
    }

    /// <summary>The file bytes a save writes; only Offline and Critical records, each Id once, ordered by Id.</summary>
    internal static byte[] Render(IEnumerable<NotifiedProblem> problems) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new AlertStateDocument
            {
                SchemaVersion = SchemaVersion,
                Problems = problems
                    .Where(problem => IsProblem(problem.Health) && problem.ServerId != Guid.Empty)
                    .GroupBy(problem => problem.ServerId)
                    .Select(group => group.Last())
                    .OrderBy(problem => problem.ServerId)
                    .Select(problem => (NotifiedProblemDocument?)new NotifiedProblemDocument
                    {
                        ServerId = problem.ServerId,
                        Health = problem.Health == ServerHealth.Offline ? OfflineName : CriticalName,
                        NotifiedAtUtc = problem.NotifiedAtUtc.ToUniversalTime()
                    })
                    .ToList()
            },
            SerializerOptions);

    /// <summary>The records in <paramref name="bytes"/>, or null when they are not exactly a document this schema understands.</summary>
    internal static IReadOnlyList<NotifiedProblem>? Parse(byte[]? bytes)
    {
        if (bytes is null || bytes.Length > MaxFileBytes)
        {
            return null;
        }

        AlertStateDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<AlertStateDocument>(bytes, SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        if (document is not { SchemaVersion: SchemaVersion, Problems: { } entries })
        {
            return null;
        }

        var result = new List<NotifiedProblem>(entries.Count);
        var seen = new HashSet<Guid>();
        foreach (var entry in entries)
        {
            if (entry is not { ServerId: { } serverId, Health: { } health, NotifiedAtUtc: { } notifiedAt } ||
                serverId == Guid.Empty ||
                !seen.Add(serverId))
            {
                return null;
            }

            var parsed = health switch
            {
                OfflineName => ServerHealth.Offline,
                CriticalName => ServerHealth.Critical,
                _ => (ServerHealth?)null
            };
            if (parsed is null)
            {
                return null;
            }

            result.Add(new NotifiedProblem(serverId, parsed.Value, notifiedAt.ToUniversalTime()));
        }

        return result;
    }

    private static bool IsProblem(ServerHealth health) => health is ServerHealth.Offline or ServerHealth.Critical;

    private void WriteAtomically(byte[] content)
    {
        var directory = Path.GetDirectoryName(_storageOptions.FilePath)
            ?? throw new IOException("The alert state path has no directory.");
        Directory.CreateDirectory(directory);
        var temporaryFile = _storageOptions.FilePath + ".tmp";

        try
        {
            using (var stream = new FileStream(
                temporaryFile,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                4096,
                FileOptions.WriteThrough))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            _beforeReplace?.Invoke(temporaryFile);
            File.Move(temporaryFile, _storageOptions.FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryFile))
            {
                File.Delete(temporaryFile);
            }
        }
    }

    private sealed record AlertStateDocument
    {
        public int? SchemaVersion { get; init; }

        public List<NotifiedProblemDocument?>? Problems { get; init; }
    }

    private sealed record NotifiedProblemDocument
    {
        public Guid? ServerId { get; init; }

        public string? Health { get; init; }

        public DateTimeOffset? NotifiedAtUtc { get; init; }
    }
}
