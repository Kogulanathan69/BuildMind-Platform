using System.Data;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace BuildMind.Infrastructure.Tests.Persistence;

public sealed class M3MutationTransactionBoundaryTests
{
    [Fact]
    public async Task Missing_scope_is_rejected_before_transaction()
    {
        using var context = NewContext();
        var source = new NoTransactionSource();
        var boundary = new M3MutationTransactionBoundary(
            context, new TransactionRunner(source));

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            boundary.ExecuteAsync<int>(
                null!, _ => Task.FromResult(1), CancellationToken.None));

        Assert.Equal(0, source.Begins);
    }

    [Fact]
    public async Task Missing_operation_is_rejected_before_transaction()
    {
        using var context = NewContext();
        var source = new NoTransactionSource();
        var boundary = new M3MutationTransactionBoundary(
            context, new TransactionRunner(source));

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            boundary.ExecuteAsync<int>(
                Scope(), null!, CancellationToken.None));

        Assert.Equal(0, source.Begins);
    }

    [Fact]
    public async Task Cancelled_request_never_starts_transaction()
    {
        using var context = NewContext();
        var source = new NoTransactionSource();
        var boundary = new M3MutationTransactionBoundary(
            context, new TransactionRunner(source));

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            boundary.ExecuteAsync(
                Scope(), _ => Task.FromResult(1), cts.Token));

        Assert.Equal(0, source.Begins);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Terminal_invalid_session_never_starts_transaction(long version)
    {
        using var context = NewContext();
        var source = new NoTransactionSource();
        var boundary = new M3MutationTransactionBoundary(context, new TransactionRunner(source));
        Assert.Throws<M3MutationAuthorizationDeniedException>((Action)(() =>
        {
            _ = boundary.ExecuteCandidateTerminalAsync(Scope(), version, _ => Task.FromResult(1), CancellationToken.None);
        }));
        Assert.Equal(0, source.Begins);
    }

    [Fact]
    public async Task Terminal_cancelled_request_never_starts_transaction()
    {
        using var context = NewContext();
        var source = new NoTransactionSource();
        var boundary = new M3MutationTransactionBoundary(context, new TransactionRunner(source));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            boundary.ExecuteCandidateTerminalAsync(Scope(), 1, _ => Task.FromResult(1), new CancellationToken(true)));
        Assert.Equal(0, source.Begins);
    }

    [Fact]
    public void Terminal_missing_scope_never_starts_transaction()
    {
        using var context = NewContext();
        var source = new NoTransactionSource();
        var boundary = new M3MutationTransactionBoundary(context, new TransactionRunner(source));
        Assert.Throws<ArgumentNullException>((Action)(() =>
        {
            _ = boundary.ExecuteCandidateTerminalAsync<int>(null!, 1, _ => Task.FromResult(1), CancellationToken.None);
        }));
        Assert.Equal(0, source.Begins);
    }

    [Fact]
    public void Terminal_missing_operation_never_starts_transaction()
    {
        using var context = NewContext();
        var source = new NoTransactionSource();
        var boundary = new M3MutationTransactionBoundary(context, new TransactionRunner(source));
        Assert.Throws<ArgumentNullException>((Action)(() =>
        {
            _ = boundary.ExecuteCandidateTerminalAsync<int>(Scope(), 1, null!, CancellationToken.None);
        }));
        Assert.Equal(0, source.Begins);
    }

    private static BuildMindDbContext NewContext() =>
        new(new DbContextOptionsBuilder<BuildMindDbContext>().Options);

    private static AtomicMutationScope Scope() =>
        AtomicMutationScope.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            ProvisionalMutationOperation.CandidateCreate,
            Guid.NewGuid(), new AuthorizationVersion(1));

    private sealed class NoTransactionSource : IDbTransactionSource
    {
        public bool HasActiveTransaction => false;
        public int Begins { get; private set; }

        public void DiscardTrackedChanges() { }

        public Task<IDbContextTransaction> BeginTransactionAsync(
            IsolationLevel isolationLevel, CancellationToken cancellationToken)
        {
            Begins++;
            throw new InvalidOperationException(
                "Unexpected database transaction.");
        }
    }
}
