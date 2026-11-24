using BuildMind.Application.Features.Requirements.Integration;

namespace BuildMind.Requirements.Tests.Contracts;

/// <summary>
/// Isolated M5 boundary-hardening checks. These are contract-only tests;
/// they are NOT proof of database isolation, durable idempotency or production readiness.
/// </summary>
public sealed class M5ApprovalIndependentBoundaryTests
{
    [Fact]
    public void Scope_NullExpectedRevision_IsAllowedForFirstWrite()
    {
        var scope = new IsolatedRequirementMutationScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null);
        Assert.Null(scope.ExpectedRequirementRevisionId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Scope_RejectsEmptyIdentifiers(int index)
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        ids[index] = Guid.Empty;
        Assert.Throws<ArgumentException>(() => new IsolatedRequirementMutationScope(ids[0], ids[1], ids[2], ids[3]));
    }

    [Theory]
    [InlineData(IsolatedRequirementMutationStatus.AccessDenied)]
    [InlineData(IsolatedRequirementMutationStatus.AuthorizationChanged)]
    [InlineData(IsolatedRequirementMutationStatus.RequirementRevisionConflict)]
    [InlineData(IsolatedRequirementMutationStatus.ProjectNotFound)]
    [InlineData(IsolatedRequirementMutationStatus.DependencyUnavailable)]
    [InlineData(IsolatedRequirementMutationStatus.DependencyTimeout)]
    [InlineData(IsolatedRequirementMutationStatus.CommitOutcomeUnknown)]
    public void NonSuccess_RejectsLeakedRevisionId(IsolatedRequirementMutationStatus status)
    {
        Assert.Throws<ArgumentException>(() => new IsolatedRequirementMutationOutcome(status, Guid.NewGuid()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Saved_RequiresRealRevisionId(string? marker)
    {
        Guid? revision = marker is null ? null : Guid.Empty;
        Assert.Throws<ArgumentException>(() => new IsolatedRequirementMutationOutcome(IsolatedRequirementMutationStatus.Saved, revision));
    }

    [Fact]
    public void Saved_PreservesExactRevisionId()
    {
        var id = Guid.NewGuid();
        var result = new IsolatedRequirementMutationOutcome(IsolatedRequirementMutationStatus.Saved, id);
        Assert.Equal(IsolatedRequirementMutationStatus.Saved, result.Status);
        Assert.Equal(id, result.SavedRequirementRevisionId);
    }

    [Fact]
    public void Boundary_ExposesNoWritableIdentityFields()
    {
        var scope = typeof(IsolatedRequirementMutationScope);
        foreach (var name in new[] { "ProjectId", "TrustedActorId", "OperationId", "ExpectedRequirementRevisionId" })
        {
            var property = scope.GetProperty(name);
            Assert.NotNull(property);
            Assert.Null(property!.SetMethod);
        }
    }

    [Fact]
    public void MutationPort_ExposesNoDirectDatabaseParameters()
    {
        var method = typeof(IIsolatedAtomicRequirementMutationPort).GetMethod("ExecuteAsync");
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Equal(2, parameters.Length);
        Assert.Equal(typeof(IsolatedRequirementMutationScope), parameters[0].ParameterType);
        Assert.Equal(typeof(CancellationToken), parameters[1].ParameterType);
    }
}