namespace BuildMind.Application.Features.V3;

/// <summary>
/// V3 architect review (WP15.4 backend). A customer shares one exact plan revision (bound by integrity hash) and the
/// drawing package generated for it with an architect, with explicit consent. The architect comments, requests changes
/// and closes the review. There is deliberately NO approval state: the strongest outcome is NO_FURTHER_COMMENTS, which
/// is not a professional approval, certification or authority permit and is never presented as one.
/// </summary>
public static class ReviewStates
{
    public const string Submitted = "SUBMITTED";
    public const string InReview = "IN_REVIEW";
    public const string ChangesRequested = "CHANGES_REQUESTED";
    public const string NoFurtherComments = "NO_FURTHER_COMMENTS";
    public const string Withdrawn = "WITHDRAWN";
    public static readonly IReadOnlySet<string> Closed = new HashSet<string> { ChangesRequested, NoFurtherComments, Withdrawn };
}

public sealed record V3ReviewEntry(Guid Id, Guid AuthorId, string Role, string Kind, string Text, DateTime AtUtc);

public sealed record V3ArchitectReview(
    Guid Id, Guid OwnerId, Guid ArchitectId, Guid ProjectId, Guid PlanId, int Revision, string IntegrityHash, Guid ArtifactJobId,
    string State, string PolicyVersion, IReadOnlyList<V3ReviewEntry> Entries, DateTime CreatedAtUtc, DateTime UpdatedAtUtc, long Version);

public interface IV3ArchitectReviewStore
{
    Task<bool> TryAddAsync(V3ArchitectReview review, CancellationToken cancellationToken);
    Task<V3ArchitectReview?> GetAsync(Guid reviewId, CancellationToken cancellationToken);
    Task<IReadOnlyList<V3ArchitectReview>> ListForArchitectAsync(Guid architectId, CancellationToken cancellationToken);
    Task<IReadOnlyList<V3ArchitectReview>> ListForOwnerAsync(Guid ownerId, Guid projectId, CancellationToken cancellationToken);
    Task<bool> TryUpdateAsync(V3ArchitectReview updated, long expectedVersion, CancellationToken cancellationToken);
}

/// <summary>Is the user an active architect account (role check against the identity store)?</summary>
public interface IV3ArchitectDirectory
{
    /// <summary>Account behind a directory recipient that is listed, accepting, verified and active; otherwise null.</summary>
    Task<Guid?> FindEligibleUserByRecipientAsync(Guid recipientId, CancellationToken ct);
    Task<bool> IsActiveArchitectAsync(Guid userId, CancellationToken cancellationToken);
}

public sealed record V3ReviewView(V3ArchitectReview Review, bool Superseded, int LatestRevision, IReadOnlyList<ArtifactRecord> Files);

