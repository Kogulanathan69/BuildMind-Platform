using BuildMind.Application.Features.ArchitectRequests.Contracts;
using BuildMind.Application.Features.ArchitectRequests.Services;
using BuildMind.Domain.Entities;

namespace BuildMind.Workflow.Tests;

public sealed class ArchitectRequestDocumentBudgetTests
{
    private static IEnumerable<Guid> GenerateUnbounded(Action onItem)
    {
        while (true)
        {
            onItem();
            yield return Guid.NewGuid();
        }
    }

    [Fact]
    public void UnboundedInputStopsAtMaximumPlusOne()
    {
        var readCount = 0;
        var maximum = ArchitectWorkflowCandidate.MaximumDocuments;

        var input = new CreateArchitectRequestDto(
            Guid.NewGuid(),
            null,
            GenerateUnbounded(() =>
            {
                readCount++;
                if (readCount > maximum + 1)
                    throw new InvalidOperationException(
                        "Input enumerated beyond limit.");
            }),
            true,
            "test-v1");

        Assert.NotNull(input.DocumentIds);
        Assert.Equal(maximum + 1, input.DocumentIds.Count);
        Assert.Equal(maximum + 1, readCount);
    }

    [Fact]
    public async Task OversizedInputNeverCallsPersistenceBoundary()
    {
        var maximum = ArchitectWorkflowCandidate.MaximumDocuments;
        var readCount = 0;

        var input = new CreateArchitectRequestDto(
            Guid.NewGuid(),
            null,
            GenerateUnbounded(() =>
            {
                readCount++;
                if (readCount > maximum + 1)
                    throw new InvalidOperationException(
                        "Input enumerated beyond limit.");
            }),
            true,
            "test-v1");

        var boundary = new RejectIfCalledBoundary();

        var workflow = new ArchitectWorkflowCandidate(
            boundary,
            TimeProvider.System);

        var result = await workflow.CreateAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            input);

        Assert.Equal(ArchitectOutcome.Invalid, result.Outcome);
        Assert.Null(result.Request);
        Assert.Equal(0, boundary.CreateCalls);
        Assert.Equal(maximum + 1, readCount);
    }

    [Fact]
    public void ExactMaximumSelectionRemainsImmutableSnapshot()
    {
        var maximum = ArchitectWorkflowCandidate.MaximumDocuments;

        var documents = Enumerable.Range(0, maximum)
            .Select(_ => Guid.NewGuid())
            .ToArray();

        var originalFirst = documents[0];

        var input = new CreateArchitectRequestDto(
            Guid.NewGuid(),
            null,
            documents,
            true,
            "test-v1");

        Assert.NotNull(input.DocumentIds);
        Assert.Equal(maximum, input.DocumentIds.Count);

        documents[0] = Guid.NewGuid();

        Assert.Equal(originalFirst, input.DocumentIds[0]);
        Assert.NotEqual(documents[0], input.DocumentIds[0]);
    }

    private sealed class RejectIfCalledBoundary :
        IArchitectWorkflowBoundaryCandidate
    {
        public int CreateCalls { get; private set; }

        public Task<ArchitectReceipt> CreateAsync(
            Guid actor,
            ArchitectRequest proposed,
            CancellationToken token)
        {
            CreateCalls++;
            throw new InvalidOperationException(
                "Invalid input reached persistence boundary.");
        }

        public Task<ArchitectReceipt> ReadAsync(
            Guid actor,
            Guid project,
            Guid request,
            CancellationToken token)
            => throw new NotSupportedException();

        public Task<ArchitectListReceipt> ListAsync(
            Guid actor,
            Guid project,
            int maximum,
            CancellationToken token)
            => throw new NotSupportedException();

        public Task<ArchitectReceipt> WithdrawAsync(
            Guid actor,
            Guid project,
            Guid request,
            long version,
            CancellationToken token)
            => throw new NotSupportedException();
    }
}