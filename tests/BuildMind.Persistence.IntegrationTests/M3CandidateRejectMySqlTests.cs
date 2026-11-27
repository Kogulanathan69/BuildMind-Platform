using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using BuildMind.API.Endpoints.PlanEditor;
using BuildMind.API.Errors;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Auth.Abstractions;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Mutations;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.Identity;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Repositories.PlanEditor;
using BuildMind.Infrastructure.Persistence.Transactions;
using BuildMind.Persistence.IntegrationTests.Support;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using BuildMind.Infrastructure.Persistence.Errors;
using BuildMind.Infrastructure.Persistence.Repositories.Projects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M3CandidateRejectMySqlTests
{
    [Fact]
    public async Task Kestrel_JWT_session_and_live_MySQL_execute_reject_replay_and_revocation()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using (var seed = fixture.Context())
        {
            seed.Add(new AtomicMutationReceiptRecord
            {
                ProjectId = fixture.ProjectId,
                PlanId = fixture.PlanId,
                OperationId = fixture.CandidateId,
                Operation = AtomicReceiptOperation.CandidateApply,
                FingerprintProfileVersion = 1,
                Fingerprint = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                AuthenticatedActorId = fixture.OwnerId,
                AuthorizationVersion = 1,
                DurableOutcomeId = Guid.NewGuid(),
                OutcomePayloadVersion = 1,
                OutcomePayloadJson = "{}",
                RecordedAtUtc = Fixture.WholeMicroseconds(DateTimeOffset.UtcNow),
            });
            await seed.SaveChangesAsync();
        }
        var jwt = new JwtOptions
        {
            Issuer = "candidate-reject-kestrel",
            Audience = "candidate-reject-kestrel",
            SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        };
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = JwtValidationParametersFactory.Create(jwt);
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        if (!JwtSubjectValidator.IsValid(context.Principal))
                            context.Fail("Invalid authentication identity.");
                        return Task.CompletedTask;
                    },
                };
            });
        builder.Services.AddAuthorization();
        builder.Services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = ProblemDetailsDefaults.Apply);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();
        builder.Services.AddScoped(_ => fixture.Context());
        builder.Services.AddScoped<IDbTransactionSource, DbContextTransactionSource>();
        builder.Services.AddScoped<TransactionRunner>();
        builder.Services.AddScoped<IUserSecurityStateReader, UserSessionStore>();
        builder.Services.AddM3RevisionHistoryPersistence();
        builder.Services.AddM3CandidateRejectPersistence();
        builder.Services.AddScoped<IPlanRevisionHistoryService, PlanRevisionHistoryService>();

        await using var app = builder.Build();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseMiddleware<ActiveSessionMiddleware>();
        app.UseAuthorization();
        new CandidateRejectEndpointModule().MapEndpoints(app.MapGroup("/api/v1"));
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var route = $"/api/v1/projects/{fixture.ProjectId}/plans/{fixture.PlanId}/candidates/{fixture.CandidateId}/reject";
        using var anonymous = await client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        Authenticate(fixture.OwnerId);
        using var first = await client.PostAsync(route, null);
        using var replay = await client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);

        using var crossProject = await client.PostAsync(
            $"/api/v1/projects/{Guid.NewGuid()}/plans/{fixture.PlanId}/candidates/{fixture.CandidateId}/reject",
            null);
        Assert.Equal(HttpStatusCode.NotFound, crossProject.StatusCode);

        Authenticate(fixture.OutsiderId);
        using var outsider = await client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.NotFound, outsider.StatusCode);

        Authenticate(fixture.OwnerId);
        await using (var writer = fixture.Context())
        {
            await writer.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE users SET is_active = 0 WHERE id = {fixture.OwnerId}");
        }
        using var disabled = await client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);

        await using (var writer = fixture.Context())
        {
            await writer.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE users SET is_active = 1, token_version = 2 WHERE id = {fixture.OwnerId}");
        }
        using var revoked = await client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);

        Authenticate(fixture.OwnerId, tokenVersion: 2);
        using var renewedSessionReplay = await client.PostAsync(route, null);
        Assert.Equal(HttpStatusCode.OK, renewedSessionReplay.StatusCode);

        await using var check = fixture.Context();
        Assert.Equal(CandidatePreviewStatus.Rejected,
            (await check.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
        var receipts = await check.Set<AtomicMutationReceiptRecord>().ToListAsync();
        Assert.Equal(2, receipts.Count);
        var rejectReceipt = Assert.Single(
            receipts, receipt => receipt.Operation == AtomicReceiptOperation.CandidateReject);
        Assert.NotEqual(fixture.CandidateId, rejectReceipt.OperationId);
        Assert.Equal(fixture.CandidateId, rejectReceipt.DurableOutcomeId);

        void Authenticate(Guid id, long tokenVersion = 1)
        {
            var user = User.Restore(
                id,
                "reject-token@example.invalid",
                "REJECT-TOKEN@EXAMPLE.INVALID",
                "synthetic",
                null,
                null,
                true,
                DateTimeOffset.UtcNow,
                tokenVersion);
            var issuer = new JwtAccessTokenIssuer(jwt, TimeProvider.System);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer", issuer.Issue(user).AccessToken);
        }
    }

    [Fact]
    public async Task Reject_commits_candidate_and_receipt_then_replays_exact_outcome()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var context = fixture.Context();
        var port = Port(context, fixture.OwnerId);
        var request = fixture.Request();

        var first = await port.RejectCandidateAsync(request, default);
        var replay = await port.RejectCandidateAsync(request, default);

        Assert.Equal(AtomicMutationStatus.Succeeded, first.Result.Status);
        Assert.Equal(AtomicMutationStatus.MatchingDuplicate, replay.Result.Status);
        Assert.Equal(CandidatePreviewStatus.Rejected, first.Candidate!.State);
        Assert.Equal(first.Candidate.CandidateId, replay.Candidate!.CandidateId);
        Assert.Equal(first.Candidate.ProjectId, replay.Candidate.ProjectId);
        Assert.Equal(first.Candidate.PlanId, replay.Candidate.PlanId);
        Assert.Equal(first.Candidate.State, replay.Candidate.State);
        Assert.Equal(first.Candidate.GeometryHash, replay.Candidate.GeometryHash);
        Assert.Equal(
            first.Candidate.ValidationEvidenceId,
            replay.Candidate.ValidationEvidenceId);

        context.ChangeTracker.Clear();
        var candidate = await context.Set<PlanEditCandidateRecord>().SingleAsync();
        var receipt = await context.Set<AtomicMutationReceiptRecord>().SingleAsync();
        Assert.Equal(CandidatePreviewStatus.Rejected, candidate.Status);
        Assert.Equal(fixture.CandidateId, receipt.DurableOutcomeId);
        Assert.Equal(AtomicReceiptOperation.CandidateReject, receipt.Operation);
    }

    [Fact]
    public async Task Same_operation_with_conflicting_fingerprint_is_rejected_without_mutation()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var context = fixture.Context();
        var port = Port(context, fixture.OwnerId);

        Assert.Equal(
            AtomicMutationStatus.Succeeded,
            (await port.RejectCandidateAsync(fixture.Request(), default)).Result.Status);

        var conflict = await port.RejectCandidateAsync(
            fixture.Request("DIFFERENT_REASON"), default);

        Assert.Equal(AtomicMutationStatus.FingerprintConflict, conflict.Result.Status);
        Assert.Null(conflict.Candidate);
        Assert.Equal(1, await context.Set<AtomicMutationReceiptRecord>().CountAsync());
    }

    [Fact]
    public async Task Authorized_reconciliation_confirms_exact_durable_receipt_without_retry()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var context = fixture.Context();
        var port = Port(context, fixture.OwnerId);
        var request = fixture.Request();
        Assert.Equal(
            AtomicMutationStatus.Succeeded,
            (await port.RejectCandidateAsync(request, default)).Result.Status);

        var reference = new ReconciliationReference(
            request.Scope.PlanId,
            request.CurrentAuthorization,
            request.Mutation);
        var reconciliation = await port.ReconcileAsync(
            AtomicMutationReconciliationRequest.Create(
                reference, request.CurrentAuthorization),
            default);

        Assert.Equal(ReconciliationStatus.CommittedMatching, reconciliation.Status);
        Assert.Equal(fixture.CandidateId, reconciliation.CommittedEvidence!.DurableOutcomeId);
        Assert.False(reconciliation.AllowsAutomaticRetry);
    }

    [Fact]
    public async Task Persisted_integrity_failure_rolls_back_and_writes_no_receipt()
    {
        await using var fixture = await Fixture.CreateAsync(tampered: true);
        await using var context = fixture.Context();

        var result = await Port(context, fixture.OwnerId).RejectCandidateAsync(fixture.Request(), default);

        Assert.Equal(AtomicMutationStatus.InvalidDependencyResponse, result.Result.Status);
        context.ChangeTracker.Clear();
        Assert.Equal(
            CandidatePreviewStatus.Pending,
            (await context.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
        Assert.Empty(await context.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Fact]
    public async Task Concurrent_same_operation_has_one_commit_and_one_matching_replay()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var firstContext = fixture.Context();
        await using var secondContext = fixture.Context();
        var request = fixture.Request();

        var outcomes = await Task.WhenAll(
            Port(firstContext, fixture.OwnerId).RejectCandidateAsync(request, default),
            Port(secondContext, fixture.OwnerId).RejectCandidateAsync(request, default));

        Assert.Single(outcomes, outcome => outcome.Result.Status == AtomicMutationStatus.Succeeded);
        Assert.Single(outcomes, outcome => outcome.Result.Status == AtomicMutationStatus.MatchingDuplicate);

        await using var check = fixture.Context();
        Assert.Equal(1, await check.Set<AtomicMutationReceiptRecord>().CountAsync());
        Assert.Equal(
            CandidatePreviewStatus.Rejected,
            (await check.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
    }

    [Fact]
    public async Task Concurrent_conflicting_fingerprints_have_one_commit_and_one_conflict()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var firstContext = fixture.Context();
        await using var secondContext = fixture.Context();

        var outcomes = await Task.WhenAll(
            Port(firstContext, fixture.OwnerId).RejectCandidateAsync(fixture.Request(), default),
            Port(secondContext, fixture.OwnerId).RejectCandidateAsync(
                fixture.Request("DIFFERENT_REASON"), default));

        Assert.Single(outcomes, outcome => outcome.Result.Status == AtomicMutationStatus.Succeeded);
        Assert.Single(outcomes, outcome => outcome.Result.Status == AtomicMutationStatus.FingerprintConflict);
        await using var check = fixture.Context();
        Assert.Equal(1, await check.Set<AtomicMutationReceiptRecord>().CountAsync());
    }

    [Fact]
    public async Task Database_UTC_expiry_boundary_blocks_reject_and_writes_no_receipt()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using (var expire = fixture.Context())
        {
            await expire.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE plan_edit_candidates
                SET expires_at_utc = UTC_TIMESTAMP(6)
                WHERE project_id = {fixture.ProjectId}
                    AND plan_id = {fixture.PlanId}
                    AND candidate_id = {fixture.CandidateId}
                """);
        }

        await using var context = fixture.Context();
        var result = await Port(context, fixture.OwnerId)
            .RejectCandidateAsync(fixture.Request(), default);

        Assert.Equal(AtomicMutationStatus.CandidateStateConflict, result.Result.Status);
        Assert.Equal(CandidatePreviewStatus.Pending,
            (await context.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
        Assert.Empty(await context.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_session_revocation_or_account_disable_blocks_mutation_inside_transaction(
        bool disableAccount)
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var revoker = fixture.Context();
        await using var revocation = await revoker.Database.BeginTransactionAsync();
        if (disableAccount)
        {
            await revoker.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE users SET is_active = 0, token_version = token_version + 1 WHERE id = {fixture.OwnerId}");
        }
        else
        {
            await revoker.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE users SET token_version = token_version + 1 WHERE id = {fixture.OwnerId}");
        }

        await using var mutation = fixture.Context();
        var pending = Port(mutation, fixture.OwnerId)
            .RejectCandidateAsync(fixture.Request(), default);
        await Task.Delay(250);
        Assert.False(pending.IsCompleted);
        await revocation.CommitAsync();

        var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(AtomicMutationStatus.AuthorizationDenied, result.Result.Status);
        await using var check = fixture.Context();
        Assert.Equal(CandidatePreviewStatus.Pending,
            (await check.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
        Assert.Empty(await check.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Fact]
    public async Task Reconciliation_requires_current_owner_and_authorization_version()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        await using (var initial = fixture.Context())
        {
            Assert.Equal(AtomicMutationStatus.Succeeded,
                (await Port(initial, fixture.OwnerId)
                    .RejectCandidateAsync(request, default)).Result.Status);
        }
        await using (var transfer = fixture.Context())
        {
            await transfer.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE projects
                SET owner_id = {fixture.OutsiderId}, authorization_version = 2
                WHERE id = {fixture.ProjectId}
                """);
        }

        await using var context = fixture.Context();
        var result = await Port(context, fixture.OwnerId).ReconcileAsync(
            AtomicMutationReconciliationRequest.Create(
                new ReconciliationReference(
                    request.Scope.PlanId,
                    request.CurrentAuthorization,
                    request.Mutation),
                request.CurrentAuthorization),
            default);

        Assert.Equal(ReconciliationStatus.UnauthorizedOrNotFound, result.Status);
        Assert.False(result.AllowsAutomaticRetry);
    }

    [Fact]
    public async Task Reconciliation_confirms_absence_without_retrying_unknown_mutation()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        await using var context = fixture.Context();

        var result = await Port(context, fixture.OwnerId).ReconcileAsync(
            AtomicMutationReconciliationRequest.Create(
                new ReconciliationReference(
                    request.Scope.PlanId,
                    request.CurrentAuthorization,
                    request.Mutation),
                request.CurrentAuthorization),
            default);

        Assert.Equal(ReconciliationStatus.ConfirmedAbsent, result.Status);
        Assert.False(result.AllowsAutomaticRetry);
        Assert.Empty(await context.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Fact]
    public async Task Stale_authorization_version_is_denied_before_candidate_mutation()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var context = fixture.Context();

        var result = await Port(context, fixture.OwnerId).RejectCandidateAsync(
            fixture.Request(authorizationVersion: 2), default);

        Assert.Equal(AtomicMutationStatus.AuthorizationDenied, result.Result.Status);
        Assert.Equal(
            CandidatePreviewStatus.Pending,
            (await context.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
        Assert.Empty(await context.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Fact]
    public async Task Ownership_transfer_and_version_advance_block_unauthorized_receipt_replay()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        await using (var first = fixture.Context())
        {
            Assert.Equal(
                AtomicMutationStatus.Succeeded,
                (await Port(first, fixture.OwnerId).RejectCandidateAsync(request, default)).Result.Status);
        }

        await using (var change = fixture.Context())
        {
            var changed = await change.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE projects
                SET owner_id = {fixture.OutsiderId}, authorization_version = 2
                WHERE id = {fixture.ProjectId} AND owner_id = {fixture.OwnerId}
                    AND authorization_version = 1
                """);
            Assert.Equal(1, changed);
        }

        await using var replay = fixture.Context();
        var denied = await Port(replay, fixture.OwnerId).RejectCandidateAsync(request, default);
        Assert.Equal(AtomicMutationStatus.AuthorizationDenied, denied.Result.Status);
        Assert.Null(denied.Candidate);
        Assert.Equal(1, await replay.Set<AtomicMutationReceiptRecord>().CountAsync());
    }

    [Theory]
    [InlineData("atomic_plan_mutation_receipts.PRIMARY", true)]
    [InlineData("plan_edit_candidates.PRIMARY", false)]
    [InlineData("users.PRIMARY", false)]
    [InlineData("PRIMARY", false)]
    [InlineData("atomic_plan_mutation_receipts.other_index", false)]
    public void Receipt_duplicate_recovery_requires_exact_table_and_primary_key(
        string key, bool expected)
    {
        var failure = PersistenceErrorClassifier.FromProviderError(
            1062, $"Duplicate entry 'synthetic' for key '{key}'");

        Assert.Equal(expected,
            M3AtomicPlanMutationPort.IsReceiptPrimaryKeyDuplicate(failure));
    }

    [Fact]
    public async Task Post_commit_fault_reconciles_real_durable_reject_without_retry()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        var fault = new RejectLostCommitAcknowledgement();

        await using (var writer = fixture.Context(fault))
        {
            var result = await Port(writer, fixture.OwnerId)
                .RejectCandidateAsync(request, default);

            Assert.Equal(
                AtomicMutationStatus.TransactionOutcomeUnknown,
                result.Result.Status);
            Assert.Null(result.Candidate);
            Assert.Equal(1, fault.Calls);
        }

        await using (var check = fixture.Context())
        {
            Assert.Equal(CandidatePreviewStatus.Rejected,
                (await check.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
            Assert.Equal(1,
                await check.Set<AtomicMutationReceiptRecord>().CountAsync());
        }

        await using (var reader = fixture.Context())
        {
            var reference = new ReconciliationReference(
                request.Scope.PlanId,
                request.CurrentAuthorization,
                request.Mutation);

            var result = await Port(reader, fixture.OwnerId).ReconcileAsync(
                AtomicMutationReconciliationRequest.Create(
                    reference, request.CurrentAuthorization),
                default);

            Assert.Equal(ReconciliationStatus.CommittedMatching, result.Status);
            Assert.Equal(fixture.CandidateId,
                result.CommittedEvidence!.DurableOutcomeId);
            Assert.False(result.AllowsAutomaticRetry);
        }

        await using var final = fixture.Context();
        Assert.Equal(1, await final.Set<AtomicMutationReceiptRecord>().CountAsync());
        Assert.Equal(CandidatePreviewStatus.Rejected,
            (await final.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
    }

    [Fact]
    public async Task Before_commit_fault_never_fabricates_durable_reject()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();
        var fault = new RejectBeforeCommitFault();

        await using (var writer = fixture.Context(fault))
        {
            var result = await Port(writer, fixture.OwnerId)
                .RejectCandidateAsync(request, default);

            Assert.Equal(
                AtomicMutationStatus.TransactionOutcomeUnknown,
                result.Result.Status);
            Assert.Null(result.Candidate);
            Assert.Equal(1, fault.Calls);
        }

        await using var check = fixture.Context();

        Assert.Equal(CandidatePreviewStatus.Pending,
            (await check.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
        Assert.Empty(await check.Set<AtomicMutationReceiptRecord>().ToListAsync());

        var reference = new ReconciliationReference(
            request.Scope.PlanId,
            request.CurrentAuthorization,
            request.Mutation);

        var reconciliation = await Port(check, fixture.OwnerId).ReconcileAsync(
            AtomicMutationReconciliationRequest.Create(
                reference, request.CurrentAuthorization),
            default);

        Assert.Equal(ReconciliationStatus.ConfirmedAbsent, reconciliation.Status);
        Assert.False(reconciliation.AllowsAutomaticRetry);
    }

    [Fact]
    public async Task Failure_after_database_writes_rolls_back_candidate_and_receipt()
    {
        await using var fixture = await Fixture.CreateAsync();
        var fault = new RejectAfterSaveFault();

        await using (var writer = fixture.Context(fault))
        {
            var result = await Port(writer, fixture.OwnerId)
                .RejectCandidateAsync(fixture.Request(), default);

            Assert.Equal(
                AtomicMutationStatus.PersistenceFailure,
                result.Result.Status);
            Assert.Null(result.Candidate);
            Assert.Equal(1, fault.Calls);
            Assert.True(fault.WrittenEntries >= 2);
        }

        await using var check = fixture.Context();

        Assert.Equal(CandidatePreviewStatus.Pending,
            (await check.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
        Assert.Empty(await check.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Canonical_session_writer_revocation_blocks_old_session_replay(
        bool disableAccount)
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();

        await using (var initial = fixture.Context())
        {
            Assert.Equal(AtomicMutationStatus.Succeeded,
                (await Port(initial, fixture.OwnerId)
                    .RejectCandidateAsync(request, default)).Result.Status);
        }

        await using (var writer = fixture.Context())
        {
            var sessions = new UserSessionStore(
                writer,
                new TransactionRunner(new DbContextTransactionSource(writer)));

            var now = Fixture.WholeMicroseconds(DateTimeOffset.UtcNow);

            var changed = disableAccount
                ? await sessions.DisableAsync(fixture.OwnerId, now, default)
                : await sessions.RevokeAllSessionsAsync(
                    fixture.OwnerId, now, "qa_revoke", default);

            Assert.True(changed);
        }

        await using var check = fixture.Context();

        var replay = await Port(check, fixture.OwnerId)
            .RejectCandidateAsync(request, default);

        Assert.Equal(AtomicMutationStatus.AuthorizationDenied, replay.Result.Status);
        Assert.Null(replay.Candidate);

        Assert.Equal(1, await check.Set<AtomicMutationReceiptRecord>().CountAsync());
    }

    [Fact]
    public async Task Canonical_project_version_writer_blocks_stale_replay()
    {
        await using var fixture = await Fixture.CreateAsync();
        var request = fixture.Request();

        await using (var initial = fixture.Context())
        {
            Assert.Equal(AtomicMutationStatus.Succeeded,
                (await Port(initial, fixture.OwnerId)
                    .RejectCandidateAsync(request, default)).Result.Status);
        }

        await using (var writer = fixture.Context())
        {
            var version = await new ProjectAuthorizationVersionStore(writer)
                .TryIncrementAsync(fixture.ProjectId, 1, default);

            Assert.Equal(2, version);
        }

        await using var check = fixture.Context();

        var replay = await Port(check, fixture.OwnerId)
            .RejectCandidateAsync(request, default);

        Assert.Equal(AtomicMutationStatus.AuthorizationDenied, replay.Result.Status);
        Assert.Null(replay.Candidate);
        Assert.Equal(1, await check.Set<AtomicMutationReceiptRecord>().CountAsync());
    }

    internal sealed class RejectLostCommitAcknowledgement : DbTransactionInterceptor
    {
        public int Calls { get; private set; }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new IOException("Synthetic acknowledgement failure after real commit.");
        }
    }

    internal sealed class RejectBeforeCommitFault : DbTransactionInterceptor
    {
        public int Calls { get; private set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new IOException("Synthetic pre-commit failure.");
        }
    }

    internal sealed class RejectAfterSaveFault : SaveChangesInterceptor
    {
        public int Calls { get; private set; }
        public int WrittenEntries { get; private set; }

        public override ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            WrittenEntries = result;
            throw new DbUpdateException("Synthetic failure after database writes.");
        }
    }

    internal static M3AtomicPlanMutationPort Port(
        BuildMindDbContext context,
        Guid actorId,
        long sessionVersion = 1) =>
        new(
            context,
            new TransactionRunner(new DbContextTransactionSource(context)),
            new FixedCurrentUser(actorId, sessionVersion));

    private sealed class FixedCurrentUser(Guid actorId, long sessionVersion) : ICurrentUser
    {
        public bool IsAuthenticated => true;
        public Guid? UserId => actorId;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public long? SessionVersion => sessionVersion;
        public Guid GetRequiredUserId() => actorId;
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        private readonly DisposableMySqlDatabase database;
        internal Guid OwnerId { get; } = Guid.NewGuid();
        internal Guid OutsiderId { get; } = Guid.NewGuid();
        internal Guid ProjectId { get; } = Guid.NewGuid();
        internal Guid PlanId { get; } = Guid.NewGuid();
        internal Guid CandidateId { get; } = Guid.NewGuid();
        private readonly Guid revisionId = Guid.NewGuid();
        private readonly Guid landId = Guid.NewGuid();
        private readonly Guid requirementsId = Guid.NewGuid();
        private readonly Guid validationId = Guid.NewGuid();
        private readonly Guid commandId = Guid.NewGuid();

        private Fixture(DisposableMySqlDatabase database) => this.database = database;

        internal static async Task<Fixture> CreateAsync(bool tampered = false)
        {
            var fixture = new Fixture(await DisposableMySqlDatabase.CreateAsync());
            await using var context = fixture.Context();
            await context.Database.MigrateAsync();

            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users
                    (id,email,normalized_email,password_hash,is_active,created_at_utc)
                VALUES
                    ({fixture.OwnerId},'reject@example.invalid',
                     'REJECT@EXAMPLE.INVALID','synthetic',1,UTC_TIMESTAMP(6));
                """);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO users
                    (id,email,normalized_email,password_hash,is_active,created_at_utc)
                VALUES
                    ({fixture.OutsiderId},'reject-outsider@example.invalid',
                     'REJECT-OUTSIDER@EXAMPLE.INVALID','synthetic',1,UTC_TIMESTAMP(6));
                """);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO projects
                    (id,owner_id,name,status,revision,authorization_version,created_at_utc)
                VALUES
                    ({fixture.ProjectId},{fixture.OwnerId},'Reject integration',
                     'Created',1,1,UTC_TIMESTAMP(6));
                """);
            context.Add(new PlanRecord
            {
                ProjectId = fixture.ProjectId,
                PlanId = fixture.PlanId,
            });

            const string geometry = "{\"x\":1.00}";
            var hash = PlanRevisionService.ComputeGeometryHash(geometry);
            var now = WholeMicroseconds(DateTimeOffset.UtcNow);
            context.Add(new PlanRevisionRecord
            {
                ProjectId = fixture.ProjectId,
                PlanId = fixture.PlanId,
                RevisionId = fixture.revisionId,
                VersionNumber = 1,
                GeometrySchemaVersion = "synthetic",
                GeometryJson = geometry,
                GeometryHash = hash,
                LandRevisionId = fixture.landId,
                RequirementsRevisionId = fixture.requirementsId,
                ValidationId = fixture.validationId,
                ValidatorVersion = "synthetic",
                ValidationGeometryHash = hash,
                GeometryValid = true,
                RequirementsMatch = true,
                RegulatoryEvidenceStatus = "VERIFIED",
                HasBlockingIssues = false,
                ValidatedAtUtc = now,
                ValidationIssueCodesJson = "[]",
                CreatedBy = fixture.OwnerId,
                CreatedAtUtc = now,
            });
            var candidateHash = tampered
                ? "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
                : hash;
            context.Add(new PlanEditCandidateRecord
            {
                ProjectId = fixture.ProjectId,
                PlanId = fixture.PlanId,
                CandidateId = fixture.CandidateId,
                OwnerId = fixture.OwnerId,
                BaseRevisionId = fixture.revisionId,
                LandRevisionId = fixture.landId,
                RequirementsRevisionId = fixture.requirementsId,
                CommandId = fixture.commandId,
                GeometryJson = geometry,
                GeometryHash = candidateHash,
                GeometrySchemaVersion = "synthetic",
                ValidationId = fixture.validationId,
                ValidatorVersion = "synthetic",
                ValidationGeometryHash = candidateHash,
                GeometryValid = true,
                RequirementsMatch = true,
                RegulatoryEvidenceStatus = "VERIFIED",
                HasBlockingIssues = false,
                ValidationIssueCodesJson = "[]",
                ValidatedAtUtc = now,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddHours(1),
                Status = CandidatePreviewStatus.Pending,
            });
            await context.SaveChangesAsync();
            return fixture;
        }

        internal BuildMindDbContext Context(IInterceptor? interceptor = null)
        {
            if (interceptor is null)
                return BuildMindMigrationTests.CreateContext(database.ConnectionString);

            var builder = new DbContextOptionsBuilder<BuildMindDbContext>();
            var connection = new MySql.Data.MySqlClient.MySqlConnectionStringBuilder(
                database.ConnectionString) { Pooling = false };

            MySqlContextOptions.Apply(builder, connection.ConnectionString, 30);
            builder.AddInterceptors(interceptor);
            return new BuildMindDbContext(builder.Options);
        }

        internal CandidateRejectMutationRequest Request(
            string? reason = null,
            long authorizationVersion = 1)
        {
            var version = new AuthorizationVersion(authorizationVersion);
            var scope = AtomicMutationScope.Create(
                ProjectId,
                PlanId,
                CandidateId,
                ProvisionalMutationOperation.CandidateReject,
                OwnerId,
                version);
            var fingerprint = MutationFingerprintProfileV1.Compute(
                new CandidateRejectFingerprintInput(
                    new MutationFingerprintScope(
                        ProjectId, PlanId, CandidateId, OwnerId, version),
                    CandidateId,
                    reason));
            return CandidateRejectMutationRequest.Create(
                scope,
                new AuthorizationBinding(ProjectId, OwnerId, version),
                new MutationIdentity(
                    CandidateId,
                    ProvisionalMutationOperation.CandidateReject,
                    MutationFingerprintProfileV1.ProfileNumber,
                    fingerprint),
                CandidateId,
                reason);
        }

        internal CandidateExpireMutationRequest ExpireRequest(
            DateTimeOffset expiresAtUtc, long authorizationVersion = 1, Guid? operationId = null,
            Guid? projectId = null, Guid? planId = null, Guid? candidateId = null)
        {
            var project = projectId ?? ProjectId;
            var plan = planId ?? PlanId;
            var candidate = candidateId ?? CandidateId;
            var version = new AuthorizationVersion(authorizationVersion);
            var operation = operationId ?? Guid.NewGuid();
            var scope = AtomicMutationScope.Create(project, plan, operation,
                ProvisionalMutationOperation.CandidateExpire, OwnerId, version);
            var input = new CandidateExpireFingerprintInput(
                new MutationFingerprintScope(project, plan, operation, OwnerId, version),
                candidate, expiresAtUtc);
            return CandidateExpireMutationRequest.Create(scope,
                new AuthorizationBinding(project, OwnerId, version),
                new MutationIdentity(operation, scope.Operation,
                    MutationFingerprintProfileV1.ProfileNumber,
                    MutationFingerprintProfileV1.Compute(input)), candidate, expiresAtUtc);
        }

        internal async Task<DateTimeOffset> SetExpiryAsync(TimeSpan offset)
        {
            await using var context = Context();
            var clockRows = await context.Database.SqlQueryRaw<DateTime>(
                "SELECT UTC_TIMESTAMP(6) AS Value").ToListAsync();
            var databaseNow = M3DatabaseUtcClock.NormalizeUtc(clockRows.Single());
            var expiry = WholeMicroseconds(databaseNow.Add(offset));
            var created = expiry.AddHours(-1);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE plan_edit_candidates
                SET created_at_utc = {created}, expires_at_utc = {expiry}
                WHERE project_id = {ProjectId} AND plan_id = {PlanId} AND candidate_id = {CandidateId}
                """);
            return expiry;
        }

        public ValueTask DisposeAsync() => database.DisposeAsync();

        internal static DateTimeOffset WholeMicroseconds(DateTimeOffset value) =>
            new(value.UtcTicks - value.UtcTicks % 10, TimeSpan.Zero);
    }
}
