using BuildMind.Infrastructure.Persistence.DesignTime;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3DatabaseUtcClockTests
{
    [Fact]
    public void Unspecified_database_value_is_interpreted_as_utc()
    {
        var value = new DateTime(
            2026, 11, 25, 12, 0, 0,
            DateTimeKind.Unspecified).AddTicks(1234560);

        var result = M3DatabaseUtcClock.NormalizeUtc(value);

        Assert.Equal(TimeSpan.Zero, result.Offset);
        Assert.Equal(value.Ticks, result.Ticks);
    }

    [Fact]
    public void Utc_value_preserves_microsecond_precision()
    {
        var value = new DateTime(
            2026, 11, 25, 12, 0, 0,
            DateTimeKind.Utc).AddTicks(9999990);

        var result = M3DatabaseUtcClock.NormalizeUtc(value);

        Assert.Equal(TimeSpan.Zero, result.Offset);
        Assert.Equal(value.Ticks, result.Ticks);
    }

    [Fact]
    public void Local_time_is_rejected()
    {
        var value = new DateTime(
            2026, 11, 25, 12, 0, 0,
            DateTimeKind.Local);

        Assert.Throws<InvalidDataException>(() =>
            M3DatabaseUtcClock.NormalizeUtc(value));
    }

    [Fact]
    public void Invalid_microsecond_precision_is_rejected()
    {
        var value = new DateTime(
            2026, 11, 25, 12, 0, 0,
            DateTimeKind.Utc).AddTicks(1);

        Assert.Throws<InvalidDataException>(() =>
            M3DatabaseUtcClock.NormalizeUtc(value));
    }

    [Fact]
    public void Default_database_value_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() =>
            M3DatabaseUtcClock.NormalizeUtc(default));
    }

    [Fact]
    public async Task Missing_transaction_fails_before_database_access()
    {
        using var context =
            BuildMindDesignTimeDbContextFactory.Create(
                DatabaseOptionsTests.ValidConnection);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new M3DatabaseUtcClock(context)
                .ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Cancellation_is_preserved()
    {
        using var context =
            BuildMindDesignTimeDbContextFactory.Create(
                DatabaseOptionsTests.ValidConnection);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new M3DatabaseUtcClock(context)
                .ReadAsync(new CancellationToken(true)));
    }
}