public sealed class V3ArchitectReviewService(
    IV3ArchitectReviewStore reviews,
    IV3PlanRevisionStore revisions,
    IArtifactJobStore jobs,
    IArtifactRecordStore records,
    IArtifactBlobStore blobs,
    IV3ArchitectDirectory architects,
    TimeProvider time)
{
    public const int MaxText = 2000;
    public const int MaxEntries = 200;

    public async Task<V3Outcome<V3ArchitectReview>> SubmitAsync(Guid ownerId, Guid projectId, Guid planId, int revision, Guid artifactJobId,
        Guid architectId, bool explicitConsent, string policyVersion, string? note, CancellationToken ct)
    {
        if (!explicitConsent || string.IsNullOrWhiteSpace(policyVersion) || policyVersion.Length > 128 || (note?.Length ?? 0) > MaxText)
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.Invalid, "CONSENT_OR_INPUT_INVALID");
        // Customers choose from the directory, which exposes recipient ids only; an account id is still accepted.
        architectId = await architects.FindEligibleUserByRecipientAsync(architectId, ct).ConfigureAwait(false) ?? architectId;
        if (architectId == ownerId || !await architects.IsActiveArchitectAsync(architectId, ct).ConfigureAwait(false))
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.Invalid, "ARCHITECT_NOT_AVAILABLE");
        var rev = await revisions.GetAsync(ownerId, projectId, planId, revision, ct).ConfigureAwait(false);
        var job = await jobs.GetAsync(ownerId, artifactJobId, ct).ConfigureAwait(false);
        if (rev is null || job is null)
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.NotFound, "REVISION_OR_PACKAGE_NOT_FOUND");
        if (job.State != ArtifactJobStates.Succeeded || job.PlanId != planId || job.Revision != revision || job.GeometryHash != rev.IntegrityHash)
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.Conflict, "PACKAGE_NOT_FOR_THIS_REVISION");
        var now = time.GetUtcNow().UtcDateTime;
        var entries = string.IsNullOrWhiteSpace(note) ? [] : new[] { new V3ReviewEntry(Guid.NewGuid(), ownerId, "CUSTOMER", "NOTE", note.Trim(), now) };
        var review = new V3ArchitectReview(Guid.NewGuid(), ownerId, architectId, projectId, planId, revision, rev.IntegrityHash, artifactJobId,
            ReviewStates.Submitted, policyVersion, entries, now, now, 1);
        return await reviews.TryAddAsync(review, ct).ConfigureAwait(false)
            ? V3Outcome<V3ArchitectReview>.Ok(review)
            : V3Outcome<V3ArchitectReview>.Fail(V3Status.Conflict, "REVIEW_NOT_CREATED");
    }

    /// <summary>Visible to its owner and its assigned architect only; anyone else gets NotFound.</summary>
    public async Task<V3Outcome<V3ReviewView>> GetAsync(Guid actorId, Guid reviewId, CancellationToken ct)
    {
        var review = await reviews.GetAsync(reviewId, ct).ConfigureAwait(false);
        if (review is null || (review.OwnerId != actorId && review.ArchitectId != actorId))
            return V3Outcome<V3ReviewView>.Fail(V3Status.NotFound, "REVIEW_NOT_FOUND");
        var latest = await revisions.GetLatestAsync(review.OwnerId, review.ProjectId, review.PlanId, ct).ConfigureAwait(false);
        var latestRevision = latest?.Revision ?? review.Revision;
        var now = time.GetUtcNow().UtcDateTime;
        var files = review.State == ReviewStates.Withdrawn && actorId == review.ArchitectId
            ? []
            : (await records.ListForJobAsync(review.OwnerId, review.ArtifactJobId, ct).ConfigureAwait(false))
                .Where(f => f.GeometryHash == review.IntegrityHash && f.ExpiresAtUtc > now).ToList();
        return V3Outcome<V3ReviewView>.Ok(new V3ReviewView(review, latestRevision > review.Revision, latestRevision, files));
    }

    public async Task<V3Outcome<V3ArchitectReview>> AddEntryAsync(Guid actorId, Guid reviewId, string kind, string text, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxText)
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.Invalid, "TEXT_INVALID");
        var review = await reviews.GetAsync(reviewId, ct).ConfigureAwait(false);
        if (review is null || (review.OwnerId != actorId && review.ArchitectId != actorId))
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.NotFound, "REVIEW_NOT_FOUND");
        if (ReviewStates.Closed.Contains(review.State))
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.Conflict, "REVIEW_CLOSED");
        var role = actorId == review.ArchitectId ? "ARCHITECT" : "CUSTOMER";
        var allowed = role == "ARCHITECT" ? kind is "COMMENT" or "REQUESTED_CHANGE" : kind is "RESPONSE";
        if (!allowed || review.Entries.Count >= MaxEntries)
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.Invalid, "ENTRY_NOT_ALLOWED");
        var now = time.GetUtcNow().UtcDateTime;
        var updated = review with
        {
            Entries = [.. review.Entries, new V3ReviewEntry(Guid.NewGuid(), actorId, role, kind, text.Trim(), now)],
            State = role == "ARCHITECT" ? ReviewStates.InReview : review.State, UpdatedAtUtc = now, Version = review.Version + 1,
        };
        return await reviews.TryUpdateAsync(updated, review.Version, ct).ConfigureAwait(false)
            ? V3Outcome<V3ArchitectReview>.Ok(updated)
            : V3Outcome<V3ArchitectReview>.Fail(V3Status.Conflict, "REVIEW_CHANGED");
    }

    /// <summary>Architect closes the review. Only CHANGES_REQUESTED or NO_FURTHER_COMMENTS — never an approval.</summary>
    public async Task<V3Outcome<V3ArchitectReview>> CloseAsync(Guid architectId, Guid reviewId, string outcome, CancellationToken ct)
    {
        if (outcome is not (ReviewStates.ChangesRequested or ReviewStates.NoFurtherComments))
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.Invalid, "OUTCOME_NOT_ALLOWED");
        var review = await reviews.GetAsync(reviewId, ct).ConfigureAwait(false);
        if (review is null || review.ArchitectId != architectId)
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.NotFound, "REVIEW_NOT_FOUND");
        if (ReviewStates.Closed.Contains(review.State))
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.Conflict, "REVIEW_CLOSED");
        var updated = review with { State = outcome, UpdatedAtUtc = time.GetUtcNow().UtcDateTime, Version = review.Version + 1 };
        return await reviews.TryUpdateAsync(updated, review.Version, ct).ConfigureAwait(false)
            ? V3Outcome<V3ArchitectReview>.Ok(updated)
            : V3Outcome<V3ArchitectReview>.Fail(V3Status.Conflict, "REVIEW_CHANGED");
    }

    public async Task<V3Outcome<V3ArchitectReview>> WithdrawAsync(Guid ownerId, Guid reviewId, CancellationToken ct)
    {
        var review = await reviews.GetAsync(reviewId, ct).ConfigureAwait(false);
        if (review is null || review.OwnerId != ownerId)
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.NotFound, "REVIEW_NOT_FOUND");
        if (ReviewStates.Closed.Contains(review.State))
            return V3Outcome<V3ArchitectReview>.Fail(V3Status.Conflict, "REVIEW_CLOSED");
        var updated = review with { State = ReviewStates.Withdrawn, UpdatedAtUtc = time.GetUtcNow().UtcDateTime, Version = review.Version + 1 };
        return await reviews.TryUpdateAsync(updated, review.Version, ct).ConfigureAwait(false)
            ? V3Outcome<V3ArchitectReview>.Ok(updated)
            : V3Outcome<V3ArchitectReview>.Fail(V3Status.Conflict, "REVIEW_CHANGED");
    }

    /// <summary>The assigned architect may download artifacts of the shared package while the review is not withdrawn.</summary>
    public async Task<V3Outcome<ArtifactDownload>> DownloadAsArchitectAsync(Guid architectId, Guid reviewId, Guid artifactId, CancellationToken ct)
    {
        var review = await reviews.GetAsync(reviewId, ct).ConfigureAwait(false);
        if (review is null || review.ArchitectId != architectId || review.State == ReviewStates.Withdrawn)
            return V3Outcome<ArtifactDownload>.Fail(V3Status.NotFound, "ARTIFACT_NOT_FOUND");
        var record = await records.GetOwnedAsync(review.OwnerId, artifactId, ct).ConfigureAwait(false);
        if (record is null || record.JobId != review.ArtifactJobId || record.GeometryHash != review.IntegrityHash
            || record.ExpiresAtUtc <= time.GetUtcNow().UtcDateTime)
            return V3Outcome<ArtifactDownload>.Fail(V3Status.NotFound, "ARTIFACT_NOT_FOUND");
        var content = await blobs.GetAsync(record.Id, ct).ConfigureAwait(false);
        if (content is null || content.LongLength != record.SizeBytes || ArtifactJobService.Sha256Hex(content) != record.Sha256)
            return V3Outcome<ArtifactDownload>.Fail(V3Status.Unavailable, "ARTIFACT_INTEGRITY_FAILED");
        return V3Outcome<ArtifactDownload>.Ok(new ArtifactDownload(record, content));
    }
}
