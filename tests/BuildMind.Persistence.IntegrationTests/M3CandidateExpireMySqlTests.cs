using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Infrastructure.Persistence.Records.PlanEditor;
using BuildMind.Infrastructure.Persistence.Repositories.Identity;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Persistence.IntegrationTests;

public sealed class M3CandidateExpireMySqlTests
{
    [Fact]
    public async Task Eligible_expiration_commits_state_and_receipt_and_exact_replay()
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        var request = fixture.ExpireRequest(expiry, operationId: fixture.CandidateId);
        await using var context = fixture.Context();
        var port = M3CandidateRejectMySqlTests.Port(context, fixture.OwnerId);
        var first = await port.ExpireCandidateAsUserAsync(request, default);
        var replay = await port.ExpireCandidateAsUserAsync(request, default);
        Assert.Equal(AtomicMutationStatus.Succeeded, first.Result.Status);
        Assert.Equal(AtomicMutationStatus.MatchingDuplicate, replay.Result.Status);
        Assert.Equal(CandidatePreviewStatus.Expired, replay.Candidate!.State);
        Assert.Single(await context.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Theory]
    [InlineData(60, CandidatePreviewStatus.Pending)]
    [InlineData(-1, CandidatePreviewStatus.Applied)]
    [InlineData(-1, CandidatePreviewStatus.Rejected)]
    [InlineData(-1, CandidatePreviewStatus.Expired)]
    public async Task Ineligible_time_or_terminal_state_fails_without_receipt(
        int offsetSeconds, CandidatePreviewStatus state)
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(offsetSeconds));
        await using var context = fixture.Context();
        if (state != CandidatePreviewStatus.Pending)
        {
            var persistedState = state.ToString();
            if (state == CandidatePreviewStatus.Applied)
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE plan_edit_candidates
                    SET status = {persistedState}, applied_revision_id = base_revision_id
                    WHERE project_id = {fixture.ProjectId} AND plan_id = {fixture.PlanId}
                    """);
            else
                await context.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE plan_edit_candidates SET status = {persistedState}
                    WHERE project_id = {fixture.ProjectId} AND plan_id = {fixture.PlanId}
                    """);
        }
        var result = await M3CandidateRejectMySqlTests.Port(context, fixture.OwnerId)
            .ExpireCandidateAsUserAsync(fixture.ExpireRequest(expiry), default);
        Assert.Equal(AtomicMutationStatus.CandidateStateConflict, result.Result.Status);
        Assert.Empty(await context.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Fact]
    public async Task Exact_database_expiry_boundary_is_eligible()
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.Zero);
        await using var context = fixture.Context();
        var result = await M3CandidateRejectMySqlTests.Port(context, fixture.OwnerId)
            .ExpireCandidateAsUserAsync(fixture.ExpireRequest(expiry), default);
        Assert.Equal(AtomicMutationStatus.Succeeded, result.Result.Status);
    }

    [Fact]
    public async Task Conflicting_replay_is_rejected_without_second_write()
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        var operation = Guid.NewGuid();
        await using var context = fixture.Context();
        var port = M3CandidateRejectMySqlTests.Port(context, fixture.OwnerId);
        Assert.Equal(AtomicMutationStatus.Succeeded,
            (await port.ExpireCandidateAsUserAsync(fixture.ExpireRequest(expiry, operationId: operation), default)).Result.Status);
        var conflict = await port.ExpireCandidateAsUserAsync(
            fixture.ExpireRequest(expiry.AddSeconds(-1), operationId: operation), default);
        Assert.Equal(AtomicMutationStatus.FingerprintConflict, conflict.Result.Status);
        Assert.Equal(1, await context.Set<AtomicMutationReceiptRecord>().CountAsync());
    }

    [Theory]
    [InlineData(true, 1, 1)]
    [InlineData(false, 2, 1)]
    [InlineData(false, 1, 2)]
    public async Task Actor_session_and_authorization_mismatches_fail_closed(
        bool outsider, long sessionVersion, long authorizationVersion)
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        await using var context = fixture.Context();
        var actor = outsider ? fixture.OutsiderId : fixture.OwnerId;
        var result = await M3CandidateRejectMySqlTests.Port(context, actor, sessionVersion)
            .ExpireCandidateAsUserAsync(
                fixture.ExpireRequest(expiry, authorizationVersion: authorizationVersion), default);
        Assert.Equal(AtomicMutationStatus.AuthorizationDenied, result.Result.Status);
        Assert.Empty(await context.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Fact]
    public async Task Unknown_outcome_reconciliation_confirms_matching_expiration()
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        var request = fixture.ExpireRequest(expiry);
        await using var context = fixture.Context();
        var port = M3CandidateRejectMySqlTests.Port(context, fixture.OwnerId);
        Assert.Equal(AtomicMutationStatus.Succeeded,
            (await port.ExpireCandidateAsUserAsync(request, default)).Result.Status);
        var reference = new ReconciliationReference(request.Scope.PlanId,
            request.CurrentAuthorization, request.Mutation);
        var reconciled = await port.ReconcileAsync(
            AtomicMutationReconciliationRequest.Create(reference, request.CurrentAuthorization), default);
        Assert.Equal(ReconciliationStatus.CommittedMatching, reconciled.Status);
        Assert.False(reconciled.AllowsAutomaticRetry);
    }

    [Fact]
    public async Task Concurrent_expire_and_reject_produce_one_terminal_state_and_one_receipt()
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        await using var expireContext = fixture.Context();
        await using var rejectContext = fixture.Context();
        var expire = M3CandidateRejectMySqlTests.Port(expireContext, fixture.OwnerId)
            .ExpireCandidateAsUserAsync(fixture.ExpireRequest(expiry), default);
        var reject = M3CandidateRejectMySqlTests.Port(rejectContext, fixture.OwnerId)
            .RejectCandidateAsync(fixture.Request(), default);
        await Task.WhenAll(expire, reject);
        var expireResult = await expire;
        var rejectResult = await reject;
        Assert.Equal(1, new[] { expireResult.Result.Status, rejectResult.Result.Status }
            .Count(status => status == AtomicMutationStatus.Succeeded));
        await using var check = fixture.Context();
        Assert.Equal(1, await check.Set<AtomicMutationReceiptRecord>().CountAsync());
        Assert.NotEqual(CandidatePreviewStatus.Pending,
            (await check.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
    }

    [Fact]
    public async Task Precommit_unknown_outcome_reconciles_as_confirmed_absent()
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        var request = fixture.ExpireRequest(expiry);
        var fault = new M3CandidateRejectMySqlTests.RejectBeforeCommitFault();
        await using (var context = fixture.Context(fault))
        {
            var result = await M3CandidateRejectMySqlTests.Port(context, fixture.OwnerId)
                .ExpireCandidateAsUserAsync(request, default);
            Assert.Equal(AtomicMutationStatus.TransactionOutcomeUnknown, result.Result.Status);
        }
        await using var check = fixture.Context();
        Assert.Equal(CandidatePreviewStatus.Pending,
            (await check.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
        Assert.Empty(await check.Set<AtomicMutationReceiptRecord>().ToListAsync());
        var reference = new ReconciliationReference(request.Scope.PlanId,
            request.CurrentAuthorization, request.Mutation);
        var reconciled = await M3CandidateRejectMySqlTests.Port(check, fixture.OwnerId).ReconcileAsync(
            AtomicMutationReconciliationRequest.Create(reference, request.CurrentAuthorization), default);
        Assert.Equal(ReconciliationStatus.ConfirmedAbsent, reconciled.Status);
        Assert.False(reconciled.AllowsAutomaticRetry);
    }

    [Fact]
    public async Task Lost_commit_acknowledgement_reconciles_committed_expiration_without_retry()
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        var request = fixture.ExpireRequest(expiry);
        var fault = new M3CandidateRejectMySqlTests.RejectLostCommitAcknowledgement();
        await using (var context = fixture.Context(fault))
            Assert.Equal(AtomicMutationStatus.TransactionOutcomeUnknown,
                (await M3CandidateRejectMySqlTests.Port(context, fixture.OwnerId)
                    .ExpireCandidateAsUserAsync(request, default)).Result.Status);
        await using var check = fixture.Context();
        var reference = new ReconciliationReference(request.Scope.PlanId,
            request.CurrentAuthorization, request.Mutation);
        var reconciled = await M3CandidateRejectMySqlTests.Port(check, fixture.OwnerId).ReconcileAsync(
            AtomicMutationReconciliationRequest.Create(reference, request.CurrentAuthorization), default);
        Assert.Equal(ReconciliationStatus.CommittedMatching, reconciled.Status);
        Assert.False(reconciled.AllowsAutomaticRetry);
    }

    [Fact]
    public async Task Postsave_failure_rolls_back_expiration_and_receipt()
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        var fault = new M3CandidateRejectMySqlTests.RejectAfterSaveFault();
        await using (var context = fixture.Context(fault))
            Assert.Equal(AtomicMutationStatus.PersistenceFailure,
                (await M3CandidateRejectMySqlTests.Port(context, fixture.OwnerId)
                    .ExpireCandidateAsUserAsync(fixture.ExpireRequest(expiry), default)).Result.Status);
        await using var check = fixture.Context();
        Assert.Equal(CandidatePreviewStatus.Pending,
            (await check.Set<PlanEditCandidateRecord>().SingleAsync()).Status);
        Assert.Empty(await check.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Canonical_session_revocation_or_disable_denies_expiration(bool disable)
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        await using (var writer = fixture.Context())
        {
            var sessions = new UserSessionStore(writer,
                new TransactionRunner(new DbContextTransactionSource(writer)));
            var changed = disable
                ? await sessions.DisableAsync(fixture.OwnerId, DateTimeOffset.UtcNow, default)
                : await sessions.RevokeAllSessionsAsync(fixture.OwnerId,
                    DateTimeOffset.UtcNow, "expire_test", default);
            Assert.True(changed);
        }
        await using var check = fixture.Context();
        var result = await M3CandidateRejectMySqlTests.Port(check, fixture.OwnerId)
            .ExpireCandidateAsUserAsync(fixture.ExpireRequest(expiry), default);
        Assert.Equal(AtomicMutationStatus.AuthorizationDenied, result.Result.Status);
        Assert.Empty(await check.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("plan")]
    [InlineData("project")]
    [InlineData("tampered")]
    public async Task Missing_wrong_scope_or_invalid_persisted_candidate_fails_closed(string kind)
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync(kind == "tampered");
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        await using var context = fixture.Context();
        if (kind == "missing")
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM plan_edit_candidates WHERE project_id = {fixture.ProjectId}
                AND plan_id = {fixture.PlanId} AND candidate_id = {fixture.CandidateId}
                """);
        var request = kind switch
        {
            "plan" => fixture.ExpireRequest(expiry, planId: Guid.NewGuid()),
            "project" => fixture.ExpireRequest(expiry, projectId: Guid.NewGuid()),
            _ => fixture.ExpireRequest(expiry),
        };
        var result = await M3CandidateRejectMySqlTests.Port(context, fixture.OwnerId)
            .ExpireCandidateAsUserAsync(request, default);
        Assert.Contains(result.Result.Status, new[]
        {
            AtomicMutationStatus.CandidateStateConflict, AtomicMutationStatus.AuthorizationDenied,
            AtomicMutationStatus.InvalidDependencyResponse,
        });
        Assert.Empty(await context.Set<AtomicMutationReceiptRecord>().ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_identical_or_conflicting_expiration_is_deterministic(bool conflict)
    {
        await using var fixture = await M3CandidateRejectMySqlTests.Fixture.CreateAsync();
        var expiry = await fixture.SetExpiryAsync(TimeSpan.FromSeconds(-1));
        var operation = Guid.NewGuid();
        var firstRequest = fixture.ExpireRequest(expiry, operationId: operation);
        var secondRequest = fixture.ExpireRequest(conflict ? expiry.AddSeconds(-1) : expiry,
            operationId: operation);
        await using var firstContext = fixture.Context();
        await using var secondContext = fixture.Context();
        var first = M3CandidateRejectMySqlTests.Port(firstContext, fixture.OwnerId)
            .ExpireCandidateAsUserAsync(firstRequest, default);
        var second = M3CandidateRejectMySqlTests.Port(secondContext, fixture.OwnerId)
            .ExpireCandidateAsUserAsync(secondRequest, default);
        await Task.WhenAll(first, second);
        var statuses = new[] { (await first).Result.Status, (await second).Result.Status };
        Assert.Contains(AtomicMutationStatus.Succeeded, statuses);
        Assert.Contains(conflict ? AtomicMutationStatus.FingerprintConflict
            : AtomicMutationStatus.MatchingDuplicate, statuses);
        await using var check = fixture.Context();
        Assert.Equal(1, await check.Set<AtomicMutationReceiptRecord>().CountAsync());
    }
}
