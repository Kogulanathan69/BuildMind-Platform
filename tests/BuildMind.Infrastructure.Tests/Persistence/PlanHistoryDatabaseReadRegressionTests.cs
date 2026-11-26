using BuildMind.Application.Abstractions.Errors;
using BuildMind.Infrastructure.Persistence.Errors;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class PlanHistoryDatabaseReadRegressionTests
{
    [Fact]
    public async Task Database_timeout_maps_to_dependency_timeout()
    {
        var failure = new DbUpdateException(
            "synthetic", new TimeoutException());

        var actual = await Assert.ThrowsAsync<DependencyFailureException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Task.FromException<int>(failure),
                CancellationToken.None));

        Assert.Equal(DependencyFailureKind.Timeout, actual.Kind);
    }

    [Fact]
    public async Task Caller_cancellation_is_preserved()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Task.FromCanceled<int>(source.Token),
                source.Token));
    }

    [Fact]
    public async Task Nested_cancellation_is_not_relabelled_as_database_outage()
    {
        var failure = new DbUpdateException(
            "synthetic", new TaskCanceledException());

        var actual = await Assert.ThrowsAsync<DbUpdateException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Task.FromException<int>(failure),
                CancellationToken.None));

        Assert.Same(failure, actual);
    }

    [Fact]
    public async Task Unknown_commit_outcome_is_preserved()
    {
        var failure = new TransactionOutcomeUnknownException(
            new DbUpdateException("synthetic", new TimeoutException()));

        var actual = await Assert.ThrowsAsync<TransactionOutcomeUnknownException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Task.FromException<int>(failure),
                CancellationToken.None));

        Assert.Same(failure, actual);
    }

    [Fact]
    public async Task Unconfirmed_rollback_is_preserved()
    {
        var failure = new TransactionRollbackUncertainException(
            new DbUpdateException("synthetic"), new IOException());

        var actual = await Assert.ThrowsAsync<TransactionRollbackUncertainException>(
            () => PlanHistoryDatabaseRead.RunAsync(
                () => Task.FromException<int>(failure),
                CancellationToken.None));

        Assert.Same(failure, actual);
    }
}