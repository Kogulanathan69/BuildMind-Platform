using System.Text.Json;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Planning;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records.Survey;
using BuildMind.Infrastructure.Persistence.Repositories.Planning;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration;

internal sealed class MySqlProjectLocationPinStore(BuildMindDbContext context, TransactionRunner transactions, ICurrentUser? currentUser = null)
    : IProjectLocationPinStore
{
    public async Task<ProjectLocationPin?> GetAsync(Guid projectId, CancellationToken token)
    {
        var row = await context.Set<ProjectLocationPinRecord>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.ProjectId == projectId, token).ConfigureAwait(false);
        return row is null ? null
            : new ProjectLocationPin(row.ProjectId, row.Latitude, row.Longitude, row.LocalityName, row.Version, row.UpdatedBy, row.UpdatedAtUtc);
    }

    public Task<ProtectedWriteStatus> SaveAsync(ProjectLocationPin pin, long authorizationVersion, CancellationToken token) =>
        new ProtectedPlanningWriter(context, transactions).RunAsync(pin.ProjectId, pin.UpdatedBy, authorizationVersion, async inner =>
        {
            context.ChangeTracker.Clear(); // a retried transaction must read the stored row again
            var row = await context.Set<ProjectLocationPinRecord>().SingleOrDefaultAsync(r => r.ProjectId == pin.ProjectId, inner)
                .ConfigureAwait(false);
            if ((row?.Version ?? 0) != pin.Version - 1) return ProtectedWriteStatus.Conflict;
            if (row is null)
            {
                context.Add(new ProjectLocationPinRecord
                {
                    ProjectId = pin.ProjectId, Latitude = pin.Latitude, Longitude = pin.Longitude, LocalityName = pin.LocalityName,
                    Version = pin.Version, UpdatedBy = pin.UpdatedBy, UpdatedAtUtc = pin.UpdatedAtUtc,
                });
            }
            else
            {
                (row.Latitude, row.Longitude, row.LocalityName) = (pin.Latitude, pin.Longitude, pin.LocalityName);
                (row.Version, row.UpdatedBy, row.UpdatedAtUtc) = (pin.Version, pin.UpdatedBy, pin.UpdatedAtUtc);
            }
            try { await context.SaveChangesAsync(inner).ConfigureAwait(false); }
            catch (DbUpdateException) { return ProtectedWriteStatus.Conflict; }
            return ProtectedWriteStatus.Written;
        }, token, currentUser?.TokenVersion);
}

internal sealed class MySqlSurveyFieldReviewStore(BuildMindDbContext context, TransactionRunner transactions, ICurrentUser? currentUser = null)
    : ISurveyFieldReviewStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<SurveyFieldReview>> ListAsync(Guid projectId, Guid surveyId, CancellationToken token) =>
        (await context.Set<SurveyFieldReviewRecord>().AsNoTracking().Where(r => r.ProjectId == projectId && r.SurveyId == surveyId)
            .OrderByDescending(r => r.Version).Take(50).ToListAsync(token).ConfigureAwait(false))
        .Select(r => new SurveyFieldReview(r.ReviewId, r.ExtractionId, r.SurveyId, r.Version, r.ReviewedBy, r.CreatedAtUtc,
            JsonSerializer.Deserialize<ReviewedField[]>(r.FieldsJson, Json) ?? [],
            r.LocationOutcome is { } outcome ? new LocationAcknowledgement(outcome, r.LocationExplanation ?? "") : null, r.Note))
        .ToArray();

    public Task<ProtectedWriteStatus> AppendAsync(SurveyFieldReview review, Guid projectId, long authorizationVersion, CancellationToken token) =>
        new ProtectedPlanningWriter(context, transactions).RunAsync(projectId, review.ReviewedBy, authorizationVersion, async inner =>
        {
            context.ChangeTracker.Clear();
            var latest = await context.Set<SurveyFieldReviewRecord>().Where(r => r.SurveyId == review.SurveyId && r.ProjectId == projectId)
                .MaxAsync(r => (int?)r.Version, inner).ConfigureAwait(false) ?? 0;
            if (latest != review.Version - 1) return ProtectedWriteStatus.Conflict;
            context.Add(new SurveyFieldReviewRecord
            {
                ReviewId = review.ReviewId, ExtractionId = review.ExtractionId, SurveyId = review.SurveyId, ProjectId = projectId,
                Version = review.Version, ReviewedBy = review.ReviewedBy, CreatedAtUtc = review.CreatedAtUtc, Note = review.Note,
                FieldsJson = JsonSerializer.Serialize(review.Fields, Json),
                LocationOutcome = review.LocationAcknowledgement?.Outcome,
                LocationExplanation = review.LocationAcknowledgement?.Explanation,
            });
            try { await context.SaveChangesAsync(inner).ConfigureAwait(false); }
            catch (DbUpdateException) { return ProtectedWriteStatus.Conflict; } // unique (survey, version)
            return ProtectedWriteStatus.Written;
        }, token, currentUser?.TokenVersion);
}

internal sealed class MySqlSurveyBoundaryDraftStore(BuildMindDbContext context, TransactionRunner transactions, ICurrentUser? currentUser = null)
    : ISurveyBoundaryDraftStore
{
    public async Task<SurveyBoundaryDraft?> GetAsync(Guid projectId, Guid surveyId, CancellationToken token)
    {
        var row = await context.Set<SurveyBoundaryDraftRecord>().AsNoTracking()
            .SingleOrDefaultAsync(r => r.SurveyId == surveyId && r.ProjectId == projectId, token).ConfigureAwait(false);
        return row is null ? null
            : new SurveyBoundaryDraft(row.SurveyId, row.ProjectId, row.ExtractionId, row.Version, row.Status, row.DraftJson, row.UpdatedBy, row.UpdatedAtUtc);
    }

    public Task<ProtectedWriteStatus> SaveAsync(SurveyBoundaryDraft draft, long authorizationVersion, CancellationToken token) =>
        new ProtectedPlanningWriter(context, transactions).RunAsync(draft.ProjectId, draft.UpdatedBy, authorizationVersion, async inner =>
        {
            context.ChangeTracker.Clear();
            var row = await context.Set<SurveyBoundaryDraftRecord>()
                .SingleOrDefaultAsync(r => r.SurveyId == draft.SurveyId && r.ProjectId == draft.ProjectId, inner).ConfigureAwait(false);
            if ((row?.Version ?? 0) != draft.Version - 1) return ProtectedWriteStatus.Conflict;
            if (row is null)
            {
                context.Add(new SurveyBoundaryDraftRecord
                {
                    SurveyId = draft.SurveyId, ProjectId = draft.ProjectId, ExtractionId = draft.ExtractionId, Version = draft.Version,
                    Status = draft.Status, DraftJson = draft.DraftJson, UpdatedBy = draft.UpdatedBy, UpdatedAtUtc = draft.UpdatedAtUtc,
                });
            }
            else
            {
                (row.ExtractionId, row.Version, row.Status, row.DraftJson) = (draft.ExtractionId, draft.Version, draft.Status, draft.DraftJson);
                (row.UpdatedBy, row.UpdatedAtUtc) = (draft.UpdatedBy, draft.UpdatedAtUtc);
            }
            try { await context.SaveChangesAsync(inner).ConfigureAwait(false); }
            catch (DbUpdateException) { return ProtectedWriteStatus.Conflict; }
            return ProtectedWriteStatus.Written;
        }, token, currentUser?.TokenVersion);
}
