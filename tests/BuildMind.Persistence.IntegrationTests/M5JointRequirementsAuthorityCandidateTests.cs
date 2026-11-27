using System.Data;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Application.Features.Requirements.Contracts;
using BuildMind.Application.Features.Requirements.Integration;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M5JointRequirementsAuthorityCandidateTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 11, 26, 8, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestAuthority(
        BuildMindDbContext expectedContext,
        M5AuthorityObservation? observation)
        : IM5JointRequirementsAuthorityCandidate
    {
        internal int Calls { get; private set; }

        public Task<M5AuthorityObservation?> ReadAsync(
            BuildMindDbContext context,
            ProjectAuthorizationSnapshot scope,
            M5AuthorityRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Assert.Same(expectedContext, context);
            Assert.NotNull(context.Database.CurrentTransaction);

            Calls++;

            return Task.FromResult(observation);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(22)]
    [InlineData(23)]
    [InlineData(24)]
    [InlineData(25)]
    [InlineData(26)]
    [InlineData(27)]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(30)]
    public async Task JA01_joint_authority_scenarios(int scenario)
    {
        await using var db =
            await DisposableMySqlDatabase.CreateAsync();

        await using (var setup = Context(db))
        {
            await setup.Database.MigrateAsync();
        }

        var project = Guid.NewGuid();
        var actor = Guid.NewGuid();

        var email = $"{actor:N}@example.invalid";

        var revision = new RequirementRevision(
            Guid.NewGuid(),
            project,
            1,
            "requirements-v1",
            "synthetic-authority-v1",
            new RequirementContent(
                1,
                [new RoomCount("bedroom", 1)],
                designMethod: "METHOD"),
            Now.AddHours(-1));

        await using (var seed = Context(db))
        {
            seed.AddRange(
                new UserRecord
                {
                    Id = actor,
                    Email = email,
                    NormalizedEmail = email.ToUpperInvariant(),
                    PasswordHash = "synthetic",
                    IsActive = true,
                    CreatedAtUtc = Now
                },
                new ProjectRecord
                {
                    Id = project,
                    OwnerId = actor,
                    Name = "synthetic authority",
                    Status = "Created",
                    Revision = 1,
                    CreatedAtUtc = Now
                });

            await seed.SaveChangesAsync();

            var repo = new RequirementRevisionRepository(
                seed,
                new TransactionRunner(
                    new DbContextTransactionSource(seed)));

            var saved =
                await repo.TrySaveAuthorizedAtomicallyAsync(
                    actor, 1, null, revision, default);

            Assert.Equal(
                RequirementSaveStatus.Saved,
                saved.Status);
        }

        var scope = new ProjectAuthorizationSnapshot(
            project,
            actor,
            new AuthorizationVersion(1));

        var request = new M5AuthorityRequest(
            Guid.NewGuid(),
            M5ConsumingOperation.FinalPlanConfirmation,
            revision.Id,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "synthetic-catalogue",
            revision.CatalogueVersion,
            new string('A', 64));

        var binding = M5RequirementsEvidenceBinding.Capture(
            revision,
            project,
            request.PlanId,
            request.CandidateId,
            1,
            request.CatalogueIdentity,
            request.CatalogueVersion,
            request.GeometrySha256);

        var catalogue = new RequirementCatalogue(
            revision.CatalogueVersion,
            revision.SchemaVersion,
            new(1, 2),
            [new("bedroom", new(1, 3), true)],
            [],
            [],
            ["METHOD"],
            true);

        var readiness = new RequirementReadinessContext(
            project,
            actor,
            request.LandRevisionId,
            revision,
            catalogue,
            true);

        var confirmation = new M5ConfirmationObservation(
            Guid.NewGuid(),
            project,
            revision.Id,
            revision.RevisionNumber,
            binding.SnapshotSha256,
            Now.AddMinutes(-10));

        var validation = new M5TrustedValidationObservation(
            Guid.NewGuid(),
            "synthetic-validator",
            "synthetic-provider",
            "v1",
            request.OperationId,
            request.Operation,
            request.LandRevisionId,
            confirmation.ConfirmationId,
            RequirementReadinessStatus.Ready,
            binding,
            true,
            Now.AddMinutes(-5));

        var policy = new M5ConfirmationPolicyObservation(
            request.OperationId, request.Operation, revision.Id,
            "synthetic-policy-v1", M5ConfirmationRequirement.Required);

        M5AuthorityObservation? observation =
            new(1, request.CatalogueIdentity,
                readiness, confirmation, validation, policy);

        // Test-only stage decisions. They are not the production lifecycle.
        if (scenario is 18 or 19 or 20 or 21 or 25 or 26)
        {
            var operation = scenario switch
            {
                19 => M5ConsumingOperation.CandidateApply,
                20 => M5ConsumingOperation.AiEditProposal,
                _ => M5ConsumingOperation.CandidateCreate
            };
            request = request with { Operation = operation };
            policy = policy with
            {
                Operation = operation,
                Requirement = scenario == 21
                    ? M5ConfirmationRequirement.Required
                    : M5ConfirmationRequirement.NotRequired
            };
            validation = validation with { Operation = operation };
            observation = observation! with
            {
                ConfirmationPolicy = policy,
                Confirmation = scenario == 26 ? confirmation : null,
                Validation = validation with
                {
                    ConfirmationId = scenario is 25 or 26
                        ? confirmation.ConfirmationId : null
                }
            };
        }

        var expected =
            M5JointAuthorityStatus.AuthorityChecksMatch;

        switch (scenario)
        {
            case 0:
                break;

            case 1:
                observation = null;
                expected = M5JointAuthorityStatus.AuthorityUnavailable;
                break;

            case 2:
                observation = observation! with
                { Confirmation = null };
                expected = M5JointAuthorityStatus.ConfirmationRequired;
                break;

            case 3:
                observation = observation! with
                {
                    Confirmation = confirmation with
                    { RequirementsRevisionId = Guid.NewGuid() }
                };
                expected = M5JointAuthorityStatus.ConfirmationMismatch;
                break;

            case 4:
                observation = observation! with
                {
                    Confirmation = confirmation with
                    { SnapshotSha256 = new string('B', 64) }
                };
                expected = M5JointAuthorityStatus.ConfirmationMismatch;
                break;

            case 5:
                observation = observation! with
                { ReadinessContext = null };
                expected = M5JointAuthorityStatus.ReadinessRejected;
                break;

            case 6:
                observation = observation! with
                {
                    ReadinessContext = readiness with
                    { ConfirmedLandRevisionId = Guid.NewGuid() }
                };
                expected = M5JointAuthorityStatus.ReadinessRejected;
                break;

            case 7:
                observation = observation! with
                {
                    ReadinessContext = readiness with
                    { AuthenticatedUserId = Guid.NewGuid() }
                };
                expected = M5JointAuthorityStatus.ReadinessRejected;
                break;

            case 8:
                observation = observation! with
                {
                    ReadinessContext = readiness with
                    { Catalogue = null }
                };
                expected = M5JointAuthorityStatus.ReadinessRejected;
                break;

            case 9:
                observation = observation! with
                { Validation = null };
                expected = M5JointAuthorityStatus.ValidationRequired;
                break;

            case 10:
                observation = observation! with
                {
                    Validation = validation with
                    { Passed = false }
                };
                expected = M5JointAuthorityStatus.ValidationRejected;
                break;

            case 11:
                observation = observation! with
                {
                    Validation = validation with
                    { ValidatorSource = "" }
                };
                expected = M5JointAuthorityStatus.ValidationRejected;
                break;

            case 12:
                observation = observation! with
                {
                    Validation = validation with
                    { OperationId = Guid.NewGuid() }
                };
                expected = M5JointAuthorityStatus.ValidationRejected;
                break;

            case 13:
                observation = observation! with
                {
                    Validation = validation with
                    {
                        Binding = binding with
                        { GeometrySha256 = new string('C', 64) }
                    }
                };
                expected = M5JointAuthorityStatus.BindingMismatch;
                break;

            case 14:
                observation = observation! with
                { AuthorizationVersion = 2 };
                expected = M5JointAuthorityStatus.AuthorityMismatch;
                break;

            case 15:
                observation = observation! with
                {
                    Validation = validation with
                    { ValidatedAtUtc = Now.AddHours(1) }
                };
                expected = M5JointAuthorityStatus.ValidationRejected;
                break;

            case 16:
                scope = new ProjectAuthorizationSnapshot(
                    project, actor,
                    new AuthorizationVersion(2));

                expected = M5JointAuthorityStatus.Denied;
                break;

            case 17:
                request = request with
                { RequirementsRevisionId = Guid.NewGuid() };

                expected = M5JointAuthorityStatus.Stale;
                break;

            case 18:
            case 19:
            case 20:
            case 26:
                break;
            case 21:
                expected = M5JointAuthorityStatus.ConfirmationRequired;
                break;
            case 22:
                observation = observation! with { ConfirmationPolicy = null };
                expected = M5JointAuthorityStatus.AuthorityUnavailable;
                break;
            case 23:
                observation = observation! with
                { ConfirmationPolicy = policy with { Requirement = (M5ConfirmationRequirement)999 } };
                expected = M5JointAuthorityStatus.AuthorityMismatch;
                break;
            case 24:
                observation = observation! with
                { ConfirmationPolicy = policy with { Requirement = M5ConfirmationRequirement.NotRequired } };
                expected = M5JointAuthorityStatus.AuthorityMismatch;
                break;
            case 25:
                expected = M5JointAuthorityStatus.ValidationRejected;
                break;
            case 27:
                observation = observation! with
                { ConfirmationPolicy = policy with { Operation = M5ConsumingOperation.CandidateApply } };
                expected = M5JointAuthorityStatus.AuthorityMismatch;
                break;
            case 28:
                observation = observation! with
                { ConfirmationPolicy = policy with { OperationId = Guid.NewGuid() } };
                expected = M5JointAuthorityStatus.AuthorityMismatch;
                break;
            case 29:
                observation = observation! with
                { ConfirmationPolicy = policy with { RequirementsRevisionId = Guid.NewGuid() } };
                expected = M5JointAuthorityStatus.AuthorityMismatch;
                break;
            case 30:
                observation = observation! with
                { ConfirmationPolicy = policy with { PolicyVersion = "" } };
                expected = M5JointAuthorityStatus.AuthorityMismatch;
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(scenario));
        }

        await using var context = Context(db);

        await using var transaction =
            await context.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted);

        var provider = new TestAuthority(context, observation);

        var gate = new M5JointRequirementsAuthorityCandidate(
            context, provider, new Clock());

        var result = await gate.VerifyAsync(
            scope, request, default);

        Assert.Equal(expected, result.Status);

        if (expected == M5JointAuthorityStatus.AuthorityChecksMatch)
        {
            Assert.NotNull(result.Snapshot);
            Assert.Equal(
                revision.Id,
                result.Snapshot!.RequirementsRevisionId);

            Assert.Equal(
                request.LandRevisionId,
                result.Snapshot.LandRevisionId);

            Assert.Equal(observation!.Confirmation?.ConfirmationId,
                result.ConfirmationId);

            Assert.Equal(
                validation.ValidationId,
                result.ValidationId!.Value);
        }
        else
        {
            Assert.Null(result.Snapshot);
            Assert.Null(result.ConfirmationId);
            Assert.Null(result.ValidationId);
        }

        Assert.Equal(
            scenario is 16 or 17 ? 0 : 1,
            provider.Calls);

        Assert.Same(
            transaction,
            context.Database.CurrentTransaction);

        await transaction.RollbackAsync();
    }

    private static BuildMindDbContext Context(
        DisposableMySqlDatabase db)
    {
        var builder =
            new DbContextOptionsBuilder<BuildMindDbContext>();

        MySqlContextOptions.Apply(
            builder, db.ConnectionString, 30);

        return new(builder.Options);
    }
}