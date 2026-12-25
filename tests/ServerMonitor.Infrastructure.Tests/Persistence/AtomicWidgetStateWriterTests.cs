using Microsoft.Extensions.Logging.Abstractions;
using ServerMonitor.Infrastructure.Persistence;
using ServerMonitor.WidgetContract;

namespace ServerMonitor.Infrastructure.Tests.Persistence;

public sealed class AtomicWidgetStateWriterTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 8, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory;
    private readonly string _path;

    public AtomicWidgetStateWriterTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sm-widget-tests", Guid.NewGuid().ToString("N"));
        _path = Path.Combine(_directory, "widget-state.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private AtomicWidgetStateWriter NewWriter() =>
        new(new WidgetStateOptions { SnapshotPath = _path }, NullLogger<AtomicWidgetStateWriter>.Instance);

    private static WidgetStateSnapshot Snapshot(WidgetHealth overall, string name) => new()
    {
        SchemaVersion = WidgetSchema.CurrentVersion,
        GeneratedAtUtc = Now,
        OverallHealth = overall,
        Servers = new[]
        {
            new WidgetServerState
            {
                Id = Guid.NewGuid(),
                DisplayName = name,
                Health = overall,
                CpuUsagePercent = 10,
                MemoryUsagePercent = 20,
                DiskUsagePercent = 30,
                LastUpdatedUtc = Now
            }
        }
    };

    private IReadOnlyList<string> TempFiles() =>
        Directory.Exists(_directory)
            ? Directory.GetFiles(_directory, "*.tmp")
            : Array.Empty<string>();

    [Fact]
    public async Task Write_creates_a_valid_readable_file()
    {
        await NewWriter().WriteAsync(Snapshot(WidgetHealth.Healthy, "Home"), CancellationToken.None);

        Assert.True(File.Exists(_path));
        var restored = WidgetStateSerializer.TryDeserialize(await File.ReadAllBytesAsync(_path));
        Assert.NotNull(restored);
        Assert.True(WidgetStateValidator.Validate(restored, Now).IsValid);
        Assert.Equal("Home", Assert.Single(restored!.Servers).DisplayName);
        Assert.Empty(TempFiles());
    }

    [Fact]
    public async Task Write_creates_missing_directory()
    {
        Assert.False(Directory.Exists(_directory));
        await NewWriter().WriteAsync(Snapshot(WidgetHealth.Warning, "New"), CancellationToken.None);
        Assert.True(File.Exists(_path));
    }

    [Fact]
    public async Task Second_write_atomically_replaces_the_first()
    {
        var writer = NewWriter();
        await writer.WriteAsync(Snapshot(WidgetHealth.Healthy, "First"), CancellationToken.None);
        await writer.WriteAsync(Snapshot(WidgetHealth.Critical, "Second"), CancellationToken.None);

        var restored = WidgetStateSerializer.TryDeserialize(await File.ReadAllBytesAsync(_path));
        Assert.Equal(WidgetHealth.Critical, restored!.OverallHealth);
        Assert.Equal("Second", Assert.Single(restored.Servers).DisplayName);
        Assert.Empty(TempFiles());
    }

    [Fact]
    public async Task Cancelled_write_preserves_last_known_good_and_leaves_no_temp()
    {
        var writer = NewWriter();
        await writer.WriteAsync(Snapshot(WidgetHealth.Healthy, "Good"), CancellationToken.None);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => writer.WriteAsync(Snapshot(WidgetHealth.Offline, "ShouldNotLand"), cts.Token));

        // The previous last-known-good is intact — the failed write never touched the destination.
        var restored = WidgetStateSerializer.TryDeserialize(await File.ReadAllBytesAsync(_path));
        Assert.Equal("Good", Assert.Single(restored!.Servers).DisplayName);
        Assert.Empty(TempFiles());
    }

    [Fact]
    public async Task Failure_after_temp_created_preserves_last_good_and_cleans_temp()
    {
        var writer = NewWriter();
        await writer.WriteAsync(Snapshot(WidgetHealth.Healthy, "Good"), CancellationToken.None);

        // Lock the destination (deny replace) so File.Move fails AFTER the temp file was written — the
        // failure path that a pre-cancelled token never reaches. On Windows this blocks MoveFileEx.
        using (var hold = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // The failure occurs at the COMMIT (File.Move replace) on the locked destination — after the
            // temp was written — so it must be the OS file-replace failure family, not some unrelated
            // pre-temp error. This proves the named post-temp path was exercised.
            var exception = await Assert.ThrowsAnyAsync<Exception>(
                () => writer.WriteAsync(Snapshot(WidgetHealth.Offline, "ShouldNotLand"), CancellationToken.None));
            Assert.True(
                exception is IOException or UnauthorizedAccessException,
                $"expected a file-replace failure, got {exception.GetType().Name}");
        }

        // Last-known-good intact and the temp file cleaned up despite the mid-write failure.
        var restored = WidgetStateSerializer.TryDeserialize(await File.ReadAllBytesAsync(_path));
        Assert.Equal("Good", Assert.Single(restored!.Servers).DisplayName);
        Assert.Empty(TempFiles());
    }

    [Fact]
    public async Task Successful_write_leaves_no_backup_file()
    {
        var writer = NewWriter();
        await writer.WriteAsync(Snapshot(WidgetHealth.Healthy, "First"), CancellationToken.None);
        await writer.WriteAsync(Snapshot(WidgetHealth.Warning, "Second"), CancellationToken.None);

        Assert.False(File.Exists(_path + ".bak"));
    }

    [Fact]
    public async Task Post_delete_write_leaves_no_backup_that_could_resurrect_the_deleted_name()
    {
        // UI.9 V-RC-8 (UI9-SEC-1): after the fleet-change write that drops a deleted server, no .bak may
        // remain — RecoverLastKnownGood would otherwise be able to promote the old file (and its name).
        var writer = NewWriter();
        await writer.WriteAsync(Snapshot(WidgetHealth.Healthy, "Deleted Box"), CancellationToken.None);
        await writer.WriteAsync(new WidgetStateSnapshot
        {
            SchemaVersion = WidgetSchema.CurrentVersion,
            GeneratedAtUtc = Now,
            OverallHealth = WidgetHealth.Unknown,
            Servers = Array.Empty<WidgetServerState>()
        }, CancellationToken.None);

        Assert.False(File.Exists(_path + ".bak"));
        Assert.DoesNotContain("Deleted Box", await File.ReadAllTextAsync(_path));
        Assert.All(Directory.GetFiles(_directory), file =>
            Assert.DoesNotContain("Deleted Box", File.ReadAllText(file)));
    }

    // ---- RecoverLastKnownGood (Atlas/Vigil S2 M-2): after a partial ReplaceFile failure, a complete
    //      snapshot must always remain at the destination. ----

    [Fact]
    public void Recover_is_noop_when_destination_survived()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(_path, "good");
        var temp = Path.Combine(_directory, "t.tmp");
        var backup = _path + ".bak";
        File.WriteAllText(temp, "new");

        AtomicWidgetStateWriter.RecoverLastKnownGood(_path, temp, backup);

        Assert.Equal("good", File.ReadAllText(_path)); // untouched
    }

    [Fact]
    public void Recover_restores_old_good_from_backup_when_destination_gone()
    {
        Directory.CreateDirectory(_directory);
        var temp = Path.Combine(_directory, "t.tmp");
        var backup = _path + ".bak";
        File.WriteAllText(backup, "old-good");
        File.WriteAllText(temp, "new");

        AtomicWidgetStateWriter.RecoverLastKnownGood(_path, temp, backup); // dest missing

        Assert.True(File.Exists(_path));
        Assert.Equal("old-good", File.ReadAllText(_path)); // prefers the old good copy
    }

    [Fact]
    public void Recover_salvages_temp_when_destination_and_backup_gone()
    {
        Directory.CreateDirectory(_directory);
        var temp = Path.Combine(_directory, "t.tmp");
        var backup = _path + ".bak";
        File.WriteAllText(temp, "new-complete");

        AtomicWidgetStateWriter.RecoverLastKnownGood(_path, temp, backup); // dest + backup missing

        Assert.True(File.Exists(_path));
        Assert.Equal("new-complete", File.ReadAllText(_path)); // salvages the complete new content
    }

    [Fact]
    public async Task Orphaned_backup_is_promoted_before_the_next_write()
    {
        // Simulate a crash mid-replace: destination gone, old-good stranded in the backup. The next write
        // must promote the backup first, so we always end with a complete snapshot (M-2).
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(_path + ".bak", WidgetStateSerializer.SerializeToUtf8Bytes(Snapshot(WidgetHealth.Healthy, "OldGood")));
        Assert.False(File.Exists(_path));

        await NewWriter().WriteAsync(Snapshot(WidgetHealth.Critical, "New"), CancellationToken.None);

        var restored = WidgetStateSerializer.TryDeserialize(await File.ReadAllBytesAsync(_path));
        Assert.NotNull(restored);
        Assert.Equal("New", Assert.Single(restored!.Servers).DisplayName); // the fresh write won
        Assert.False(File.Exists(_path + ".bak"));                          // backup cleaned on success
    }

    // NOTE: the reparse-point guard in AtomicWidgetStateWriter (refuse to write THROUGH a symlink/junction
    // at the destination, Vigil S2 L-2) is intentionally NOT unit-tested here: creating a file symlink
    // needs SeCreateSymbolicLink (dev-mode/admin), unavailable on this Windows Home box, and a silently
    // self-passing test would violate NOT-RUN != PASS. It is verified by inspection and left for privileged QA.

    [Fact]
    public void Recover_does_not_throw_when_nothing_to_restore()
    {
        Directory.CreateDirectory(_directory);
        var temp = Path.Combine(_directory, "t.tmp");
        var backup = _path + ".bak";

        AtomicWidgetStateWriter.RecoverLastKnownGood(_path, temp, backup); // all missing → no throw
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task Repeated_writes_never_accumulate_temp_files()
    {
        var writer = NewWriter();
        for (var i = 0; i < 20; i++)
        {
            await writer.WriteAsync(Snapshot(WidgetHealth.Healthy, $"n{i}"), CancellationToken.None);
        }

        Assert.True(File.Exists(_path));
        Assert.Empty(TempFiles());
    }

    // ---- SVA-4: reading back what was last committed --------------------------------------------------

    private byte[] Padded(long length)
    {
        Directory.CreateDirectory(_directory);
        var valid = WidgetStateSerializer.SerializeToUtf8Bytes(Snapshot(WidgetHealth.Healthy, "Home"));
        var padded = new byte[length];
        Array.Fill(padded, (byte)' '); // trailing whitespace keeps it valid JSON
        valid.CopyTo(padded, 0);
        return padded;
    }

    [Fact]
    public async Task Read_back_of_a_missing_file_is_null()
    {
        Assert.Null(await NewWriter().TryReadLastWrittenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Read_back_returns_what_was_last_written()
    {
        var writer = NewWriter();
        await writer.WriteAsync(Snapshot(WidgetHealth.Healthy, "Home"), CancellationToken.None);
        var last = Snapshot(WidgetHealth.Warning, "Garage");
        await writer.WriteAsync(last, CancellationToken.None);

        var read = await writer.TryReadLastWrittenAsync(CancellationToken.None);

        Assert.NotNull(read);
        Assert.Equal(last.GeneratedAtUtc, read!.GeneratedAtUtc);
        Assert.Equal(last.OverallHealth, read.OverallHealth);
        Assert.Equal(Assert.Single(last.Servers), Assert.Single(read.Servers));
    }

    [Fact]
    public async Task Read_back_of_a_corrupt_file_is_null_and_does_not_throw()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(_path, "{ not json");

        Assert.Null(await NewWriter().TryReadLastWrittenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Read_back_of_an_oversized_file_is_null()
    {
        // Valid JSON padded past the cap: only the cap can turn it away.
        await File.WriteAllBytesAsync(_path, Padded(WidgetStateLocation.MaxFileBytes + 1));

        Assert.Null(await NewWriter().TryReadLastWrittenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Read_back_at_exactly_the_cap_is_attempted()
    {
        // The cap is inclusive, as the provider's reader, so the boundary is pinned on both sides.
        await File.WriteAllBytesAsync(_path, Padded(WidgetStateLocation.MaxFileBytes));

        Assert.NotNull(await NewWriter().TryReadLastWrittenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Read_back_does_not_follow_a_reparse_point()
    {
        Directory.CreateDirectory(_directory);
        var target = Path.Combine(_directory, "elsewhere.json");
        await File.WriteAllBytesAsync(
            target, WidgetStateSerializer.SerializeToUtf8Bytes(Snapshot(WidgetHealth.Healthy, "Home")));
        try
        {
            File.CreateSymbolicLink(_path, target);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return; // this machine can't create symlinks without elevation; nothing to check here
        }

        Assert.Null(await NewWriter().TryReadLastWrittenAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Read_back_does_not_block_and_is_not_blocked_by_a_replace()
    {
        var writer = NewWriter();
        await writer.WriteAsync(Snapshot(WidgetHealth.Healthy, "Home"), CancellationToken.None);

        // A reader holding the file open (as the provider may) must not stop the next commit.
        await using (new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.NotNull(await writer.TryReadLastWrittenAsync(CancellationToken.None));
        }

        await writer.WriteAsync(Snapshot(WidgetHealth.Warning, "Garage"), CancellationToken.None);
        Assert.Equal("Garage", Assert.Single((await writer.TryReadLastWrittenAsync(CancellationToken.None))!.Servers).DisplayName);
    }

    [Fact]
    public async Task Read_back_honours_cancellation()
    {
        var writer = NewWriter();
        await writer.WriteAsync(Snapshot(WidgetHealth.Healthy, "Home"), CancellationToken.None);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.TryReadLastWrittenAsync(cancelled.Token));
    }
}
