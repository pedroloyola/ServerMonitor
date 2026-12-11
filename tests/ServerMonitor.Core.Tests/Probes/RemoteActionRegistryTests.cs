using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Probes;

namespace ServerMonitor.Core.Tests.Probes;

/// <summary>
/// Remote actions are read once at start and only kept when every rule holds: the script is one line that stays one literal word inside
/// <c>sh -c '...'</c>, the payload is bounded and copied, and limits stay within <see cref="RemoteActionLimits"/>.
/// </summary>
public sealed class RemoteActionRegistryTests
{
    private const string Script = "d=\"$HOME/.example\"; mkdir -p \"$d\" && cat > \"$d/file.new\" && echo done";

    [Fact]
    public void A_valid_action_is_kept_with_the_values_read_at_start()
    {
        var registry = new RemoteActionRegistry([new Action("tool.install", payload: [1, 2, 3])]);

        Assert.Equal(1, registry.Count);
        Assert.Empty(registry.Rejected);
        Assert.True(registry.TryGet("tool.install", out var registration));
        Assert.Equal(ServerOperatingSystem.Linux, registration.OperatingSystem);
        Assert.Equal(Script, registration.Command);
        Assert.Equal(new byte[] { 1, 2, 3 }, registration.Payload.ToArray());
        Assert.Equal(1024, registration.OutputLimitBytes);
        Assert.Equal(TimeSpan.FromSeconds(60), registration.Timeout);
    }

    [Fact]
    public void An_empty_list_registers_nothing()
    {
        var registry = new RemoteActionRegistry([]);

        Assert.Equal(0, registry.Count);
        Assert.Empty(registry.Rejected);
        Assert.False(registry.TryGet("tool.install", out _));
        Assert.False(registry.TryGet(null, out _));
    }

    private const string QuoteOrBackslash = "its script has a single quote, a backslash or an exclamation mark";
    private const string ControlCharacter = "its script is not one line or has a control character";
    private const string EmptyOrTooLong = "its script is empty or too long";

    public static readonly TheoryData<string, string> BadScripts = new()
    {
        { "echo 'quoted'", QuoteOrBackslash },
        { "echo a\\nb", QuoteOrBackslash },
        { "test -f x || echo missing!", QuoteOrBackslash },
        { "echo a\necho b", ControlCharacter },
        { "echo a\n", ControlCharacter },
        { "echo a\r\necho b", ControlCharacter },
        { "echo a\techo b", ControlCharacter },
        { "echo a\u2028echo b", ControlCharacter },
        { "echo \u001b[31m", ControlCharacter },
        { "echo a\0b", ControlCharacter },
        { "", EmptyOrTooLong },
        { "   \n ", EmptyOrTooLong },
        { new string('x', RemoteProbeLimits.MaxCommandLength + 1), EmptyOrTooLong },
    };

    [Theory]
    [MemberData(nameof(BadScripts))]
    public void A_script_that_breaks_a_rule_is_left_out_without_echoing_it(string script, string expected)
    {
        var registry = new RemoteActionRegistry([new Action("tool.install", command: script)]);

        Assert.Equal(0, registry.Count);
        Assert.Equal($"action #0: {expected}", Assert.Single(registry.Rejected));
        Assert.Equal(expected, RemoteActionRegistry.ValidateScript(script));
    }

    [Fact]
    public void A_script_at_the_length_limit_is_kept()
    {
        var script = new string('x', RemoteProbeLimits.MaxCommandLength);

        Assert.Equal(1, new RemoteActionRegistry([new Action("tool.install", command: script)]).Count);
    }

