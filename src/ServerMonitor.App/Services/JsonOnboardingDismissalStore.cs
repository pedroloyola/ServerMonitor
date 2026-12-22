using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace ServerMonitor.App.Services;

/// <summary>
/// SVA-66: the welcome screen's remembered dismissal ("Not now" or "Explore first"), in the style of <see cref="JsonThemePreferenceStore"/> - one small
/// non-sensitive document, a size cap, atomic replace and a schema version. The only content is
/// <c>{"schemaVersion":1,"dismissed":true}</c>: no server, address, path or time.
/// <para>
/// Reading is strict and never throws: exact camelCase names, a JSON <c>true</c> only, no unknown properties and the
/// exact schema version. Anything else - missing, malformed, oversized, unreadable path - reads as not dismissed, so
/// the welcome screen can still appear and the app always starts.
/// </para>
/// <para>
/// Not part of a backup and not behind the restore write gate: like <c>theme-settings.json</c> it is a device-local UI
/// preference. Builds before SVA-66 do not know the file and ignore it.
/// </para>
/// </summary>
public sealed class JsonOnboardingDismissalStore : IOnboardingDismissalStore
{
    internal const int MaxFileBytes = 4 * 1024;

    internal const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    private readonly OnboardingSettingsStorageOptions _storageOptions;
    private readonly ILogger<JsonOnboardingDismissalStore> _logger;
    private readonly object _sync = new();
    private readonly Action<string>? _beforeReplace;

    public JsonOnboardingDismissalStore(
        OnboardingSettingsStorageOptions storageOptions,
        ILogger<JsonOnboardingDismissalStore> logger)
        : this(storageOptions, logger, beforeReplace: null)
    {
    }

    /// <summary>
    /// Test seam: <paramref name="beforeReplace"/> runs inside the lock, with the complete temporary file on disk and
    /// the old record not yet replaced - the exact point an interrupted save stops at.
    /// </summary>
    internal JsonOnboardingDismissalStore(
        OnboardingSettingsStorageOptions storageOptions,
        ILogger<JsonOnboardingDismissalStore> logger,
        Action<string>? beforeReplace)
    {
        _storageOptions = storageOptions ?? throw new ArgumentNullException(nameof(storageOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _beforeReplace = beforeReplace;
    }

    public bool ReadDismissed()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_storageOptions.FilePath))
                {
                    return false;
                }

                if (new FileInfo(_storageOptions.FilePath).Length > MaxFileBytes)
                {
                    _logger.LogWarning("Onboarding settings exceed {MaxBytes} bytes; read as not dismissed.", MaxFileBytes);
                    return false;
                }

                if (Parse(File.ReadAllBytes(_storageOptions.FilePath)))
                {
                    return true;
                }

                _logger.LogWarning("Onboarding settings are not understood; read as not dismissed.");
                return false;
            }
            catch (Exception exception) when (JsonLanguageSettingsStore.IsFileSystemFailure(exception))
            {
                _logger.LogWarning(
                    "Onboarding settings could not be read ({Type}); read as not dismissed.",
                    exception.GetType().Name);
                return false;
            }
        }
    }

    public bool TryWriteDismissed()
    {
        lock (_sync)
        {
            try
            {
                WriteAtomically(Render());
                return true;
            }
            catch (Exception exception) when (JsonLanguageSettingsStore.IsFileSystemFailure(exception))
            {
                _logger.LogWarning(
                    "Onboarding settings could not be saved ({Type}); the welcome screen is dismissed for this session only.",
                    exception.GetType().Name);
                return false;
            }
        }
    }

    /// <summary>The file bytes a save writes.</summary>
    internal static byte[] Render() =>
        JsonSerializer.SerializeToUtf8Bytes(
            new OnboardingSettingsDocument { SchemaVersion = SchemaVersion, Dismissed = true },
            SerializerOptions);

    /// <summary>True only when <paramref name="bytes"/> are exactly a dismissal record this schema understands.</summary>
    internal static bool Parse(byte[]? bytes)
    {
        if (bytes is null || bytes.Length > MaxFileBytes)
        {
            return false;
        }

        OnboardingSettingsDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<OnboardingSettingsDocument>(bytes, SerializerOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        return document is { SchemaVersion: SchemaVersion, Dismissed: true };
    }

    private void WriteAtomically(byte[] content)
    {
        var directory = Path.GetDirectoryName(_storageOptions.FilePath)
            ?? throw new IOException("The onboarding settings path has no directory.");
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

    private sealed record OnboardingSettingsDocument
    {
        public int? SchemaVersion { get; init; }

        public bool? Dismissed { get; init; }
    }
}
