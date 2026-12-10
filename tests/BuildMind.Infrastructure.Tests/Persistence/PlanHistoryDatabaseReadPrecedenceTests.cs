using System.Reflection;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Infrastructure.Persistence.Errors;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class PlanHistoryDatabaseReadPrecedenceTests
{
    private static MySqlException ProviderError(
        int number, Exception? inner = null)
    {
        var constructor = typeof(MySqlException).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            null,
            new[] { typeof(string), typeof(int), typeof(Exception) },
            null);

        Assert.NotNull(constructor);

        var result = (MySqlException)constructor!.Invoke(
            new object?[] { "synthetic provider failure", number, inner });

        Assert.Equal(number, result.Number);
        return result;
    }

    private static Task<int> Fail(Exception error) =>
        Task.FromException<int>(error);

    [Fact]
    public async Task Provider_1042_with_nested_cancellation_and_active_caller_maps_503_kind()
    {
        var error = ProviderError(1042, new TaskCanceledException());

        var actual = await Assert.ThrowsAsync<DependencyFailureException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Equal(DependencyFailureKind.Unavailable, actual.Kind);
    }

    [Fact]
    public async Task Provider_1042_with_cancelled_caller_preserves_cancellation()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        var error = ProviderError(1042, new TaskCanceledException());

        var actual = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), source.Token));

        Assert.Equal(source.Token, actual.CancellationToken);
    }

    [Fact]
    public async Task Genuine_caller_cancellation_is_not_reclassified()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Task.FromCanceled<int>(source.Token),
                source.Token));
    }

    [Fact]
    public async Task Unknown_outcome_containing_1042_is_preserved()
    {
        var error = new TransactionOutcomeUnknownException(
            ProviderError(1042));

        var actual = await Assert.ThrowsAsync<TransactionOutcomeUnknownException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Same(error, actual);
    }

    [Fact]
    public async Task Unknown_outcome_with_1042_and_nested_cancellation_is_preserved()
    {
        var error = new TransactionOutcomeUnknownException(
            ProviderError(1042, new TaskCanceledException()));

        var actual = await Assert.ThrowsAsync<TransactionOutcomeUnknownException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Same(error, actual);
    }

    [Fact]
    public async Task Rollback_uncertainty_with_1042_and_nested_cancellation_is_preserved()
    {
        var error = new TransactionRollbackUncertainException(
            ProviderError(1042, new TaskCanceledException()),
            new IOException());

        var actual = await Assert.ThrowsAsync<TransactionRollbackUncertainException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Same(error, actual);
    }

    [Fact]
    public async Task Caller_cancellation_cannot_hide_uncertainty_inside_provider()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        var error = ProviderError(
            1042,
            new TransactionOutcomeUnknownException(new IOException()));

        var actual = await Assert.ThrowsAsync<MySqlException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), source.Token));

        Assert.Same(error, actual);
    }

    [Fact]
    public void Command_timeout_and_lock_wait_remain_distinct()
    {
        var command = PersistenceErrorClassifier.Classify(
            new DbUpdateException("synthetic", new TimeoutException()));

        var lockWait = PersistenceErrorClassifier.FromProviderError(
            1205, null);

        Assert.Equal(PersistenceFailureKind.CommandTimeout, command.Kind);
        Assert.Equal(PersistenceFailureKind.LockTimeout, lockWait.Kind);

        Assert.Equal(SharedErrorCodes.DependencyTimeout, command.DefaultCode);
        Assert.Equal(SharedErrorCodes.DependencyUnavailable, lockWait.DefaultCode);
    }

    [Fact]
    public async Task Lock_wait_maps_to_dependency_unavailable()
    {
        var error = ProviderError(1205);

        var actual = await Assert.ThrowsAsync<DependencyFailureException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Equal(DependencyFailureKind.Unavailable, actual.Kind);
    }

    [Fact]
    public async Task Non_database_timeout_is_not_reclassified()
    {
        var error = new TimeoutException("synthetic application timeout");

        var actual = await Assert.ThrowsAsync<TimeoutException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Same(error, actual);
    }

    [Fact]
    public async Task Unrelated_exception_is_not_reclassified()
    {
        var error = new InvalidOperationException("synthetic application failure");

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Same(error, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Provider_wrapped_rollback_uncertainty_is_preserved(bool cancelled)
    {
        using var source = new CancellationTokenSource();
        if (cancelled) source.Cancel();

        var error = ProviderError(1042,
            new TransactionRollbackUncertainException(
                new IOException(), new IOException()));

        var actual = await Assert.ThrowsAsync<MySqlException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), source.Token));

        Assert.Same(error, actual);
    }

    [Fact]
    public async Task Provider_wrapped_unknown_outcome_with_active_caller_is_preserved()
    {
        var error = ProviderError(1042,
            new TransactionOutcomeUnknownException(new IOException()));

        var actual = await Assert.ThrowsAsync<MySqlException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Same(error, actual);
    }

    [Fact]
    public async Task Direct_unknown_outcome_with_cancelled_caller_is_preserved()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        var error = new TransactionOutcomeUnknownException(
            ProviderError(1042));

        var actual = await Assert.ThrowsAsync<TransactionOutcomeUnknownException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), source.Token));

        Assert.Same(error, actual);
    }

    [Fact]
    public async Task Direct_rollback_uncertainty_with_cancelled_caller_is_preserved()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        var error = new TransactionRollbackUncertainException(
            ProviderError(1042), new IOException());

        var actual = await Assert.ThrowsAsync<TransactionRollbackUncertainException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), source.Token));

        Assert.Same(error, actual);
    }

    [Fact]
    public async Task Nested_cancellation_without_provider_is_not_an_outage()
    {
        var error = new DbUpdateException(
            "synthetic", new TaskCanceledException());

        var actual = await Assert.ThrowsAsync<DbUpdateException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Same(error, actual);
    }

    [Theory]
    [InlineData(1042)]
    [InlineData(1205)]
    public async Task Known_provider_failure_with_nested_timeout_maps_unavailable(int number)
    {
        var error = ProviderError(number, new TimeoutException());

        var actual = await Assert.ThrowsAsync<DependencyFailureException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Equal(DependencyFailureKind.Unavailable, actual.Kind);
    }

    [Fact]
    public async Task Database_command_timeout_maps_timeout_kind()
    {
        var error = new DbUpdateException(
            "synthetic", new TimeoutException());

        var actual = await Assert.ThrowsAsync<DependencyFailureException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Equal(DependencyFailureKind.Timeout, actual.Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Outer_cancellation_wrapping_provider_is_preserved(bool cancelled)
    {
        using var source = new CancellationTokenSource();
        if (cancelled) source.Cancel();

        var error = new OperationCanceledException(
            "Synthetic cancellation",
            ProviderError(1042),
            source.Token);

        var actual = await Assert.ThrowsAsync<OperationCanceledException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), source.Token));

        Assert.Same(error, actual);
        Assert.Equal(source.Token, actual.CancellationToken);
    }

    [Fact]
    public async Task Nested_cancellation_before_provider_is_preserved()
    {
        var error = new DbUpdateException(
            "synthetic",
            new OperationCanceledException(
                "synthetic cancellation",
                ProviderError(1042)));

        var actual = await Assert.ThrowsAsync<DbUpdateException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Same(error, actual);
    }

    [Theory]
    [InlineData(1042)]
    [InlineData(1205)]
    public async Task Earlier_command_timeout_is_not_overridden(int number)
    {
        var error = new DbUpdateException(
            "synthetic",
            new TimeoutException(
                "synthetic command timeout",
                ProviderError(number, new TimeoutException())));

        var actual = await Assert.ThrowsAsync<DependencyFailureException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Fail(error), CancellationToken.None));

        Assert.Equal(DependencyFailureKind.Timeout, actual.Kind);
    }
}
