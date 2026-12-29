using Microsoft.Extensions.Time.Testing;
using ServerMonitor.Core.Enums;
using ServerMonitor.Core.Models;
using ServerMonitor.Infrastructure.SSH;

namespace ServerMonitor.Infrastructure.Tests.SSH;

/// <summary>SVA-71 PR 2: a timed-out disk list is not run again on that server for 10 minutes; a list that ends clears it.</summary>
public sealed class DiskListPauseTests
{
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UnixEpoch);

    private static readonly Server Nas = new()
    {
        Id = Guid.Parse("33333333-3333-3333-3333-333333333333"),
        Name = "nas",
        Host = "nas.local",
        Port = 22,
        Username = "admin",
        AuthenticationMethod = AuthenticationMethod.Password
    };

    [Fact]
    public void A_timeout_pauses_for_ten_minutes()
    {
        var pause = new DiskListPause(_clock);

        pause.Record(Nas, DiskListStatus.TimedOut);

        Assert.True(pause.IsPaused(Nas));
        _clock.Advance(DiskListPause.Duration - TimeSpan.FromTicks(1));
        Assert.True(pause.IsPaused(Nas));
        _clock.Advance(TimeSpan.FromTicks(1));
        Assert.False(pause.IsPaused(Nas));
        Assert.Equal(TimeSpan.FromMinutes(10), DiskListPause.Duration);
    }

    [Theory]
    [InlineData(DiskListStatus.Complete)]
    [InlineData(DiskListStatus.Partial)]
    public void A_list_that_ends_clears_the_pause(DiskListStatus status)
    {
        var pause = new DiskListPause(_clock);
        pause.Record(Nas, DiskListStatus.TimedOut);

        pause.Record(Nas, status);

        Assert.False(pause.IsPaused(Nas));
    }

    [Theory]
    [InlineData(DiskListStatus.Failed)]
    [InlineData(DiskListStatus.Skipped)]
    [InlineData(DiskListStatus.Paused)]
    [InlineData(DiskListStatus.NotRead)]
    public void Other_endings_neither_pause_nor_clear(DiskListStatus status)
    {
        var pause = new DiskListPause(_clock);
        pause.Record(Nas, status);
        Assert.False(pause.IsPaused(Nas));

        pause.Record(Nas, DiskListStatus.TimedOut);
        pause.Record(Nas, status);

        Assert.True(pause.IsPaused(Nas));
    }

    [Fact]
    public void Another_address_or_server_starts_clean()
    {
        var pause = new DiskListPause(_clock);
        pause.Record(Nas, DiskListStatus.TimedOut);

        Assert.True(pause.IsPaused(Nas with { Host = " NAS.local " }));
        Assert.False(pause.IsPaused(Nas with { Host = "nas2.local" }));
        Assert.False(pause.IsPaused(Nas with { Port = 2222 }));
        Assert.False(pause.IsPaused(Nas with { Id = Guid.NewGuid() }));
    }
}
