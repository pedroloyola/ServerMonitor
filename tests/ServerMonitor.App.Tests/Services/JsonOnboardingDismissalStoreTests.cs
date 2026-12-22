using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ServerMonitor.App.Services;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-66: <c>onboarding-settings.json</c> on a per-test temp folder (never the real <c>%LOCALAPPDATA%\ServerMonitor</c>).
/// Strict reading where anything not exactly a dismissal record is "not dismissed" (fail safe: the welcome screen may
/// show, the app always starts, never a throw), and an atomic write that reports failure instead of throwing.
/// </summary>
public sealed class JsonOnboardingDismissalStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sm-onboarding-settings-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_directory, "onboarding-settings.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void NoFile_ReadsAsNotDismissed_AndCreatesNothing()
    {
        Assert.False(Store().ReadDismissed());
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void AWrite_RoundTrips_AndCreatesTheFolder_WithNoTemporaryLeftBehind()
    {
        Assert.True(Store().TryWriteDismissed());

        Assert.True(Store().ReadDismissed());
        Assert.False(File.Exists(FilePath + ".tmp"));
        Assert.Equal(["onboarding-settings.json"], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public void ASecondWrite_KeepsTheSameRecord()
    {
        Assert.True(Store().TryWriteDismissed());
        var first = File.ReadAllBytes(FilePath);

        Assert.True(Store().TryWriteDismissed());

        Assert.Equal(first, File.ReadAllBytes(FilePath));
        Assert.True(Store().ReadDismissed());
    }

    [Fact]
    public void TheFile_HoldsTheSchemaVersionAndTheFlagOnly()
    {
        Store().TryWriteDismissed();

        using var document = JsonDocument.Parse(File.ReadAllBytes(FilePath));
        var names = document.RootElement.EnumerateObject().Select(property => property.Name).ToList();
        Assert.Equal(["schemaVersion", "dismissed"], names);
        Assert.Equal(JsonOnboardingDismissalStore.SchemaVersion, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.True(document.RootElement.GetProperty("dismissed").GetBoolean());
        Assert.True(File.ReadAllBytes(FilePath).Length < 100);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"dismissed":true}""")]
    [InlineData("""{"schemaVersion":1,"dismissed":false}""")]
    [InlineData("""{"schemaVersion":1,"dismissed":null}""")]
    [InlineData("""{"schemaVersion":1,"dismissed":"true"}""")]
    [InlineData("""{"schemaVersion":1,"dismissed":1}""")]
    [InlineData("""{"schemaVersion":1,"dismissed":true,"extra":true}""")]
    [InlineData("""{"schemaVersion":1,"dismissed":true,"server":"10.0.0.2"}""")]
    [InlineData("""{"SchemaVersion":1,"Dismissed":true}""")]
    [InlineData("""{"schemaVersion":1,"Dismissed":true}""")]
    [InlineData("""{"schemaVersion":"1","dismissed":true}""")]
    [InlineData("""{"schemaVersion":1.0,"dismissed":true}""")]
    [InlineData("""{"schemaVersion":2,"dismissed":true}""")]
    [InlineData("""{"schemaVersion":0,"dismissed":true}""")]
    [InlineData("""{"schemaVersion":1,"dismissed":true""")]
    public void AnythingNotExactlyUnderstood_ReadsAsNotDismissed_WithoutThrowing(string content)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, content, new UTF8Encoding(false));

        Assert.False(Store().ReadDismissed());
        Assert.False(JsonOnboardingDismissalStore.Parse(Encoding.UTF8.GetBytes(content)));
    }

    [Fact]
    public void TheValidShape_IsWhatTheRejectionsAreMeasuredAgainst()
    {
        // Anti-vacuity for the rejection theory: the same document, exactly right, does read as dismissed - also
        // indented, as the store writes it, and in either property order.
        Assert.True(JsonOnboardingDismissalStore.Parse(Encoding.UTF8.GetBytes("""{"schemaVersion":1,"dismissed":true}""")));
        Assert.True(JsonOnboardingDismissalStore.Parse(Encoding.UTF8.GetBytes("""{"dismissed":true,"schemaVersion":1}""")));
        Assert.True(JsonOnboardingDismissalStore.Parse(JsonOnboardingDismissalStore.Render()));
        Assert.False(JsonOnboardingDismissalStore.Parse(null));
    }

    [Fact]
    public void AnOversizedFile_ReadsAsNotDismissed_EvenWhenItsPrefixIsValid()
    {
        Directory.CreateDirectory(_directory);
        var padding = new string(' ', JsonOnboardingDismissalStore.MaxFileBytes);
        File.WriteAllText(FilePath, """{"schemaVersion":1,"dismissed":true}""" + padding, new UTF8Encoding(false));

        Assert.False(Store().ReadDismissed());
        Assert.False(JsonOnboardingDismissalStore.Parse(File.ReadAllBytes(FilePath)));
    }

    [Fact]
    public void AnUnreadablePath_ReadsAsNotDismissed_AndAWriteReportsFailure_NeverThrows()
    {
        var log = new RecordingLogger();
        var store = new JsonOnboardingDismissalStore(
            new OnboardingSettingsStorageOptions { FilePath = Path.Combine(_directory, "bad\0name.json") }, log);

        Assert.False(store.ReadDismissed());
        Assert.False(store.TryWriteDismissed());
        Assert.NotEmpty(log.Messages);
        Assert.All(log.Messages, message => Assert.DoesNotContain("bad", message));
    }

    [Fact]
    public void AFolderWhereTheFileShouldBe_ReadsAsNotDismissed_AndAWriteReportsFailure()
    {
        // An unwritable target on every OS: the file's own path is a directory.
        Directory.CreateDirectory(FilePath);

        Assert.False(Store().ReadDismissed());
        Assert.False(Store().TryWriteDismissed());
        Assert.True(Directory.Exists(FilePath));
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void AWriteThatCannotReplaceTheFile_ReportsFailure_AndLeavesNoTemporary()
    {
        // The file is held open without sharing (a backup tool, an antivirus scan): on Windows the replace fails.
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, """{"schemaVersion":1,"dismissed":false}""", new UTF8Encoding(false));
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(Store().TryWriteDismissed());
        }

        Assert.False(Store().ReadDismissed());
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    // ---- Atomic replace --------------------------------------------------------------------------------------------

    [Fact]
    public void ASaveInterruptedBeforeTheReplace_LeavesNoRecordAndNoPartialFile()
    {
        string? temporary = null;
        var store = Store(beforeReplace: path =>
        {
            temporary = path;
            // The new record is complete in the temporary file, and the real file does not exist yet.
            Assert.Equal(JsonOnboardingDismissalStore.Render(), File.ReadAllBytes(path));
            Assert.False(File.Exists(FilePath));
            throw new IOException("simulated interruption before the replace");
        });

        Assert.False(store.TryWriteDismissed());

        Assert.NotNull(temporary); // the save really reached the replace point
        Assert.False(File.Exists(temporary));
        Assert.False(File.Exists(FilePath));
        Assert.False(Store().ReadDismissed());
    }

    [Fact]
    public void AReadDuringASave_WaitsForIt_AndSeesTheNewRecord()
    {
        // ReadDismissed and TryWriteDismissed share one lock. The writer is held at the replace point by a gate: a read
        // started meanwhile must not complete until the save does, and then sees the record. The short wait below can
        // only make a broken lock harder to catch, never fail a correct one; a gate that expires is reported as such.
        var gateTimeout = TimeSpan.FromMinutes(5);
        using var atReplace = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var gateExpired = false;
        var store = Store(beforeReplace: _ =>
        {
            atReplace.Set();
            gateExpired = !release.Wait(gateTimeout);
        });

        Task<bool> write;
        Task<bool> read;
        bool completedWhileHeld;
        try
        {
            write = Task.Run(store.TryWriteDismissed);
            Assert.True(atReplace.Wait(gateTimeout), "The writer never reached the replace point.");
            read = Task.Run(store.ReadDismissed);
            completedWhileHeld = read.Wait(TimeSpan.FromMilliseconds(200));
        }
        finally
        {
            release.Set();
        }

        Assert.True(write.Wait(gateTimeout), "The save did not finish after the gate was released.");
        Assert.True(read.Wait(gateTimeout), "The read did not finish after the save.");
        Assert.False(gateExpired, "The gate expired before the test released it (runner stall); the result says nothing about the lock.");
        Assert.True(write.Result, "The save reported failure.");
        Assert.False(completedWhileHeld, "A read completed while a save held the lock.");
        Assert.True(read.Result);
    }

    private JsonOnboardingDismissalStore Store(Action<string>? beforeReplace = null) =>
        new(new OnboardingSettingsStorageOptions { FilePath = FilePath }, NullLogger<JsonOnboardingDismissalStore>.Instance, beforeReplace);

    private sealed class RecordingLogger : ILogger<JsonOnboardingDismissalStore>
    {
        public List<string> Messages { get; } = [];
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
