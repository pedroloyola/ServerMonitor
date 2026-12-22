using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ServerMonitor.App.Services;
using ServerMonitor.Core.Enums;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-16: <c>alert-state.json</c> on a per-test temp folder (never the real <c>%LOCALAPPDATA%\ServerMonitor</c>).
/// Strict reading where anything not exactly understood is empty (fail safe: at worst an ongoing problem alerts once
/// more, the app always starts, never a throw), and an atomic write that reports failure instead of throwing.
/// </summary>
public sealed class JsonAlertStateStoreTests : IDisposable
{
    private static readonly Guid First = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset At = new(2026, 8, 25, 12, 0, 0, TimeSpan.Zero);

    private const string Valid =
        """{"schemaVersion":1,"problems":[{"serverId":"11111111-1111-1111-1111-111111111111","health":"offline","notifiedAtUtc":"2026-08-25T12:00:00+00:00"}]}""";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sm-alert-state-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_directory, "alert-state.json");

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
    public void NoFile_ReadsAsEmpty_AndCreatesNothing()
    {
        Assert.Empty(Store().Read());
        Assert.False(Directory.Exists(_directory));
    }

    [Fact]
    public void AWrite_RoundTrips_AndCreatesTheFolder_WithNoTemporaryLeftBehind()
    {
        NotifiedProblem[] problems =
        [
            new(Second, ServerHealth.Critical, At.AddMinutes(1)),
            new(First, ServerHealth.Offline, At)
        ];

        Assert.True(Store().TryWrite(problems));

        Assert.Equal(problems.OrderBy(problem => problem.ServerId), Store().Read());
        Assert.False(File.Exists(FilePath + ".tmp"));
        Assert.Equal(["alert-state.json"], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public void AnEmptyWrite_ReplacesEveryRecord()
    {
        Assert.True(Store().TryWrite([new(First, ServerHealth.Offline, At)]));

        Assert.True(Store().TryWrite([]));

        Assert.Empty(Store().Read());
    }

    [Fact]
    public void TheFile_HoldsAServerIdTheProblemAndTheTimeOnly()
    {
        Store().TryWrite([new(First, ServerHealth.Offline, At)]);

        using var document = JsonDocument.Parse(File.ReadAllBytes(FilePath));
        Assert.Equal(["schemaVersion", "problems"], document.RootElement.EnumerateObject().Select(property => property.Name));
        var entry = Assert.Single(document.RootElement.GetProperty("problems").EnumerateArray());
        Assert.Equal(["serverId", "health", "notifiedAtUtc"], entry.EnumerateObject().Select(property => property.Name));
        Assert.Equal(First.ToString(), entry.GetProperty("serverId").GetString());
        Assert.Equal("offline", entry.GetProperty("health").GetString());
        Assert.Equal(At, entry.GetProperty("notifiedAtUtc").GetDateTimeOffset());
    }

    [Fact]
    public void OnlyOfflineAndCritical_AreWritten_EachIdOnce()
    {
        Store().TryWrite(
        [
            new(First, ServerHealth.Healthy, At),
            new(Second, ServerHealth.Warning, At),
            new(Second, ServerHealth.Unknown, At),
            new(Guid.Empty, ServerHealth.Offline, At),
            new(First, ServerHealth.Critical, At)
        ]);

        Assert.Equal([new NotifiedProblem(First, ServerHealth.Critical, At)], Store().Read());
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"schemaVersion":1}""")]
    [InlineData("""{"problems":[]}""")]
    [InlineData("""{"schemaVersion":2,"problems":[]}""")]
    [InlineData("""{"schemaVersion":"1","problems":[]}""")]
    [InlineData("""{"schemaVersion":1,"problems":null}""")]
    [InlineData("""{"schemaVersion":1,"problems":[null]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[],"extra":true}""")]
    [InlineData("""{"SchemaVersion":1,"problems":[]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"11111111-1111-1111-1111-111111111111","health":"offline","notifiedAtUtc":"2026-08-25T12:00:00+00:00","host":"10.0.0.2"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"11111111-1111-1111-1111-111111111111","health":"healthy","notifiedAtUtc":"2026-08-25T12:00:00+00:00"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"11111111-1111-1111-1111-111111111111","health":"Offline","notifiedAtUtc":"2026-08-25T12:00:00+00:00"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"11111111-1111-1111-1111-111111111111","health":3,"notifiedAtUtc":"2026-08-25T12:00:00+00:00"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"11111111-1111-1111-1111-111111111111","notifiedAtUtc":"2026-08-25T12:00:00+00:00"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"11111111-1111-1111-1111-111111111111","health":"offline"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"health":"offline","notifiedAtUtc":"2026-08-25T12:00:00+00:00"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"00000000-0000-0000-0000-000000000000","health":"offline","notifiedAtUtc":"2026-08-25T12:00:00+00:00"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"not-a-guid","health":"offline","notifiedAtUtc":"2026-08-25T12:00:00+00:00"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"11111111-1111-1111-1111-111111111111","health":"offline","notifiedAtUtc":"yesterday"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[{"serverId":"11111111-1111-1111-1111-111111111111","health":"offline","notifiedAtUtc":"2026-08-25T12:00:00+00:00"},{"serverId":"11111111-1111-1111-1111-111111111111","health":"critical","notifiedAtUtc":"2026-08-25T12:00:00+00:00"}]}""")]
    [InlineData("""{"schemaVersion":1,"problems":[]""")]
    public void AnythingNotExactlyUnderstood_ReadsAsEmpty_WithoutThrowing(string content)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, content, new UTF8Encoding(false));

        Assert.Empty(Store().Read());
        Assert.Null(JsonAlertStateStore.Parse(Encoding.UTF8.GetBytes(content)));
    }

    [Fact]
    public void TheValidShape_IsWhatTheRejectionsAreMeasuredAgainst()
    {
        // Anti-vacuity for the rejection theory: the same document, exactly right, reads - also as the store writes it.
        Assert.Equal([new NotifiedProblem(First, ServerHealth.Offline, At)], JsonAlertStateStore.Parse(Encoding.UTF8.GetBytes(Valid)));
        Assert.Equal(
            [new NotifiedProblem(First, ServerHealth.Critical, At)],
            JsonAlertStateStore.Parse(JsonAlertStateStore.Render([new(First, ServerHealth.Critical, At)])));
        Assert.Equal([], JsonAlertStateStore.Parse(Encoding.UTF8.GetBytes("""{"schemaVersion":1,"problems":[]}""")));
        Assert.Null(JsonAlertStateStore.Parse(null));
    }

    [Fact]
    public void AnOversizedFile_ReadsAsEmpty_EvenWhenItsPrefixIsValid()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, Valid + new string(' ', JsonAlertStateStore.MaxFileBytes), new UTF8Encoding(false));

        Assert.Empty(Store().Read());
        Assert.Null(JsonAlertStateStore.Parse(File.ReadAllBytes(FilePath)));
    }

    [Fact]
    public void AnUnreadablePath_ReadsAsEmpty_AndAWriteReportsFailure_NeverThrows()
    {
        var log = new RecordingLogger();
        var store = new JsonAlertStateStore(new AlertStateStorageOptions { FilePath = Path.Combine(_directory, "bad\0name.json") }, log);

        Assert.Empty(store.Read());
        Assert.False(store.TryWrite([new(First, ServerHealth.Offline, At)]));
        Assert.NotEmpty(log.Messages);
        Assert.All(log.Messages, message => Assert.DoesNotContain("bad", message));
    }

    [Fact]
    public void AFolderWhereTheFileShouldBe_ReadsAsEmpty_AndAWriteReportsFailure()
    {
        Directory.CreateDirectory(FilePath);

        Assert.Empty(Store().Read());
        Assert.False(Store().TryWrite([new(First, ServerHealth.Offline, At)]));
        Assert.True(Directory.Exists(FilePath));
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void ASaveInterruptedBeforeTheReplace_KeepsTheOldRecordsAndNoPartialFile()
    {
        Assert.True(Store().TryWrite([new(First, ServerHealth.Offline, At)]));
        string? temporary = null;
        var store = Store(beforeReplace: path =>
        {
            temporary = path;
            Assert.Equal(JsonAlertStateStore.Render([new(Second, ServerHealth.Critical, At)]), File.ReadAllBytes(path));
            throw new IOException("simulated interruption before the replace");
        });

        Assert.False(store.TryWrite([new(Second, ServerHealth.Critical, At)]));

        Assert.NotNull(temporary);  // the save really reached the replace point
        Assert.False(File.Exists(temporary));
        Assert.Equal([new NotifiedProblem(First, ServerHealth.Offline, At)], Store().Read());
    }

    private JsonAlertStateStore Store(Action<string>? beforeReplace = null) =>
        new(new AlertStateStorageOptions { FilePath = FilePath }, NullLogger<JsonAlertStateStore>.Instance, beforeReplace);

    private sealed class RecordingLogger : ILogger<JsonAlertStateStore>
    {
        public List<string> Messages { get; } = [];
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
