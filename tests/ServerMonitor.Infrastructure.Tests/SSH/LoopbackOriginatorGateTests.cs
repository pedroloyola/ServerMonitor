using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using ServerMonitor.Infrastructure.SSH;
using Xunit.Sdk;

namespace ServerMonitor.Infrastructure.Tests.SSH;

/// <summary>
/// M14-PJ-LOOP-1 C1/C2 against the REAL components: real loopback sockets, the real IPv4 TCP table
/// (<see cref="IpHelperTcpOwnerLookup"/>) and the production <see cref="LoopbackOriginatorGate"/> /
/// <see cref="SshJumpTunnel.IsVerifiedLoopbackListener"/>. A connection from a CHILD process is the
/// "another local process" of the threat model.
/// </summary>
public sealed class LoopbackOriginatorGateTests
{
    [Fact]
    public async Task A_connection_from_this_process_is_admitted_once_when_armed_and_rejected_when_sealed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var boundPort = (uint)((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, (int)boundPort);
        using var accepted = await listener.AcceptTcpClientAsync();
        var originatorPort = (uint)((IPEndPoint)accepted.Client.RemoteEndPoint!).Port;
        var gate = new LoopbackOriginatorGate();

        var unarmed = gate.Evaluate("127.0.0.1", originatorPort, boundPort);
        gate.ArmNext();
        var armed = gate.Evaluate("127.0.0.1", originatorPort, boundPort);
        var afterAdmission = gate.Evaluate("127.0.0.1", originatorPort, boundPort);
        gate.ArmNext();
        gate.Seal();
        var sealedAgain = gate.Evaluate("127.0.0.1", originatorPort, boundPort);

        Assert.Equal(OriginatorRejection.NotArmed, unarmed.Rejection);
        Assert.True(armed.Admitted);
        Assert.Equal(Environment.ProcessId, armed.OwnerPid);
        Assert.False(afterAdmission.Admitted); // sealed automatically on admission
        Assert.Equal(OriginatorRejection.NotArmed, afterAdmission.Rejection);
        Assert.False(sealedAgain.Admitted);
    }

    /// <summary>
    /// Only a failure path waits this long: a healthy child connects in milliseconds, and the accept also ends
    /// as soon as the child exits, so this bound never decides a passing run.
    /// </summary>
    private static readonly TimeSpan AcceptFailsafe = TimeSpan.FromMinutes(2);

    private const string ForeignAdmitted = "a foreign connection must be rejected while armed";
    private const string ArmConsumed = "a rejected foreign connection must not consume the arm";

    /// <summary>Repeated in every normal run, so a start-up race shows up as a failed round, not a rare flake.</summary>
    public static TheoryData<int> Rounds()
    {
        var rounds = new TheoryData<int>();
        for (var round = 1; round <= 20; round++)
        {
            rounds.Add(round);
        }

        return rounds;
    }

    [Theory]
    [MemberData(nameof(Rounds))]
    public async Task A_connection_from_a_child_process_is_rejected_even_while_armed_and_does_not_consume_the_arm(int round)
    {
        _ = round;
        await RunChildConnectionScenarioAsync(gate => new RealGate(gate));
    }

