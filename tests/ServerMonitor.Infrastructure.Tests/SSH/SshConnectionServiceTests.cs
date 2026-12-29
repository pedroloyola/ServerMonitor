using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Interfaces;
using ServerMonitor.Core.Models;
using ServerMonitor.Core.Security;
using ServerMonitor.Infrastructure.Collectors;
using ServerMonitor.Infrastructure.Collectors.Linux;
using ServerMonitor.Infrastructure.Collectors.MacOS;
using ServerMonitor.Infrastructure.Collectors.Workloads;
using ServerMonitor.Infrastructure.SSH;

namespace ServerMonitor.Infrastructure.Tests.SSH;

public sealed class SshConnectionServiceTests
{
    [Fact]
    public async Task Unknown_host_is_returned_without_loading_credentials()
    {
        var fixture = new Fixture();
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.HostKeyMismatch));

        var result = await fixture.Service.TestConnectionAsync(Request());

        Assert.Equal(ServerConnectionState.HostKeyUnknown, result.State);
        Assert.Equal(SshConnectionErrorCode.HostKeyUnknown, result.ErrorCode);
        Assert.Equal(Identity(1), result.PresentedHostKey);
        Assert.Equal(0, fixture.Credentials.ReadCount);
        Assert.Equal(1, fixture.Factory.ProbeCount);
        Assert.Equal(0, fixture.Factory.AuthenticatedCount);
    }

    [Fact]
    public async Task Changed_host_key_is_blocked_before_credentials_are_loaded()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Factory.Enqueue(new FakeSession(Identity(2), SshConnectionErrorCode.HostKeyMismatch));

        var result = await fixture.Service.ConnectAsync(Request());

        Assert.Equal(ServerConnectionState.HostKeyMismatch, result.State);
        Assert.Equal(SshConnectionErrorCode.HostKeyMismatch, result.ErrorCode);
        Assert.Equal(0, fixture.Credentials.ReadCount);
        Assert.Equal(0, fixture.Factory.AuthenticatedCount);
    }

    [Fact]
    public async Task Matching_host_key_loads_password_only_after_probe()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "correct horse battery staple";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None));

        var result = await fixture.Service.ConnectAsync(Request());

        Assert.True(result.IsSuccess);
        Assert.Equal(1, fixture.Credentials.ReadCount);
        Assert.Equal(ServerCredentialKind.Password, fixture.Credentials.LastReference?.Kind);
        Assert.Equal("correct horse battery staple", fixture.Factory.Password);
        Assert.Equal(new[] { "probe", "password" }, fixture.Factory.Calls);
    }

    /// <summary>
    /// UI.7B (Cortex R-15): the editor's Test of a saved server sends no override, so the service READS the saved
    /// credential - once, after the probe - and never writes or deletes one. (The only write a read can cause is the
    /// legacy-target migration inside <c>WindowsCredentialStore.ReadAsync</c> itself, never an
    /// <see cref="IServerCredentialStore.WriteAsync"/>; it has its own tests.)
    /// </summary>
    [Theory]
    [InlineData(AuthenticationMethod.Password)]
    [InlineData(AuthenticationMethod.SshKey)]
    public async Task R15_a_test_with_the_saved_secret_and_no_override_only_reads_it(AuthenticationMethod authentication)
    {
        var keyPath = Path.GetTempFileName();
        try
        {
            var fixture = new Fixture
            {
                TrustedHostKey = Trusted(Identity(1))
            };
            fixture.Credentials.Secret = "saved secret";
            fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
            fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None));

            var result = await fixture.Service.TestConnectionAsync(Request(server => server with
            {
                AuthenticationMethod = authentication,
                PrivateKeyPath = authentication == AuthenticationMethod.SshKey ? keyPath : null
            }));

            Assert.True(result.IsSuccess);
            Assert.Equal(1, fixture.Credentials.ReadCount);
            Assert.Equal(0, fixture.Credentials.WriteCount);
            Assert.Equal(0, fixture.Credentials.DeleteCount);
        }
        finally
        {
            File.Delete(keyPath);
        }
    }

    [Fact]
    public async Task R15_a_test_with_a_typed_override_never_touches_the_store()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "saved secret";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None));
        using var typed = new SecretValue("typed secret");

        var request = Request();
        var result = await fixture.Service.TestConnectionAsync(new SshConnectionRequest
        {
            Server = request.Server,
            Timeout = request.Timeout,
            CredentialOverride = typed
        });

        Assert.True(result.IsSuccess);
        Assert.Equal("typed secret", fixture.Factory.Password);
        Assert.Equal(0, fixture.Credentials.ReadCount);
        Assert.Equal(0, fixture.Credentials.WriteCount);
        Assert.Equal(0, fixture.Credentials.DeleteCount);
    }

    [Fact]
    public async Task Key_change_between_probe_and_authentication_is_blocked()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "secret";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(2), SshConnectionErrorCode.HostKeyMismatch));

        var result = await fixture.Service.ConnectAsync(Request());

        Assert.Equal(ServerConnectionState.HostKeyMismatch, result.State);
        Assert.Equal(SshConnectionErrorCode.HostKeyMismatch, result.ErrorCode);
    }

    [Fact]
    public async Task Unencrypted_private_key_does_not_require_a_secret()
    {
        var keyPath = Path.GetTempFileName();
        try
        {
            var fixture = new Fixture
            {
                TrustedHostKey = Trusted(Identity(1))
            };
            fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
            fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None));

            var request = Request(server => server with
            {
                AuthenticationMethod = AuthenticationMethod.SshKey,
                PrivateKeyPath = keyPath,
                CredentialReferenceId = null
            });

            var result = await fixture.Service.ConnectAsync(request);

            Assert.True(result.IsSuccess);
            Assert.Equal(0, fixture.Credentials.ReadCount);
            Assert.Equal(keyPath, fixture.Factory.PrivateKeyPath);
            Assert.Null(fixture.Factory.Passphrase);
        }
        finally
        {
            File.Delete(keyPath);
        }
    }

    [Fact]
    public async Task Private_key_passphrase_uses_its_credential_kind()
    {
        var keyPath = Path.GetTempFileName();
        try
        {
            var fixture = new Fixture
            {
                TrustedHostKey = Trusted(Identity(1))
            };
            fixture.Credentials.Secret = "key passphrase";
            fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
            fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None));

            var result = await fixture.Service.ConnectAsync(Request(server => server with
            {
                AuthenticationMethod = AuthenticationMethod.SshKey,
                PrivateKeyPath = keyPath
            }));

            Assert.True(result.IsSuccess);
            Assert.Equal(ServerCredentialKind.PrivateKeyPassphrase, fixture.Credentials.LastReference?.Kind);
            Assert.Equal("key passphrase", fixture.Factory.Passphrase);
        }
        finally
        {
            File.Delete(keyPath);
        }
    }

    [Fact]
    public async Task Detect_operating_system_uses_the_dedicated_session_operation()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(
            Identity(1),
            SshConnectionErrorCode.None,
            ServerOperatingSystem.Linux));

        var result = await fixture.Service.DetectOperatingSystemAsync(Request());

        Assert.True(result.IsSuccess);
        Assert.Equal(ServerOperatingSystem.Linux, result.DetectedOperatingSystem);
        Assert.True(fixture.Factory.LastSession!.DetectWasCalled);
    }

    [Fact]
    public async Task Invalid_request_does_not_create_a_session()
    {
        var fixture = new Fixture();
        var request = Request(server => server with { Host = " " });

        var result = await fixture.Service.ConnectAsync(request);

        Assert.Equal(SshConnectionErrorCode.InvalidConfiguration, result.ErrorCode);
        Assert.Empty(fixture.Factory.Calls);
        Assert.Equal(0, fixture.Credentials.ReadCount);
    }

    [Fact]
    public async Task Routed_server_is_never_dialled_direct_and_goes_through_the_tunnel()
    {
        // Everything a DIRECT dial needs is present and would succeed (FakeTrustStore trusts EVERY endpoint,
        // including the target's bare host:port): the route must still win. The ONLY target dials are through
        // the tunnel; the direct factory only ever probes the jump host.
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        var request = Request(server => server with
        {
            Route = new ServerRoute
            {
                Jump = new JumpHop
                {
                    Host = "bastion.example",
                    Username = "jump",
                    AuthenticationMethod = AuthenticationMethod.Password,
                    CredentialReferenceId = Guid.NewGuid()
                }
            }
        });

        var operations = new Func<Task<SshConnectionResult>>[]
        {
            () => fixture.Service.ConnectAsync(request),
            () => fixture.Service.TestConnectionAsync(request),
            async () => (await fixture.Service.CollectAsync(request.Server, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2))).ConnectionResult
        };
        foreach (var operation in operations)
        {
            // Jump probe presents the (trusted) key; through the tunnel the target presents an UNKNOWN key.
            fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
            fixture.Tunnels.EnqueueTarget(new SshRoutedTestDoubles.Session(Identity(9), SshConnectionErrorCode.AuthenticationFailed));

            var result = await operation();

            Assert.Equal(SshConnectionErrorCode.RoutedHostKeyUnknown, result.ErrorCode);
            Assert.Equal(SshHostKeyHop.Target, result.HostKeyHop);
        }

        Assert.Equal(["jump-probe", "jump-probe", "jump-probe"], fixture.Factory.Calls);
        Assert.Equal(3, fixture.Tunnels.Created.Count);
        Assert.All(fixture.Tunnels.Created, tunnel => Assert.True(tunnel.Disposed));
    }

    [Fact]
    public async Task Invalid_route_fails_closed_without_any_dial()
    {
        var fixture = new Fixture { TrustedHostKey = Trusted(Identity(1)) };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None));
        var request = Request(server => server with { Route = new ServerRoute { Jump = null } });

        var result = await fixture.Service.ConnectAsync(request);

        Assert.Equal(SshConnectionErrorCode.InvalidConfiguration, result.ErrorCode);
        Assert.Empty(fixture.Factory.Calls);
        Assert.Empty(fixture.Tunnels.Created);
        Assert.Equal(0, fixture.Credentials.ReadCount);
    }

    [Fact]
    public void Every_error_code_has_an_explicit_state_and_only_host_key_codes_open_a_trust_panel()
    {
        HashSet<SshConnectionErrorCode> trustCodes =
        [
            SshConnectionErrorCode.HostKeyUnknown, SshConnectionErrorCode.HostKeyMismatch,
            SshConnectionErrorCode.JumpHostKeyUnknown, SshConnectionErrorCode.JumpHostKeyMismatch,
            SshConnectionErrorCode.RoutedHostKeyUnknown, SshConnectionErrorCode.RoutedHostKeyMismatch
        ];
        foreach (var code in Enum.GetValues<SshConnectionErrorCode>())
        {
            var state = SshConnectionService.ToState(code);
            Assert.Equal(
                trustCodes.Contains(code),
                state is ServerConnectionState.HostKeyUnknown or ServerConnectionState.HostKeyMismatch);
        }

        // M14.4b-2: jump/routed key codes open the trust panel; the result's HostKeyHop picks the store.
        Assert.Equal(ServerConnectionState.AuthenticationFailed, SshConnectionService.ToState(SshConnectionErrorCode.JumpAuthenticationFailed));
        Assert.Equal(ServerConnectionState.HostKeyUnknown, SshConnectionService.ToState(SshConnectionErrorCode.JumpHostKeyUnknown));
        Assert.Equal(ServerConnectionState.HostKeyMismatch, SshConnectionService.ToState(SshConnectionErrorCode.JumpHostKeyMismatch));
        Assert.Equal(ServerConnectionState.Error, SshConnectionService.ToState(SshConnectionErrorCode.JumpCredentialUnavailable));
        Assert.Equal(ServerConnectionState.Error, SshConnectionService.ToState(SshConnectionErrorCode.LocalTunnelFailed));
        Assert.Equal(ServerConnectionState.HostKeyUnknown, SshConnectionService.ToState(SshConnectionErrorCode.RoutedHostKeyUnknown));
        Assert.Equal(ServerConnectionState.HostKeyMismatch, SshConnectionService.ToState(SshConnectionErrorCode.RoutedHostKeyMismatch));
        Assert.Equal(ServerConnectionState.Unreachable, SshConnectionService.ToState(SshConnectionErrorCode.JumpConnectionFailed));
        Assert.Equal(ServerConnectionState.Unreachable, SshConnectionService.ToState(SshConnectionErrorCode.TargetUnreachableViaJump));
    }

    [Fact]
    public async Task Excessive_timeout_is_invalid_instead_of_throwing()
    {
        var fixture = new Fixture();

        var result = await fixture.Service.ConnectAsync(Request(timeout: TimeSpan.FromDays(60)));

        Assert.Equal(SshConnectionErrorCode.InvalidConfiguration, result.ErrorCode);
        Assert.Empty(fixture.Factory.Calls);
    }

    [Fact]
    public async Task Missing_password_reference_is_reported_after_host_verification()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));

        var result = await fixture.Service.ConnectAsync(Request(server => server with
        {
            CredentialReferenceId = null
        }));

        Assert.Equal(SshConnectionErrorCode.CredentialNotConfigured, result.ErrorCode);
        Assert.Equal(0, fixture.Credentials.ReadCount);
        Assert.Equal(1, fixture.Factory.ProbeCount);
    }

    [Fact]
    public async Task Missing_private_key_is_reported_without_creating_authenticated_session()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Factory.PrivateKeyException = new FileNotFoundException();
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));

        var result = await fixture.Service.ConnectAsync(Request(server => server with
        {
            AuthenticationMethod = AuthenticationMethod.SshKey,
            PrivateKeyPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}"),
            CredentialReferenceId = null
        }));

        Assert.Equal(SshConnectionErrorCode.PrivateKeyUnavailable, result.ErrorCode);
        Assert.Equal(0, fixture.Factory.AuthenticatedCount);
        Assert.Equal(0, fixture.Credentials.ReadCount);
    }

    [Fact]
    public async Task Caller_cancellation_is_distinct_from_timeout()
    {
        var fixture = new Fixture();
        fixture.Factory.Enqueue(FakeSession.WaitUntilCancelled());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await fixture.Service.ConnectAsync(Request(), cancellation.Token);

        Assert.Equal(SshConnectionErrorCode.Cancelled, result.ErrorCode);
        Assert.Equal(ServerConnectionState.Cancelled, result.State);
    }

    [Fact]
    public async Task Linked_deadline_maps_to_timeout()
    {
        var fixture = new Fixture();
        fixture.Factory.Enqueue(FakeSession.WaitUntilCancelled());

        var result = await fixture.Service.ConnectAsync(Request(timeout: TimeSpan.FromMilliseconds(25)));

        Assert.Equal(SshConnectionErrorCode.ConnectionTimedOut, result.ErrorCode);
        Assert.Equal(ServerConnectionState.TimedOut, result.State);
    }

    [Fact]
    public async Task Logs_never_include_password_or_private_key_path()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "never-log-this-password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));

        await fixture.Service.ConnectAsync(Request());

        var log = string.Join(Environment.NewLine, fixture.Logger.Messages);
        Assert.DoesNotContain("never-log-this-password", log, StringComparison.Ordinal);
        Assert.DoesNotContain(".ssh", log, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Linux_metrics_reuses_trust_then_credentials_and_one_authenticated_session()
    {
        var raw = new LinuxMetricsRawData
        {
            FirstCpuStat = "cpu 1 2 3 4",
            SecondCpuStat = "cpu 2 3 4 5",
            Hostname = "ubuntu"
        };
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, linuxMetrics: raw));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(2));

        Assert.True(result.IsSuccess);
        Assert.Same(raw, result.Data);
        Assert.True(fixture.Factory.LastSession!.CollectWasCalled);
        Assert.Equal(new[] { "probe", "password" }, fixture.Factory.Calls);
        Assert.Equal(1, fixture.Credentials.ReadCount);
    }

    [Fact]
    public async Task Linux_metrics_with_no_remote_sources_is_not_marked_successful()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(
            Identity(1),
            SshConnectionErrorCode.None,
            linuxMetrics: new LinuxMetricsRawData()));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(2));

        Assert.False(result.IsSuccess);
        Assert.True(result.ConnectionResult.IsSuccess);
        Assert.NotNull(result.Data);
    }

    [Fact]
    public async Task Linux_metrics_two_phases_publish_once_and_a_failed_phase_two_is_never_published()
    {
        // M16.1: the session calls back after the built-in commands, then its second phase "fails". The operation
        // returns what it published; the session's own return only closed phase 2.
        var raw = new LinuxMetricsRawData { Hostname = "ubuntu" };
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, linuxMetrics: raw)
        {
            AfterPhaseTwo = result => result with { ErrorCode = SshConnectionErrorCode.Unexpected }
        });
        var published = new List<LinuxMetricsRemoteResult>();

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(2),
            published.Add,
            probes: null);

        var only = Assert.Single(published);
        Assert.True(only.IsSuccess);
        Assert.Same(raw, only.Data);
        Assert.True(result.IsSuccess);
        Assert.Same(only.ConnectionResult, result.ConnectionResult);
        Assert.Equal(1, fixture.Factory.LastSession!.PhasedCalls);
    }

    // SVA-71 PR 2: one collection whose disk list ended with the given status; returns whether its list was paused.
    private static async Task<bool> CollectWithDiskListAsync(Fixture fixture, Server server, DiskListStatus status, bool macOs = false)
    {
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        var session = macOs
            ? new FakeSession(Identity(1), SshConnectionErrorCode.None, macOsMetrics: new MacOsMetricsRawData { Hostname = "mac", DiskListStatus = status })
            : new FakeSession(Identity(1), SshConnectionErrorCode.None, linuxMetrics: new LinuxMetricsRawData { Hostname = "ubuntu", DiskListStatus = status });
        fixture.Factory.Enqueue(session);

        var result = macOs
            ? (await fixture.Service.CollectAsync(server with { OperatingSystem = ServerOperatingSystem.MacOS }, TimeSpan.FromSeconds(2), _ => { }, probes: null)).IsSuccess
            : (await fixture.Service.CollectAsync(server with { OperatingSystem = ServerOperatingSystem.Linux }, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2), _ => { }, probes: null)).IsSuccess;
        Assert.True(result);
        return session.Deadline!.DiskListPaused;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_timed_out_disk_list_is_paused_for_ten_minutes_on_that_server_only(bool macOs)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var fixture = new Fixture(clock) { TrustedHostKey = Trusted(Identity(1)) };
        fixture.Credentials.Secret = "password";
        var server = Request().Server;

        Assert.False(await CollectWithDiskListAsync(fixture, server, DiskListStatus.TimedOut, macOs));
        Assert.True(await CollectWithDiskListAsync(fixture, server, DiskListStatus.Paused, macOs));
        Assert.False(await CollectWithDiskListAsync(fixture, server with { Id = Guid.NewGuid() }, DiskListStatus.Complete, macOs));
        Assert.False(await CollectWithDiskListAsync(fixture, server with { Host = "other.example" }, DiskListStatus.Complete, macOs));
        clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        Assert.True(await CollectWithDiskListAsync(fixture, server, DiskListStatus.Paused, macOs));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(await CollectWithDiskListAsync(fixture, server, DiskListStatus.Complete, macOs));
    }

    [Theory]
    [InlineData(DiskListStatus.Complete)]
    [InlineData(DiskListStatus.Partial)]
    [InlineData(DiskListStatus.Failed)]
    [InlineData(DiskListStatus.Skipped)]
    public async Task Only_a_timeout_pauses_the_disk_list(DiskListStatus status)
    {
        var fixture = new Fixture(new FakeTimeProvider(DateTimeOffset.UnixEpoch)) { TrustedHostKey = Trusted(Identity(1)) };
        fixture.Credentials.Secret = "password";
        var server = Request().Server;

        Assert.False(await CollectWithDiskListAsync(fixture, server, status));
        Assert.False(await CollectWithDiskListAsync(fixture, server, DiskListStatus.Complete));
    }

    [Fact]
    public async Task Linux_metrics_two_phases_failure_never_calls_back()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        var calls = 0;

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(2),
            _ => calls++,
            probes: null);

        Assert.Equal(0, calls);
        Assert.False(result.IsSuccess);
        Assert.False(result.ConnectionResult.IsSuccess);
    }

    [Fact]
    public async Task Linux_metrics_two_phases_with_no_source_answering_never_calls_back()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, linuxMetrics: new LinuxMetricsRawData()));
        var calls = 0;

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(2),
            _ => calls++,
            probes: null);

        Assert.Equal(0, calls);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task Linux_metrics_a_callback_that_throws_still_returns_the_published_result()
    {
        var raw = new LinuxMetricsRawData { Hostname = "ubuntu" };
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, linuxMetrics: raw));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(2),
            _ => throw new InvalidOperationException(),
            probes: null);

        Assert.True(result.IsSuccess);
        Assert.Same(raw, result.Data);
    }

    [Fact]
    public async Task Linux_metrics_unknown_host_never_loads_credentials_or_collects()
    {
        var fixture = new Fixture();
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.HostKeyMismatch));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(2));

        Assert.False(result.IsSuccess);
        Assert.Equal(SshConnectionErrorCode.HostKeyUnknown, result.ConnectionResult.ErrorCode);
        Assert.Null(result.Data);
        Assert.Equal(0, fixture.Credentials.ReadCount);
        Assert.Equal(0, fixture.Factory.AuthenticatedCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5001)]
    public async Task Linux_metrics_rejects_invalid_sample_interval(int milliseconds)
    {
        var fixture = new Fixture();

        var result = await fixture.Service.CollectAsync(
            Request().Server,
            TimeSpan.FromMilliseconds(milliseconds),
            TimeSpan.FromSeconds(2));

        Assert.Equal(SshConnectionErrorCode.InvalidConfiguration, result.ConnectionResult.ErrorCode);
        Assert.Empty(fixture.Factory.Calls);
    }

    [Fact]
    public async Task MacOs_metrics_reuses_trust_then_credentials_and_one_authenticated_session()
    {
        var raw = new MacOsMetricsRawData
        {
            CpuTop = "CPU usage: 3.00% user, 5.00% sys, 92.00% idle",
            Hostname = "mac-mini"
        };
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, macOsMetrics: raw));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.MacOS },
            TimeSpan.FromSeconds(2));

        Assert.True(result.IsSuccess);
        Assert.Same(raw, result.Data);
        Assert.True(fixture.Factory.LastSession!.CollectMacOsWasCalled);
        Assert.Equal(new[] { "probe", "password" }, fixture.Factory.Calls);
        Assert.Equal(1, fixture.Credentials.ReadCount);
    }

    [Fact]
    public async Task MacOs_metrics_with_no_remote_sources_is_not_marked_successful()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(
            Identity(1),
            SshConnectionErrorCode.None,
            macOsMetrics: new MacOsMetricsRawData()));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.MacOS },
            TimeSpan.FromSeconds(2));

        Assert.False(result.IsSuccess);
        Assert.True(result.ConnectionResult.IsSuccess);
        Assert.NotNull(result.Data);
    }

    // ---------------------------------------------------------------- M16.1: a load-only answer counts

    [Fact]
    public void A_load_average_alone_counts_as_a_source_on_each_platform()
    {
        // Pins the LoadAverage line of both HasAnySource: removing it makes every assertion here fail.
        var linux = new LinuxMetricsRawData { LoadAverage = "0.10 0.20 0.30 1/100 4242" };
        var macOs = new MacOsMetricsRawData { LoadAverage = "{ 0.10 0.20 0.30 }" };
        var connected = new SshConnectionResult { State = ServerConnectionState.Connected };

        Assert.True(linux.HasAnySource);
        Assert.True(macOs.HasAnySource);
        Assert.True(new LinuxMetricsRemoteResult { ConnectionResult = connected, Data = linux }.IsSuccess);
        Assert.True(new MacOsMetricsRemoteResult { ConnectionResult = connected, Data = macOs }.IsSuccess);
        Assert.True(SshSessionPhases.IsPublishable(new SshSessionResult { ErrorCode = SshConnectionErrorCode.None, LinuxMetrics = linux }));
        Assert.True(SshSessionPhases.IsPublishable(new SshSessionResult { ErrorCode = SshConnectionErrorCode.None, MacOsMetrics = macOs }));
        Assert.False(SshSessionPhases.IsPublishable(new SshSessionResult { ErrorCode = SshConnectionErrorCode.None, LinuxMetrics = new LinuxMetricsRawData() }));
        Assert.False(SshSessionPhases.IsPublishable(new SshSessionResult { ErrorCode = SshConnectionErrorCode.None, MacOsMetrics = new MacOsMetricsRawData() }));
    }

    [Fact]
    public async Task Linux_metrics_a_load_only_answer_is_published_in_phase_one()
    {
        var raw = new LinuxMetricsRawData { LoadAverage = "0.10 0.20 0.30 1/100 4242" };
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, linuxMetrics: raw));
        var published = new List<LinuxMetricsRemoteResult>();

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            TimeSpan.FromMilliseconds(500),
            TimeSpan.FromSeconds(2),
            published.Add,
            probes: null);

        Assert.Same(raw, Assert.Single(published).Data);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task MacOs_metrics_a_load_only_answer_is_published_in_phase_one()
    {
        var raw = new MacOsMetricsRawData { LoadAverage = "{ 0.10 0.20 0.30 }" };
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, macOsMetrics: raw));
        var published = new List<MacOsMetricsRemoteResult>();

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.MacOS },
            TimeSpan.FromSeconds(2),
            published.Add,
            probes: null);

        Assert.Same(raw, Assert.Single(published).Data);
        Assert.True(result.IsSuccess);
    }

    // ---------------------------------------------------------------- M16.1: macOS two phases, as Linux

    [Fact]
    public async Task MacOs_metrics_two_phases_publish_once_and_a_failed_phase_two_is_never_published()
    {
        var raw = new MacOsMetricsRawData { Hostname = "mac-mini" };
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, macOsMetrics: raw)
        {
            AfterPhaseTwo = result => result with { ErrorCode = SshConnectionErrorCode.Unexpected }
        });
        var published = new List<MacOsMetricsRemoteResult>();

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.MacOS },
            TimeSpan.FromSeconds(2),
            published.Add,
            probes: null);

        var only = Assert.Single(published);
        Assert.True(only.IsSuccess);
        Assert.Same(raw, only.Data);
        Assert.True(result.IsSuccess);
        Assert.Same(only.ConnectionResult, result.ConnectionResult);
        Assert.Equal(1, fixture.Factory.LastSession!.PhasedMacOsCalls);
        Assert.Equal(0, fixture.Factory.LastSession.PhasedCalls);
    }

    [Fact]
    public async Task MacOs_metrics_two_phases_failure_never_calls_back()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        var calls = 0;

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.MacOS },
            TimeSpan.FromSeconds(2),
            _ => calls++,
            probes: null);

        Assert.Equal(0, calls);
        Assert.False(result.IsSuccess);
        Assert.False(result.ConnectionResult.IsSuccess);
    }

    [Fact]
    public async Task MacOs_metrics_two_phases_with_no_source_answering_never_calls_back()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, macOsMetrics: new MacOsMetricsRawData()));
        var calls = 0;

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.MacOS },
            TimeSpan.FromSeconds(2),
            _ => calls++,
            probes: null);

        Assert.Equal(0, calls);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public async Task MacOs_metrics_a_callback_that_throws_still_returns_the_published_result()
    {
        var raw = new MacOsMetricsRawData { Hostname = "mac-mini" };
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, macOsMetrics: raw));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.MacOS },
            TimeSpan.FromSeconds(2),
            _ => throw new InvalidOperationException(),
            probes: null);

        Assert.True(result.IsSuccess);
        Assert.Same(raw, result.Data);
    }

    [Fact]
    public async Task MacOs_metrics_unknown_host_never_loads_credentials_or_collects()
    {
        var fixture = new Fixture();
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.HostKeyMismatch));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.MacOS },
            TimeSpan.FromSeconds(2));

        Assert.False(result.IsSuccess);
        Assert.Equal(SshConnectionErrorCode.HostKeyUnknown, result.ConnectionResult.ErrorCode);
        Assert.Null(result.Data);
        Assert.Equal(0, fixture.Credentials.ReadCount);
        Assert.Equal(0, fixture.Factory.AuthenticatedCount);
    }

    [Fact]
    public async Task Workloads_reuse_trust_then_credentials_and_one_authenticated_session()
    {
        var raw = new WorkloadRawData
        {
            DockerVersion = new RemoteCommandOutcome { WasExecuted = true, ExitStatus = 0, StandardOutput = "27.0.3" }
        };
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "password";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.None, workloads: raw));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            new WorkloadRemoteRequest { Timeout = TimeSpan.FromSeconds(2) });

        Assert.True(result.ConnectionResult.IsSuccess);
        Assert.Same(raw, result.Data);
        Assert.True(fixture.Factory.LastSession!.CollectWorkloadsWasCalled);
        Assert.Equal(
            ServerOperatingSystem.Linux,
            fixture.Factory.LastSession!.WorkloadPlan!.Value.OperatingSystem);
        Assert.Equal(new[] { "probe", "password" }, fixture.Factory.Calls);
        Assert.Equal(1, fixture.Credentials.ReadCount);
    }

    [Fact]
    public async Task Workloads_unknown_host_never_loads_credentials_or_collects()
    {
        var fixture = new Fixture();
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.HostKeyMismatch));

        var result = await fixture.Service.CollectAsync(
            Request().Server with { OperatingSystem = ServerOperatingSystem.Linux },
            new WorkloadRemoteRequest { Timeout = TimeSpan.FromSeconds(2) });

        Assert.False(result.ConnectionResult.IsSuccess);
        Assert.Equal(SshConnectionErrorCode.HostKeyUnknown, result.ConnectionResult.ErrorCode);
        Assert.Null(result.Data);
        Assert.Equal(0, fixture.Credentials.ReadCount);
        Assert.Equal(0, fixture.Factory.AuthenticatedCount);
    }

    [Fact]
    public async Task A_read_runs_its_exec_unchanged_in_one_session_after_the_host_key_check()
    {
        var fixture = new Fixture
        {
            TrustedHostKey = Trusted(Identity(1))
        };
        fixture.Credentials.Secret = "correct horse battery staple";
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.AuthenticationFailed));
        var session = new FakeSession(Identity(1), SshConnectionErrorCode.None)
        {
            ReadExecution = new RemoteReadExecution(true, 0, "out", false, false)
        };
        fixture.Factory.Enqueue(session);
        var exec = new RemoteReadExec("sh -s", "set -- 'a.service'\necho \"$1\"\n"u8.ToArray(), 1024, TimeSpan.FromSeconds(5), RemoteExecKind.Read);

        var result = await ((IRemoteReadTransport)fixture.Service)
            .ExecuteAsync(Request().Server, exec, TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.Equal(SshConnectionErrorCode.None, result.ErrorCode);
        Assert.Equal("out", result.Execution?.StandardOutput);
        Assert.Same(exec, session.Read);
        Assert.Equal(new[] { "probe", "password" }, fixture.Factory.Calls);
        Assert.Equal(1, fixture.Credentials.ReadCount);
        Assert.NotEmpty(fixture.Logger.Messages);
        Assert.DoesNotContain(fixture.Logger.Messages, message =>
            message.Contains("a.service", StringComparison.Ordinal) || message.Contains("echo", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_read_on_an_unknown_host_key_never_reads_the_credential_nor_runs()
    {
        var fixture = new Fixture();
        fixture.Factory.Enqueue(new FakeSession(Identity(1), SshConnectionErrorCode.HostKeyMismatch));
        var exec = new RemoteReadExec("sh -s", "set -- 'a.service'\n"u8.ToArray(), 1024, TimeSpan.FromSeconds(5), RemoteExecKind.Read);

        var result = await ((IRemoteReadTransport)fixture.Service)
            .ExecuteAsync(Request().Server, exec, TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.Equal(SshConnectionErrorCode.HostKeyUnknown, result.ErrorCode);
        Assert.Null(result.Execution);
        Assert.Equal(0, fixture.Credentials.ReadCount);
        Assert.Equal(0, fixture.Factory.AuthenticatedCount);
    }

    private static SshConnectionRequest Request(
        Func<Server, Server>? configure = null,
        TimeSpan? timeout = null)
    {
        var server = new Server
        {
            Id = Guid.Parse("11111111-1111-1111-1111-111111111111"),
            Name = "Test server",
            Host = "server.example",
            Port = 22,
            Username = "tester",
            AuthenticationMethod = AuthenticationMethod.Password,
            CredentialReferenceId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
            CreatedAt = DateTimeOffset.UtcNow
        };

        return new SshConnectionRequest
        {
            Server = configure?.Invoke(server) ?? server,
            Timeout = timeout ?? TimeSpan.FromSeconds(2)
        };
    }

    private static HostKeyIdentity Identity(byte value) => HostKeyIdentity.Create(
        "ssh-ed25519",
        Convert.ToBase64String(Enumerable.Repeat(value, 32).ToArray()));

    private static TrustedHostKey Trusted(HostKeyIdentity identity) => new()
    {
        Endpoint = SshEndpoint.Create("server.example", 22),
        Identity = identity,
        ConfirmedAt = DateTimeOffset.UtcNow
    };

    private sealed class Fixture
    {
        private readonly FakeTrustStore _trust = new();

        public Fixture(TimeProvider? clock = null)
        {
            Service = new SshConnectionService(_trust, Routed, Credentials, Logger, Factory, Tunnels, clock);
        }

        public FakeCredentialStore Credentials { get; } = new();

        public SshRoutedTestDoubles.RoutedTrustStore Routed { get; } = new();

        public SshRoutedTestDoubles.TunnelFactory Tunnels { get; } = new();

        public FakeSessionFactory Factory { get; } = new();

        public CollectingLogger<SshConnectionService> Logger { get; } = new();

        public SshConnectionService Service { get; }

        public TrustedHostKey? TrustedHostKey
        {
            set => _trust.TrustedHostKey = value;
        }
    }

    private sealed class FakeTrustStore : IHostKeyTrustStore
    {
        public TrustedHostKey? TrustedHostKey { get; set; }

        public Task<TrustedHostKey?> GetAsync(SshEndpoint endpoint, CancellationToken cancellationToken = default) =>
            Task.FromResult(TrustedHostKey);

        public Task TrustAsync(
            SshEndpoint endpoint,
            HostKeyIdentity identity,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<bool> RemoveAsync(SshEndpoint endpoint, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    // UI.7B (Cortex R-15): RECORDING, not a silent no-op - a write or delete during a test would be counted.
    private sealed class FakeCredentialStore : IServerCredentialStore
    {
        public int ReadCount { get; private set; }

        public int WriteCount { get; private set; }

        public int DeleteCount { get; private set; }

        public string? Secret { get; set; }

        public CredentialReference? LastReference { get; private set; }

        public Task WriteAsync(
            CredentialReference reference,
            SecretValue secret,
            CancellationToken cancellationToken = default)
        {
            WriteCount++;
            return Task.CompletedTask;
        }

        public Task<SecretValue?> ReadAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            ReadCount++;
            LastReference = reference;
            return Task.FromResult(Secret is null ? null : new SecretValue(Secret));
        }

        public Task<bool> DeleteAsync(
            CredentialReference reference,
            CancellationToken cancellationToken = default)
        {
            DeleteCount++;
            return Task.FromResult(false);
        }
    }

    private sealed class FakeSessionFactory : ISshSessionFactory
    {
        private readonly Queue<FakeSession> _sessions = new();

        public List<string> Calls { get; } = [];

        public int ProbeCount => Calls.Count(call => call == "probe");

        public int AuthenticatedCount => Calls.Count - ProbeCount;

        public string? Password { get; private set; }

        public string? PrivateKeyPath { get; private set; }

        public string? Passphrase { get; private set; }

        public Exception? PrivateKeyException { get; set; }

        public FakeSession? LastSession { get; private set; }

        public void Enqueue(FakeSession session) => _sessions.Enqueue(session);

        public ISshSession CreateHostKeyProbe(Server server, TimeSpan timeout)
        {
            Calls.Add("probe");
            return Take();
        }

        public ISshSession CreateJumpHostKeyProbe(SshDialTarget jump, TimeSpan timeout)
        {
            Calls.Add("jump-probe");
            return Take();
        }

        public ISshSession CreatePasswordSession(Server server, string password, TimeSpan timeout)
        {
            Calls.Add("password");
            Password = password;
            return Take();
        }

        public ISshSession CreatePrivateKeySession(
            Server server,
            string privateKeyPath,
            string? passphrase,
            TimeSpan timeout)
        {
            if (PrivateKeyException is not null)
            {
                throw PrivateKeyException;
            }

            Calls.Add("private-key");
            PrivateKeyPath = privateKeyPath;
            Passphrase = passphrase;
            return Take();
        }

        private FakeSession Take() => LastSession = _sessions.Dequeue();
    }

    private sealed class FakeSession : ISshSession
    {
        private readonly HostKeyIdentity? _identity;
        private readonly SshConnectionErrorCode _whenTrusted;
        private readonly ServerOperatingSystem _operatingSystem;
        private readonly bool _waitUntilCancelled;

        public FakeSession(
            HostKeyIdentity? identity,
            SshConnectionErrorCode whenTrusted,
            ServerOperatingSystem operatingSystem = ServerOperatingSystem.Unknown,
            LinuxMetricsRawData? linuxMetrics = null,
            MacOsMetricsRawData? macOsMetrics = null,
            WorkloadRawData? workloads = null)
        {
            _identity = identity;
            _whenTrusted = whenTrusted;
            _operatingSystem = operatingSystem;
            LinuxMetrics = linuxMetrics;
            MacOsMetrics = macOsMetrics;
            Workloads = workloads;
        }

        private FakeSession(bool waitUntilCancelled)
        {
            _waitUntilCancelled = waitUntilCancelled;
        }

        public bool DetectWasCalled { get; private set; }

        public bool CollectWasCalled { get; private set; }

        public bool CollectMacOsWasCalled { get; private set; }

        public bool CollectWorkloadsWasCalled { get; private set; }

        public WorkloadCollectionPlan? WorkloadPlan { get; private set; }

        public LinuxMetricsRawData? LinuxMetrics { get; }

        public MacOsMetricsRawData? MacOsMetrics { get; }

        public WorkloadRawData? Workloads { get; }

        public static FakeSession WaitUntilCancelled() => new(waitUntilCancelled: true);

        public Task<SshSessionResult> ConnectAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            CancellationToken cancellationToken) => RunAsync(hostKeyVerifier, cancellationToken);

        public async Task<SshSessionResult> DetectOperatingSystemAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            CancellationToken cancellationToken)
        {
            DetectWasCalled = true;
            return await RunAsync(hostKeyVerifier, cancellationToken);
        }

        public Task<SshSessionResult> CollectLinuxMetricsAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            TimeSpan cpuSampleInterval,
            CancellationToken cancellationToken)
        {
            CollectWasCalled = true;
            return RunAsync(hostKeyVerifier, cancellationToken);
        }

        /// <summary>M16.1: what the session returns once its second phase is over (the base result when null).</summary>
        public Func<SshSessionResult, SshSessionResult>? AfterPhaseTwo { get; init; }

        public int PhasedCalls { get; private set; }

        public async Task<SshSessionResult> CollectLinuxMetricsAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            TimeSpan cpuSampleInterval,
            SshSessionPhases phases,
            CancellationToken cancellationToken)
        {
            CollectWasCalled = true;
            PhasedCalls++;
            var result = await RunAsync(hostKeyVerifier, cancellationToken);
            if (SshSessionPhases.IsPublishable(result))
            {
                RemoteResultCallback.Invoke(phases.OnBaseResult, result);
            }

            return AfterPhaseTwo?.Invoke(result) ?? result;
        }

        public Task<SshSessionResult> CollectMacOsMetricsAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            CancellationToken cancellationToken)
        {
            CollectMacOsWasCalled = true;
            return RunAsync(hostKeyVerifier, cancellationToken);
        }

        public int PhasedMacOsCalls { get; private set; }

        public async Task<SshSessionResult> CollectMacOsMetricsAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            SshSessionPhases phases,
            CancellationToken cancellationToken)
        {
            CollectMacOsWasCalled = true;
            PhasedMacOsCalls++;
            var result = await RunAsync(hostKeyVerifier, cancellationToken);
            if (SshSessionPhases.IsPublishable(result))
            {
                RemoteResultCallback.Invoke(phases.OnBaseResult, result);
            }

            return AfterPhaseTwo?.Invoke(result) ?? result;
        }

        public Task<SshSessionResult> CollectWorkloadsAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            WorkloadCollectionPlan plan,
            CancellationToken cancellationToken)
        {
            CollectWorkloadsWasCalled = true;
            WorkloadPlan = plan;
            return RunAsync(hostKeyVerifier, cancellationToken);
        }

        /// <summary>SVA-71 PR 2: the deadline each collection was given (whether its disk list is paused).</summary>
        public SshOperationDeadline? Deadline { get; private set; }

        public Task<SshSessionResult> CollectLinuxMetricsAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            TimeSpan cpuSampleInterval,
            SshSessionPhases? phases,
            SshOperationDeadline deadline,
            CancellationToken cancellationToken)
        {
            Deadline = deadline;
            return phases is null
                ? CollectLinuxMetricsAsync(hostKeyVerifier, cpuSampleInterval, cancellationToken)
                : CollectLinuxMetricsAsync(hostKeyVerifier, cpuSampleInterval, phases, cancellationToken);
        }

        public Task<SshSessionResult> CollectMacOsMetricsAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            SshSessionPhases? phases,
            SshOperationDeadline deadline,
            CancellationToken cancellationToken)
        {
            Deadline = deadline;
            return phases is null
                ? CollectMacOsMetricsAsync(hostKeyVerifier, cancellationToken)
                : CollectMacOsMetricsAsync(hostKeyVerifier, phases, cancellationToken);
        }

        public RemoteReadExecution? ReadExecution { get; init; }

        public RemoteReadExec? Read { get; private set; }

        public async Task<SshSessionResult> RunReadAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            RemoteReadExec read,
            CancellationToken cancellationToken)
        {
            Read = read;
            return await RunAsync(hostKeyVerifier, cancellationToken) with { RemoteRead = ReadExecution };
        }

        public void Dispose()
        {
        }

        private async Task<SshSessionResult> RunAsync(
            Func<HostKeyIdentity, bool> hostKeyVerifier,
            CancellationToken cancellationToken)
        {
            if (_waitUntilCancelled)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            var trusted = _identity is not null && hostKeyVerifier(_identity);
            return new SshSessionResult
            {
                ErrorCode = trusted ? _whenTrusted : SshConnectionErrorCode.HostKeyMismatch,
                PresentedHostKey = _identity,
                DetectedOperatingSystem = _operatingSystem,
                LinuxMetrics = LinuxMetrics,
                MacOsMetrics = MacOsMetrics,
                Workloads = Workloads
            };
        }
    }

    private sealed class CollectingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