    [Fact]
    public void A_payload_over_4_MiB_is_left_out_and_one_at_4_MiB_is_kept()
    {
        var over = new RemoteActionRegistry([new Action("a", payload: new byte[RemoteActionLimits.MaxPayloadBytes + 1])]);
        var at = new RemoteActionRegistry([new Action("a", payload: new byte[RemoteActionLimits.MaxPayloadBytes])]);

        Assert.Equal(0, over.Count);
        Assert.Contains("payload is too large", Assert.Single(over.Rejected));
        Assert.Equal(1, at.Count);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(RemoteActionLimits.MaxOutputLimitBytes + 1, 60)]
    [InlineData(1024, 0)]
    [InlineData(1024, 121)]
    public void Limits_out_of_range_are_left_out(int limit, int timeoutSeconds)
    {
        var registry = new RemoteActionRegistry(
            [new Action("a", outputLimit: limit, timeout: TimeSpan.FromSeconds(timeoutSeconds))]);

        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void Limits_at_their_maximum_are_kept()
    {
        var registry = new RemoteActionRegistry(
            [new Action("a", outputLimit: RemoteActionLimits.MaxOutputLimitBytes, timeout: RemoteActionLimits.MaxTimeout)]);

        Assert.Equal(1, registry.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Upper")]
    [InlineData(".lead")]
    [InlineData("a b")]
    public void A_bad_id_is_left_out(string id)
    {
        Assert.Equal(0, new RemoteActionRegistry([new Action(id)]).Count);
    }

    [Theory]
    [InlineData(ServerOperatingSystem.Auto)]
    [InlineData(ServerOperatingSystem.Unknown)]
    public void An_action_must_name_Linux_or_macOS(ServerOperatingSystem operatingSystem)
    {
        Assert.Equal(0, new RemoteActionRegistry([new Action("a", operatingSystem: operatingSystem)]).Count);
    }

    [Fact]
    public void A_duplicate_id_keeps_the_first_and_names_the_second_by_position()
    {
        var registry = new RemoteActionRegistry([new Action("a"), null!, new Action("a")]);

        Assert.Equal(1, registry.Count);
        Assert.Equal(["action #1: it is null", "action #2: another action already has its id"], registry.Rejected);
    }

    [Fact]
    public void An_action_that_throws_while_read_is_left_out()
    {
        var registry = new RemoteActionRegistry([new ThrowingAction()]);

        Assert.Equal("action #0: reading it threw InvalidOperationException", Assert.Single(registry.Rejected));
    }

    [Fact]
    public void Every_property_is_read_once_and_the_payload_is_copied()
    {
        var bytes = new byte[] { 7, 7, 7 };
        var action = new CountingAction(bytes);

        var registry = new RemoteActionRegistry([action]);
        bytes[0] = 9;
        action.CommandText = "echo changed";

        Assert.True(registry.TryGet("counted", out var registration));
        Assert.Equal(new byte[] { 7, 7, 7 }, registration.Payload.ToArray());
        Assert.Equal("echo once", registration.Command);
        Assert.Equal(1, action.CommandReads);
        Assert.Equal(1, action.PayloadReads);
    }

    [Fact]
    public void ToString_never_carries_the_script_or_the_payload()
    {
        var registry = new RemoteActionRegistry([new Action("tool.install", payload: "SECRETBYTES"u8.ToArray())]);
        Assert.True(registry.TryGet("tool.install", out var registration));

        var text = registration.ToString();

        Assert.Equal("RemoteActionRegistration { Id = tool.install, OperatingSystem = Linux, PayloadBytes = 11 }", text);
    }

    private sealed class Action(
        string id,
        string command = Script,
        byte[]? payload = null,
        int outputLimit = 1024,
        TimeSpan? timeout = null,
        ServerOperatingSystem operatingSystem = ServerOperatingSystem.Linux) : IRemoteAction
    {
        public string Id => id;

        public ServerOperatingSystem OperatingSystem => operatingSystem;

        public string Command => command;

        public ReadOnlyMemory<byte> Payload => payload ?? [];

        public int OutputLimitBytes => outputLimit;

        public TimeSpan Timeout => timeout ?? TimeSpan.FromSeconds(60);
    }

    private sealed class ThrowingAction : IRemoteAction
    {
        public string Id => "a";

        public ServerOperatingSystem OperatingSystem => ServerOperatingSystem.Linux;

        public string Command => throw new InvalidOperationException("no");

        public ReadOnlyMemory<byte> Payload => default;

        public int OutputLimitBytes => 1;

        public TimeSpan Timeout => TimeSpan.FromSeconds(1);
    }

    private sealed class CountingAction(byte[] bytes) : IRemoteAction
    {
        public string CommandText { get; set; } = "echo once";

        public int CommandReads { get; private set; }

        public int PayloadReads { get; private set; }

        public string Id => "counted";

        public ServerOperatingSystem OperatingSystem => ServerOperatingSystem.Linux;

        public string Command
        {
            get
            {
                CommandReads++;
                return CommandText;
            }
        }

        public ReadOnlyMemory<byte> Payload
        {
            get
            {
                PayloadReads++;
                return bytes;
            }
        }

        public int OutputLimitBytes => 1;

        public TimeSpan Timeout => TimeSpan.FromSeconds(1);
    }
}