    [Fact]
    public async Task Counterproof_a_gate_that_admits_a_foreign_owner_fails_the_child_scenario()
    {
        var failure = await Assert.ThrowsAnyAsync<XunitException>(
            () => RunChildConnectionScenarioAsync(gate => new AdmitsForeignOwnerGate(gate)));
        Assert.Contains(ForeignAdmitted, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Counterproof_a_gate_that_consumes_the_arm_on_a_foreign_owner_fails_the_child_scenario()
    {
        var failure = await Assert.ThrowsAnyAsync<XunitException>(
            () => RunChildConnectionScenarioAsync(gate => new ConsumesArmGate(gate)));
        Assert.Contains(ArmConsumed, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Counterproof_a_child_that_never_connects_fails_clearly_and_is_not_left_running()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var decoy = new TcpListener(IPAddress.Loopback, 0);
        decoy.Start();
        var decoyPort = (uint)((IPEndPoint)decoy.LocalEndpoint).Port;

        // The child is alive and holds a connection, but to the decoy: it never reaches the listener under test.
        Process watcher;
        XunitException failure;
        using (var child = ChildProcess.ConnectAndHold(decoyPort))
        {
            watcher = Process.GetProcessById(child.Pid);
            failure = await Assert.ThrowsAnyAsync<XunitException>(
                () => AcceptChildOrFailAsync(listener, child, TimeSpan.FromSeconds(2)));
        }

        using (watcher)
        {
            Assert.Contains("did not connect within the 2 s failsafe", failure.Message, StringComparison.Ordinal);
            Assert.Contains("Child exited: no", failure.Message, StringComparison.Ordinal);
            Assert.True(watcher.WaitForExit(5000), "the child must not outlive its test");
        }
    }

    /// <summary>
    /// The child scenario against the REAL gate, or against a test-side mutant wrapped around it: a connection
    /// from another process is rejected (sealed and armed, logged with the child's PID), the rejection leaves the
    /// arm in place, and our own connection is then admitted with that same arm.
    /// </summary>
    private static async Task RunChildConnectionScenarioAsync(Func<LoopbackOriginatorGate, IGateUnderTest> wrap)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var boundPort = (uint)((IPEndPoint)listener.LocalEndpoint).Port;

        using var child = ChildProcess.ConnectAndHold(boundPort);
        using var accepted = await AcceptChildOrFailAsync(listener, child, AcceptFailsafe);
        var originatorPort = (uint)((IPEndPoint)accepted.Client.RemoteEndPoint!).Port;
        var gate = wrap(new LoopbackOriginatorGate());

        var sealedDecision = gate.Evaluate("127.0.0.1", originatorPort, boundPort);
        Assert.False(sealedDecision.Admitted, "a foreign connection must be rejected while sealed");
        Assert.Equal(child.Pid, sealedDecision.OwnerPid); // logged with the originator's PID
        Assert.NotEqual(Environment.ProcessId, child.Pid); // really another process

        gate.ArmNext();
        var decision = gate.Evaluate("127.0.0.1", originatorPort, boundPort);

        Assert.False(decision.Admitted, ForeignAdmitted);
        Assert.Equal(OriginatorRejection.ForeignOwner, decision.Rejection);
        Assert.Equal(child.Pid, decision.OwnerPid);
        Assert.True(gate.IsArmed, ArmConsumed);

        // Control: our own connection to the same listener is still admitted with the SAME arm.
        using var own = new TcpClient(AddressFamily.InterNetwork);
        await own.ConnectAsync(IPAddress.Loopback, (int)boundPort);
        using var ownAcceptTimeout = new CancellationTokenSource(AcceptFailsafe);
        using var ownAccepted = await listener.AcceptTcpClientAsync(ownAcceptTimeout.Token);
        var ownPort = (uint)((IPEndPoint)ownAccepted.Client.RemoteEndPoint!).Port;
        Assert.True(gate.Evaluate("127.0.0.1", ownPort, boundPort).Admitted, "our own connection must be admitted with the same arm");
    }

    [Fact]
    public void Unknown_originators_non_loopback_hosts_and_lookup_failures_fail_closed()
    {
        var gate = new LoopbackOriginatorGate();
        gate.ArmNext();
        Assert.Equal(OriginatorRejection.OwnerNotFound, gate.Evaluate("127.0.0.1", 1, 2).Rejection);
        foreach (var host in new[] { "::1", "10.0.0.1", "0.0.0.0", "localhost", "", null })
        {
            Assert.Equal(OriginatorRejection.NotLoopback, gate.Evaluate(host, 50000, 40000).Rejection);
        }

        Assert.Equal(OriginatorRejection.NotLoopback, gate.Evaluate("127.0.0.1", 50000, 0).Rejection);

        var failing = new LoopbackOriginatorGate(new ThrowingLookup(), Environment.ProcessId);
        failing.ArmNext();
        Assert.Equal(OriginatorRejection.LookupFailed, failing.Evaluate("127.0.0.1", 50000, 40000).Rejection);
        Assert.True(failing.IsArmed); // a failed lookup never consumes the arm
        Assert.True(gate.IsArmed);
    }

    [Fact]
    public void Only_a_real_ipv4_loopback_listener_owned_by_this_process_passes_the_bind_proof()
    {
        using var v4 = new TcpListener(IPAddress.Loopback, 0);
        v4.Start();
        var v4Port = (uint)((IPEndPoint)v4.LocalEndpoint).Port;
        using var v6 = new TcpListener(IPAddress.IPv6Loopback, 0);
        v6.Start();
        var v6Port = (uint)((IPEndPoint)v6.LocalEndpoint).Port;
        using var any = new TcpListener(IPAddress.Any, 0);
        any.Start();
        var anyPort = (uint)((IPEndPoint)any.LocalEndpoint).Port;
        var lookup = IpHelperTcpOwnerLookup.Instance;

        Assert.True(SshJumpTunnel.IsVerifiedLoopbackListener("127.0.0.1", v4Port, lookup, Environment.ProcessId));
        Assert.False(SshJumpTunnel.IsVerifiedLoopbackListener("127.0.0.1", v4Port, lookup, Environment.ProcessId + 1));
        Assert.False(SshJumpTunnel.IsVerifiedLoopbackListener("127.0.0.1", v6Port, lookup, Environment.ProcessId));
        Assert.False(SshJumpTunnel.IsVerifiedLoopbackListener("127.0.0.1", anyPort, lookup, Environment.ProcessId));
        Assert.False(SshJumpTunnel.IsVerifiedLoopbackListener("localhost", v4Port, lookup, Environment.ProcessId));
        Assert.False(SshJumpTunnel.IsVerifiedLoopbackListener("::1", v6Port, lookup, Environment.ProcessId));
        Assert.False(SshJumpTunnel.IsVerifiedLoopbackListener("127.0.0.1", 0, lookup, Environment.ProcessId));
    }

    /// <summary>
    /// Accepts the child's connection, racing the accept against the child's exit: it returns as soon as the
    /// child connects and fails as soon as the child exits. The failsafe only bounds a child that neither connects
    /// nor exits, and it can only fail the test. Every failure is ONE message describing the child (exited or not,
    /// exit code, bounded sanitized stdout/stderr tails) instead of a bare cancellation.
    /// </summary>
    private static async Task<TcpClient> AcceptChildOrFailAsync(
        TcpListener listener,
        ChildProcess child,
        TimeSpan failsafe)
    {
        using var stop = new CancellationTokenSource(failsafe);
        var accept = listener.AcceptTcpClientAsync(stop.Token).AsTask();
        var exit = child.WaitForExitAsync(stop.Token);
        var first = await Task.WhenAny(accept, exit);
        if (first == accept && accept.IsCompletedSuccessfully)
        {
            stop.Cancel();
            await Task.WhenAny(exit); // observed, never thrown
            return accept.Result;
        }

        var what = exit.IsCompletedSuccessfully
            ? "exited before its connection was accepted"
            : $"did not connect within the {failsafe.TotalSeconds.ToString("0.##", CultureInfo.InvariantCulture)} s failsafe";
        stop.Cancel();
        await Task.WhenAny(Task.WhenAll(accept, exit)); // observed, never thrown
        if (accept.IsCompletedSuccessfully)
        {
            accept.Result.Dispose(); // a late connection is not used
        }
        else if (accept.IsFaulted)
        {
            await accept; // a real accept error, not the child's
        }

        Assert.Fail(child.DescribeAcceptFailure(what));
        throw new UnreachableException();
    }

    private sealed class ThrowingLookup : ITcpOwnerLookup
    {
        public int? FindLoopbackConnectionOwner(int localPort, int remotePort) => throw new InvalidOperationException();

        public bool IsLoopbackListenerOwnedBy(int port, int processId) => throw new InvalidOperationException();
    }

    /// <summary>The gate as the child scenario drives it: the production gate, or a test-side mutant around it.</summary>
    private interface IGateUnderTest
    {
        bool IsArmed { get; }

        void ArmNext();

        OriginatorDecision Evaluate(string? originatorHost, uint originatorPort, uint boundPort);
    }

    private sealed class RealGate(LoopbackOriginatorGate gate) : IGateUnderTest
    {
        public bool IsArmed => gate.IsArmed;

        public void ArmNext() => gate.ArmNext();

        public OriginatorDecision Evaluate(string? originatorHost, uint originatorPort, uint boundPort) =>
            gate.Evaluate(originatorHost, originatorPort, boundPort);
    }

    /// <summary>Counterproof mutant: admits (and seals on) a foreign owner while armed.</summary>
    private sealed class AdmitsForeignOwnerGate(LoopbackOriginatorGate gate) : IGateUnderTest
    {
        public bool IsArmed => gate.IsArmed;

        public void ArmNext() => gate.ArmNext();

        public OriginatorDecision Evaluate(string? originatorHost, uint originatorPort, uint boundPort)
        {
            var decision = gate.Evaluate(originatorHost, originatorPort, boundPort);
            if (decision.Rejection == OriginatorRejection.ForeignOwner && gate.IsArmed)
            {
                gate.Seal();
                return OriginatorDecision.Admit(decision.OwnerPid!.Value);
            }

            return decision;
        }
    }

    /// <summary>Counterproof mutant: still rejects a foreign owner, but consumes the arm doing so.</summary>
    private sealed class ConsumesArmGate(LoopbackOriginatorGate gate) : IGateUnderTest
    {
        public bool IsArmed => gate.IsArmed;

        public void ArmNext() => gate.ArmNext();

        public OriginatorDecision Evaluate(string? originatorHost, uint originatorPort, uint boundPort)
        {
            var decision = gate.Evaluate(originatorHost, originatorPort, boundPort);
            if (decision.Rejection == OriginatorRejection.ForeignOwner)
            {
                gate.Seal();
            }

            return decision;
        }
    }

    /// <summary>
    /// A child that connects to <c>127.0.0.1:port</c> and holds the socket: the system's native <c>curl.exe</c> in
    /// telnet mode, which connects within milliseconds (no runtime to warm up, unlike Windows PowerShell), sends
    /// nothing, and keeps the connection while its redirected stdin stays open. Identity (PID and start time) is
    /// recorded at start and revalidated through the process handle that started it before that exact process - and
    /// only that process - is killed (BOSS §17). stdout/stderr are drained asynchronously from start so the child
    /// can never block on a full pipe; each line is sanitized as it arrives and only the last whole lines (up to
    /// <see cref="BoundedTail.MaxChars"/> chars) of each stream are kept, for the failure messages.
    /// </summary>
    private sealed class ChildProcess : IDisposable
    {
        private const int KillWaitMilliseconds = 5000;
        private readonly Process _process;
        private readonly BoundedTail _stdout;
        private readonly BoundedTail _stderr;
        private readonly DateTime _startTime;

        private ChildProcess(Process process, BoundedTail stdout, BoundedTail stderr)
        {
            _process = process;
            _stdout = stdout;
            _stderr = stderr;
            Pid = process.Id;
            _startTime = process.StartTime;
        }

        public int Pid { get; }

        public static ChildProcess ConnectAndHold(uint port)
        {
            var curl = Path.Combine(Environment.SystemDirectory, "curl.exe");
            if (!File.Exists(curl))
            {
                throw new InvalidOperationException($"The child needs the system curl.exe, which was not found at {curl}.");
            }

            // stdin is redirected and left open until Dispose: telnet mode holds the connection while it can still
            // read input. -q ignores any curlrc; --noproxy keeps the connection direct.
            var info = new ProcessStartInfo(curl)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var argument in new[]
                     {
                         "-q", "--silent", "--show-error", "--noproxy", "*",
                         $"telnet://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}"
                     })
            {
                info.ArgumentList.Add(argument);
            }

            var stdout = new BoundedTail();
            var stderr = new BoundedTail();
            var process = new Process { StartInfo = info };
            process.OutputDataReceived += (_, e) => stdout.Append(e.Data);
            process.ErrorDataReceived += (_, e) => stderr.Append(e.Data);
            if (!process.Start())
            {
                process.Dispose();
                throw new InvalidOperationException("child did not start");
            }

            var pid = process.Id;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                return new ChildProcess(process, stdout, stderr);
            }
            catch (Exception ex)
            {
                // Identity capture failed (e.g. the child already exited): never leak the process, and keep the
                // diagnosis. The exit state is read before our own kill so it reflects what the child did.
                var exited = DescribeExit(process);
                var exitedAfterKill = true;
                try
                {
                    exitedAfterKill = TryKill(process);
                }
                finally
                {
                    StopReadsAndDispose(process);
                }

                throw new InvalidOperationException(
                    Describe(pid, "could not be identified right after start", exited, !exitedAfterKill, stdout, stderr),
                    ex);
            }
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken) => _process.WaitForExitAsync(cancellationToken);

        public string DescribeAcceptFailure(string what) =>
            Describe(Pid, what, DescribeExit(_process), false, _stdout, _stderr);

        public void Dispose()
        {
            // Order: revalidate identity -> kill the exact process -> bounded wait -> stop the async reads -> dispose.
            // Identity is read through the handle Process.Start got when it created the child, which pins that exact
            // process: its PID cannot be reused while the handle is open, so there is no lookup by PID. A lookup by
            // PID plus an image check (MainModule enumerates the child's modules, which can fail transiently with a
            // Win32Exception) used to skip the kill as "already gone" and leave the child running (CI run
            // 49673074739). Nothing here can block indefinitely: the drain handlers only append under a short lock,
            // and CancelXxxRead stops delivery even if a surviving handle kept a pipe open. A child that exits between
            // the checks is "already gone", so no exception from this `using` can replace the real test failure.
            try
            {
                if (!_process.HasExited)
                {
                    if (_process.StartTime == _startTime && !TryKill(_process))
                    {
                        Trace.WriteLine($"SVA-7: child pid {Pid} did not exit within 5 s after kill.");
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // Already gone.
            }
            finally
            {
                StopReadsAndDispose(_process);
            }
        }

        private static string Describe(
            int pid,
            string what,
            string exited,
            bool killTimedOut,
            BoundedTail stdout,
            BoundedTail stderr) =>
            $"The child (pid {pid}) {what}. Child exited: {exited}."
            + (killTimedOut ? " It did not exit within 5 s after kill." : string.Empty)
            + $" stdout tail: [{stdout.Snapshot()}] stderr tail: [{stderr.Snapshot()}]";

        private static string DescribeExit(Process process)
        {
            try
            {
                return process.HasExited
                    ? $"yes, exit code {process.ExitCode.ToString(CultureInfo.InvariantCulture)}"
                    : "no";
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                return "unknown";
            }
        }

        /// <summary>Kills the exact process (never its tree); false when it is still running after the bounded wait.</summary>
        private static bool TryKill(Process process)
        {
            try
            {
                process.Kill(entireProcessTree: false);
                return process.WaitForExit(KillWaitMilliseconds);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                return true; // exited between the check and the kill
            }
        }

        private static void StopReadsAndDispose(Process process)
        {
            try
            {
                process.CancelOutputRead();
                process.CancelErrorRead();
            }
            catch (InvalidOperationException)
            {
                // Reads were never started.
            }
            finally
            {
                process.Dispose();
            }
        }
    }

    /// <summary>
    /// Thread-safe tail of a redirected stream. Each line is sanitized BEFORE it is stored, and only whole lines are
    /// kept (the most recent ones, up to <see cref="MaxChars"/> chars), so the tail never starts mid-value; a single
    /// line longer than the cap keeps its last <see cref="MaxChars"/> chars and is marked with a leading '…'.
    /// </summary>
    private sealed class BoundedTail
    {
        public const int MaxChars = 2048;
        private static readonly Lazy<IReadOnlyList<(string Value, string Placeholder)>> Replacements =
            new(BuildReplacements);

        private readonly object _gate = new();
        private readonly Queue<string> _lines = new();
        private int _chars;
        private bool _dropped;

        public void Append(string? line)
        {
            if (line is null)
            {
                return; // end of stream
            }

            var stored = Sanitize(line);
            if (stored.Length > MaxChars)
            {
                stored = "…" + stored[^MaxChars..];
            }

            lock (_gate)
            {
                _lines.Enqueue(stored);
                _chars += stored.Length + 1;
                while (_chars > MaxChars && _lines.Count > 1)
                {
                    _chars -= _lines.Dequeue().Length + 1;
                    _dropped = true;
                }
            }
        }

        public string Snapshot()
        {
            lock (_gate)
            {
                return (_dropped ? "…¶" : string.Empty) + string.Join('¶', _lines);
            }
        }

        /// <summary>No runner usernames, hostnames, profile/temp/workspace paths or token-shaped strings reach the CI log.</summary>
        private static string Sanitize(string text)
        {
            // Control chars and Unicode format chars (bidi overrides, zero-width) cannot reorder or hide log text.
            var neutral = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes())
            {
                if (Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format)
                {
                    neutral.Append(' ');
                }
                else
                {
                    neutral.Append(rune.ToString());
                }
            }

            var result = neutral.ToString();
            foreach (var (value, placeholder) in Replacements.Value)
            {
                result = result.Replace(value, placeholder, StringComparison.OrdinalIgnoreCase);
            }

            result = Regex.Replace(result, @"(?i)[a-z]:[\\/]Users[\\/][^\\/\s'""]+", @"<drive>:\Users\<user>");
            return Regex.Replace(
                result,
                @"\b(gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|eyJ[A-Za-z0-9_\-]{20,}\.[A-Za-z0-9_\-\.]+)",
                "<redacted>");
        }

        private static IReadOnlyList<(string Value, string Placeholder)> BuildReplacements()
        {
            var replacements = new List<(string Value, string Placeholder)>();
            void Add(string? value, string placeholder)
            {
                // Values shorter than 3 chars are intentionally NOT redacted (they would shred unrelated text);
                // 3+ char values are replaced as substrings anywhere and may over-redact - the safe side.
                if (!string.IsNullOrWhiteSpace(value) && value.Length >= 3)
                {
                    replacements.Add((value.TrimEnd('\\', '/'), placeholder));
                }
            }

            Add(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE"), "<workspace>");
            foreach (var key in Environment.GetEnvironmentVariables().Keys.OfType<string>())
            {
                var value = Environment.GetEnvironmentVariable(key);
                if (key.StartsWith("RUNNER_", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(value))
                {
                    Add(value, "<runner>");
                }
            }

            Add(Environment.GetEnvironmentVariable("TEMP"), "<temp>");
            Add(Environment.GetEnvironmentVariable("TMP"), "<temp>");
            Add(Environment.GetEnvironmentVariable("USERPROFILE"), "<profile>");
            Add(Environment.UserName, "<user>");
            Add(Environment.UserDomainName, "<domain>");
            Add(Environment.MachineName, "<host>");
            return replacements.OrderByDescending(r => r.Value.Length).ToList();
        }
    }
}
