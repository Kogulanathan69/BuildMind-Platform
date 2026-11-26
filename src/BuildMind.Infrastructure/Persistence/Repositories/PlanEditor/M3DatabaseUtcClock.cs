using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;

/// <summary>
/// Reads MySQL UTC time with microsecond precision.
/// Must run inside the caller's protected transaction.
/// Does not independently establish project authorization.
/// Not registered for production.
/// </summary>
internal sealed class M3DatabaseUtcClock(BuildMindDbContext context)
{
    internal async Task<DateTimeOffset> ReadAsync(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException(
                "Database clock requires an active protected transaction.");

        var rows = await context.Database
            .SqlQueryRaw<DateTime>(
                "SELECT UTC_TIMESTAMP(6) AS Value")
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        if (rows.Count != 1)
            throw new InvalidDataException(
                "Unexpected database clock response.");

        return NormalizeUtc(rows[0]);
    }

    internal static DateTimeOffset NormalizeUtc(DateTime value)
    {
        if (value.Kind == DateTimeKind.Local)
            throw new InvalidDataException(
                "Local clock values are not accepted.");

        if (value == DateTime.MinValue ||
            value.Ticks % 10 != 0)
            throw new InvalidDataException(
                "Invalid database UTC precision or value.");

        return new DateTimeOffset(
            DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }
}
