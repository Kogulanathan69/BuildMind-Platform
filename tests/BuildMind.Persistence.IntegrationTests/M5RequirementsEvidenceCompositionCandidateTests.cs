using System.Data;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Domain.ValueObjects;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Repositories.Requirements;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M5RequirementsEvidenceCompositionCandidateTests
{
    private static readonly DateTimeOffset Now =
        new DateTimeOffset(
            2026, 11, 26, 8, 0, 0, TimeSpan.Zero)
            .AddTicks(1234560);

    private static readonly Guid PlanId = Guid.NewGuid();
    private static readonly Guid CandidateId = Guid.NewGuid();

    private const string Catalogue = "synthetic-catalogue";
    private const string Version = "synthetic-recovery-v1";

    private static readonly string Geometry = new('A', 64);

    [Fact]
    public async Task EC01_persisted_current_snapshot_matches_binding()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);

        var first = Revision(project, 1);

        await SaveAsync(db, actor, null, first);

        var scope = Scope(project, actor);

        // Build the claimed binding from a separate
        // authoritative persisted snapshot retrieval.
        M5RequirementsEvidenceBindingCandidate claim;

        await using (var read = Context(db))
        {
            await using var tx =
                await read.Database.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted);

            var current =
                await new M5RequirementsRevisionProviderCandidate(read)
                    .GetCurrentAsync(scope, default);

            Assert.Equal(
                M5ApplicableRequirementsStatus.Current,
                current.Status);

            Assert.NotNull(current.Snapshot);

            claim = Bind(current.Snapshot!);

            await tx.RollbackAsync();
        }

        Assert.Equal(
            M5EvidenceCompositionStatus.InputsMatch,
            await VerifyAsync(db, scope, first.Id, claim));
    }

    [Fact]
    public async Task EC02_previous_revision_is_stale()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);

        var first = Revision(project, 1);
        var second = Revision(project, 2);

        await SaveAsync(db, actor, null, first);

        var claim = Bind(first);

        await SaveAsync(db, actor, first.Id, second);

        Assert.Equal(
            M5EvidenceCompositionStatus.Stale,
            await VerifyAsync(
                db, Scope(project, actor), first.Id, claim));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EC03_wrong_actor_or_version_is_denied(
        bool wrongActor)
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);

        var first = Revision(project, 1);

        await SaveAsync(db, actor, null, first);

        var scope = wrongActor
            ? Scope(project, Guid.NewGuid())
            : Scope(project, actor, 2);

        Assert.Equal(
            M5EvidenceCompositionStatus.Denied,
            await VerifyAsync(
                db, scope, first.Id, Bind(first)));
    }

    [Fact]
    public async Task EC04_missing_head_is_rejected()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);

        var first = Revision(project, 1);

        Assert.Equal(
            M5EvidenceCompositionStatus.Missing,
            await VerifyAsync(
                db,
                Scope(project, actor),
                first.Id,
                Bind(first)));
    }

    [Fact]
    public async Task EC05_caller_transaction_is_required()
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);

        var first = Revision(project, 1);

        await SaveAsync(db, actor, null, first);

        await using var context = Context(db);

        var candidate =
            new M5RequirementsEvidenceCompositionCandidate(context);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => candidate.VerifyAsync(
                Scope(project, actor),
                first.Id,
                PlanId,
                CandidateId,
                Catalogue,
                Version,
                Geometry,
                Bind(first),
                default));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task EC06_tampered_binding_is_rejected(int field)
    {
        await using var db = await CreateAsync();
        var (project, actor) = await SeedAsync(db);

        var first = Revision(project, 1);

        await SaveAsync(db, actor, null, first);

        var claim = Bind(first);

        claim = field switch
        {
            0 => claim with
            {
                SnapshotSha256 = new string('B', 64)
            },

            1 => claim with
            {
                GeometrySha256 = new string('C', 64)
            },

            2 => claim with
            {
                CandidateId = Guid.NewGuid()
            },

            3 => claim with
            {
                CatalogueIdentity = "unapproved-catalogue"
            },

            _ => throw new ArgumentOutOfRangeException(
                nameof(field))
        };

        Assert.Equal(
            M5EvidenceCompositionStatus.BindingMismatch,
            await VerifyAsync(
                db,
                Scope(project, actor),
                first.Id,
                claim));
    }

    private static M5RequirementsEvidenceBindingCandidate Bind(
        RequirementRevision revision)
        => M5RequirementsEvidenceBinding.Capture(
            revision,
            revision.ProjectId,
            PlanId,
            CandidateId,
            1,
            Catalogue,
            Version,
            Geometry);

    private static async Task<M5EvidenceCompositionStatus>
        VerifyAsync(
            DisposableMySqlDatabase db,
            ProjectAuthorizationSnapshot scope,
            Guid revision,
            M5RequirementsEvidenceBindingCandidate claim)
    {
        await using var c = Context(db);

        await using var tx =
            await c.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted);

        var result =
            await new M5RequirementsEvidenceCompositionCandidate(c)
                .VerifyAsync(
                    scope,
                    revision,
                    PlanId,
                    CandidateId,
                    Catalogue,
                    Version,
                    Geometry,
                    claim,
                    default);

        await tx.RollbackAsync();

        return result;
    }

    private static ProjectAuthorizationSnapshot Scope(
        Guid project, Guid actor, long version = 1)
        => new(project, actor,
            new AuthorizationVersion(version));

    private static RequirementRevision Revision(
        Guid project, long number)
        => new(
            Guid.NewGuid(),
            project,
            number,
            "requirements-v1",
            Version,
            new RequirementContent(
                2,
                [
                    new RoomCount("bedroom", 3),
                    new RoomCount("kitchen", 1)
                ]),
            Now);

    private static BuildMindDbContext Context(
        DisposableMySqlDatabase db)
    {
        var builder =
            new DbContextOptionsBuilder<BuildMindDbContext>();

        MySqlContextOptions.Apply(
            builder, db.ConnectionString, 30);

        return new(builder.Options);
    }

    private static async Task<DisposableMySqlDatabase>
        CreateAsync()
    {
        var db = await DisposableMySqlDatabase.CreateAsync();

        try
        {
            await using var c = Context(db);
            await c.Database.MigrateAsync();
            return db;
        }
        catch
        {
            await db.DisposeAsync();
            throw;
        }
    }

    private static async Task<(Guid Project, Guid Actor)>
        SeedAsync(DisposableMySqlDatabase db)
    {
        await using var c = Context(db);

        var actor = Guid.NewGuid();
        var project = Guid.NewGuid();
        var email = $"{actor:N}@example.invalid";

        c.AddRange(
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
                Name = "synthetic evidence composition",
                Status = "Created",
                Revision = 1,
                CreatedAtUtc = Now
            });

        await c.SaveChangesAsync();

        return (project, actor);
    }

    private static async Task SaveAsync(
        DisposableMySqlDatabase db,
        Guid actor,
        Guid? expected,
        RequirementRevision revision)
    {
        await using var c = Context(db);

        var repository = new RequirementRevisionRepository(
            c,
            new TransactionRunner(
                new DbContextTransactionSource(c)));

        var outcome =
            await repository.TrySaveAuthorizedAtomicallyAsync(
                actor, 1, expected, revision, default);

        Assert.Equal(
            RequirementSaveStatus.Saved,
            outcome.Status);
    }
}