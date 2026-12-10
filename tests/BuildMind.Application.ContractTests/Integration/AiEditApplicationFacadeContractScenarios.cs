using System.Text.Json;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Editing;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;

namespace BuildMind.Application.ContractTests.Integration;

internal static class AiEditApplicationFacadeContractScenarios
{
    public static void Register(Action<string, Action> run)
    {
        run("AI edit facade rejects null dependencies", () =>
        {
            var uninitializedService = (AiEditOrchestrationService)
                System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
                    typeof(AiEditOrchestrationService));

            CheckThrows<ArgumentNullException>(() =>
                _ = new AiEditApplicationFacade(null!, uninitializedService));
            CheckThrows<ArgumentNullException>(() =>
                _ = new AiEditApplicationFacade(new CurrentUserDouble(Id(1)), null!));
        });

        run("AI edit facade delegates with the trusted current actor", () =>
        {
            var fixture = new Fixture();

            var result = fixture.Preview();

            Check(result.Status == AiEditOrchestrationStatus.CandidateCreated,
                "Valid AI edit orchestration did not create a candidate.");
            Check(result.Candidate is not null && result.Diagnostic is null,
                "Successful delegation returned an invalid response shape.");
            Check(fixture.CurrentUser.RequiredUserCalls == 1,
                "The trusted actor was not resolved exactly once.");
            Check(fixture.LastOwnershipActor == fixture.OwnerId,
                "Delegation used an identity other than the trusted current actor.");
            Check(fixture.AiCalls == 1 && fixture.ComputeCalls == 1 && fixture.Candidates.CreateCalls == 1,
                "The facade bypassed or repeated the existing orchestration.");
        });

        run("AI edit facade denies missing authentication before protected dependencies", () =>
        {
            foreach (Guid? actor in new Guid?[] { null, Guid.Empty })
            {
                var fixture = new Fixture(actor, useDefaultActor: false);

                var result = fixture.Preview();

                Check(result.Status == AiEditOrchestrationStatus.Unauthorized,
                    "A missing or invalid principal was not denied.");
                Check(result.Candidate is null && result.Diagnostic is null,
                    "Authentication denial disclosed protected data.");
                Check(fixture.OwnershipCalls == 0 && fixture.RevisionReads == 0 &&
                      fixture.InputCalls == 0 && fixture.AiCalls == 0 &&
                      fixture.ComputeCalls == 0 && fixture.Candidates.CreateCalls == 0,
                    "Authentication denial reached a protected dependency.");
            }
        });

        run("AI edit facade exposes no caller-controlled actor identity", () =>
        {
            var fixture = new Fixture();

            var result = fixture.Preview();

            Check(result.Status == AiEditOrchestrationStatus.CandidateCreated,
                "Trusted delegation unexpectedly failed.");
            Check(typeof(AiEditPreviewCommand).GetProperties().All(property =>
                    !property.Name.Contains("Actor", StringComparison.OrdinalIgnoreCase) &&
                    !property.Name.Contains("Owner", StringComparison.OrdinalIgnoreCase) &&
                    !property.Name.Contains("User", StringComparison.OrdinalIgnoreCase)),
                "The AI edit request exposes a caller-controlled actor field.");
            Check(fixture.ObservedOwnershipActors.Count > 0 &&
                  fixture.ObservedOwnershipActors.All(actor => actor == fixture.OwnerId),
                "A dependency observed an actor other than the authenticated principal.");
        });

        run("AI edit facade preserves cross-owner denial without disclosure", () =>
        {
            var fixture = new Fixture(Id(99), useDefaultActor: false);

            var result = fixture.Preview();

            Check(result.Status == AiEditOrchestrationStatus.Unauthorized,
                "A foreign actor was not denied.");
            Check(result.Candidate is null && Sanitized(result) && fixture.HasNoProtectedScope(result),
                "Cross-owner denial disclosed protected data.");
            Check(fixture.OwnershipCalls == 1 && fixture.AiCalls == 0 &&
                  fixture.ComputeCalls == 0 && fixture.Candidates.CreateCalls == 0,
                "Cross-owner denial reached AI, compute, or persistence dependencies.");
        });

        run("AI edit facade preserves ownership revocation before AI invocation", () =>
        {
            var fixture = new Fixture { RevokeAfterFirstOwnershipCheck = true };

            var result = fixture.Preview();

            Check(result.Status == AiEditOrchestrationStatus.Unauthorized,
                "Ownership revocation between authorization checks was not denied.");
            Check(result.Candidate is null && Sanitized(result) && fixture.HasNoProtectedScope(result),
                "Revocation denial disclosed protected data.");
            Check(fixture.OwnershipCalls == 2 && fixture.AiCalls == 0 &&
                  fixture.ComputeCalls == 0 && fixture.Candidates.CreateCalls == 0,
                "Revocation did not stop before AI and candidate work.");
        });

        run("AI edit facade propagates preflight and in-flight caller cancellation", () =>
        {
            var preflight = new Fixture();
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                CheckThrows<OperationCanceledException>(() => preflight.Preview(cancellation.Token));
            }
            Check(preflight.CurrentUser.RequiredUserCalls == 0 && preflight.OwnershipCalls == 0,
                "Pre-cancelled work resolved identity or reached authorization.");

            using var inFlightCancellation = new CancellationTokenSource();
            var inFlight = new Fixture { CancelDuringAiProposal = inFlightCancellation };

            CheckThrows<OperationCanceledException>(() => inFlight.Preview(inFlightCancellation.Token));

            Check(inFlight.AiCalls == 1 && inFlight.ComputeCalls == 0 &&
                  inFlight.Candidates.CreateCalls == 0,
                "In-flight cancellation did not stop candidate work.");
        });

        run("AI edit facade preserves sanitized AI dependency failures", () =>
        {
            const string protectedValue = "private-provider-detail-owner-geometry";
            foreach (var item in new (Exception Failure, AiEditOrchestrationStatus Status)[]
                     {
                         (new TimeoutException(protectedValue), AiEditOrchestrationStatus.DependencyTimeout),
                         (new HttpRequestException(protectedValue), AiEditOrchestrationStatus.DependencyUnavailable),
                         (new InvalidOperationException(protectedValue),
                             AiEditOrchestrationStatus.UnexpectedInternalFailure)
                     })
            {
                var fixture = new Fixture { AiFailure = item.Failure };

                var result = fixture.Preview();

                Check(result.Status == item.Status, "AI dependency classification changed.");
                Check(result.Candidate is null && result.Diagnostic is not null,
                    "AI dependency failure returned an invalid response shape.");
                Check(Sanitized(result) &&
                      fixture.HasNoProtectedScope(result) &&
                      !JsonSerializer.Serialize(result).Contains(protectedValue, StringComparison.Ordinal),
                    "AI dependency failure disclosed protected provider data.");
                Check(fixture.AiCalls == 1 && fixture.ComputeCalls == 0 &&
                      fixture.Candidates.CreateCalls == 0,
                    "AI dependency failure reached compute or persistence.");
            }
        });
    }

    private static bool Sanitized(AiEditOrchestrationResult result) =>
        result.Diagnostic is null ||
        (result.Diagnostic.AffectedEntityId is null &&
         !string.IsNullOrWhiteSpace(result.Diagnostic.SafeMessage));

    private sealed class Fixture
    {
        private readonly AiEditApplicationFacade facade;
        private readonly PlanRevisionSnapshot revision;

        public Fixture(Guid? actorId = null, bool useDefaultActor = true)
        {
            OwnerId = Id(1);
            ProjectId = Id(2);
            PlanId = Id(3);
            LandRevisionId = Id(4);
            RequirementsRevisionId = Id(5);
            CurrentUser = new CurrentUserDouble(useDefaultActor && actorId is null ? OwnerId : actorId);

            var geometry = Geometry(ProjectId, PlanId, LandRevisionId, RequirementsRevisionId);
            var geometryJson = JsonSerializer.Serialize(geometry, PlanEditorJson.StrictOptions);
            var geometryHash = PlanRevisionService.ComputeGeometryHash(geometryJson);
            revision = new PlanRevisionSnapshot(
                Id(6), PlanId, ProjectId, null, 1, geometry.SchemaVersion, geometryJson, geometryHash,
                LandRevisionId, RequirementsRevisionId, Evidence(geometryHash), null, OwnerId,
                DateTimeOffset.Parse("2026-11-23T00:00:00Z"), "base");

            var revisions = new RevisionStoreDouble(revision, () => RevisionReads++);
            Candidates = new CandidateStoreDouble();
            var ownership = new TestProjectOwnershipGate((project, actor, token) =>
            {
                token.ThrowIfCancellationRequested();
                OwnershipCalls++;
                LastOwnershipActor = actor;
                ObservedOwnershipActors.Add(actor);
                return Task.FromResult(
                    project == ProjectId && actor == OwnerId &&
                    (!RevokeAfterFirstOwnershipCheck || OwnershipCalls == 1));
            });
            var inputs = new TestApplicableInputRevisionSource((project, token) =>
            {
                token.ThrowIfCancellationRequested();
                InputCalls++;
                Check(project == ProjectId, "Applicable inputs received another project.");
                return Task.FromResult(new ApplicableInputRevisions(LandRevisionId, RequirementsRevisionId));
            });
            var ai = new TestAiEditProposalPort((project, plan, baseRevision, _, correlation, token) =>
            {
                AiCalls++;
                Check(project == ProjectId && plan == PlanId && baseRevision == revision.RevisionId,
                    "AI proposal received another mutation scope.");
                Check(correlation == "ai-facade-correlation", "AI proposal lost its correlation binding.");
                CancelDuringAiProposal?.Cancel();
                token.ThrowIfCancellationRequested();
                return AiFailure is null
                    ? Task.FromResult(new AiEditProposal(AiEditProposalStatus.Proposed, [Command()], []))
                    : Task.FromException<AiEditProposal>(AiFailure);
            });
            var compute = new TestPlanEditorComputeClient((request, token) =>
            {
                token.ThrowIfCancellationRequested();
                ComputeCalls++;
                return Task.FromResult(new PlanEditResultDto
                {
                    SchemaVersion = geometry.SchemaVersion,
                    CommandId = request.Command.CommandId,
                    BaseRevisionId = revision.RevisionId,
                    Status = PlanEditStatus.Accepted,
                    CandidateGeometry = geometry,
                    Diagnostics = [],
                    ChangedEntityIds = []
                });
            });
            var candidateService = new CandidatePreviewService(
                ownership,
                revisions,
                inputs,
                new TestConfirmedLandRevisionPort((project, landRevision, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult<ConfirmedLandRevision?>(Land(project, landRevision));
                }),
                new TestAuthorizedRequirementRevisionPort((project, requirementsRevision, actor, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(new RequirementRevisionAccessResult(
                        RequirementRevisionAccessStatus.Found,
                        new RequirementRevisionReference(project, requirementsRevision, "test-only/1"),
                        new ProjectAuthorizationSnapshot(project, actor, new AuthorizationVersion(1))));
                }),
                compute,
                new ValidationEvidenceSourceDouble((_, _, hash, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult<PlanValidationReferenceDto?>(Evidence(hash));
                }),
                new TestPlanValidationEvidenceVerifier((_, _, _, _, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(ValidationEvidenceStatus.Verified);
                }),
                Candidates,
                Candidates,
                new FixedTimeProvider(DateTimeOffset.Parse("2026-11-23T00:00:00Z")),
                TimeSpan.FromMinutes(15));

            facade = new AiEditApplicationFacade(
                CurrentUser,
                new AiEditOrchestrationService(ownership, revisions, inputs, ai, candidateService));
        }

        public Guid OwnerId { get; }
        public Guid ProjectId { get; }
        public Guid PlanId { get; }
        public Guid LandRevisionId { get; }
        public Guid RequirementsRevisionId { get; }
        public CurrentUserDouble CurrentUser { get; }
        public CandidateStoreDouble Candidates { get; }
        public List<Guid> ObservedOwnershipActors { get; } = [];
        public int OwnershipCalls { get; private set; }
        public int RevisionReads { get; private set; }
        public int InputCalls { get; private set; }
        public int AiCalls { get; private set; }
        public int ComputeCalls { get; private set; }
        public Guid LastOwnershipActor { get; private set; }
        public bool RevokeAfterFirstOwnershipCheck { get; init; }
        public Exception? AiFailure { get; init; }
        public CancellationTokenSource? CancelDuringAiProposal { get; init; }

        public AiEditOrchestrationResult Preview(CancellationToken cancellationToken = default) =>
            facade.PreviewAsync(
                    new AiEditPreviewCommand(
                        ProjectId, PlanId, revision.RevisionId,
                        "move the room", "ai-facade-correlation"),
                    cancellationToken)
                .GetAwaiter().GetResult();

        public bool HasNoProtectedScope(AiEditOrchestrationResult result)
        {
            var json = JsonSerializer.Serialize(result);
            return !json.Contains(OwnerId.ToString(), StringComparison.OrdinalIgnoreCase) &&
                   !json.Contains(ProjectId.ToString(), StringComparison.OrdinalIgnoreCase) &&
                   !json.Contains(PlanId.ToString(), StringComparison.OrdinalIgnoreCase) &&
                   !json.Contains(LandRevisionId.ToString(), StringComparison.OrdinalIgnoreCase) &&
                   !json.Contains(RequirementsRevisionId.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class CurrentUserDouble(Guid? userId) : ICurrentUser
    {
        public bool IsAuthenticated => userId is not null && userId != Guid.Empty;
        public Guid? UserId => IsAuthenticated ? userId : null;
        public IReadOnlySet<string> Roles { get; } = new HashSet<string>();
        public int RequiredUserCalls { get; private set; }

        public Guid GetRequiredUserId()
        {
            RequiredUserCalls++;
            if (!IsAuthenticated)
                throw new UnauthenticatedAccessException();
            return userId!.Value;
        }
    }

    private sealed class RevisionStoreDouble(PlanRevisionSnapshot revision, Action read) : IPlanRevisionStore
    {
        public Task<PlanRevisionSnapshot?> GetAsync(
            Guid projectId, Guid planId, Guid revisionId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            read();
            return Task.FromResult<PlanRevisionSnapshot?>(
                revision.ProjectId == projectId && revision.PlanId == planId && revision.RevisionId == revisionId
                    ? revision
                    : null);
        }

        public Task<PlanRevisionSnapshot?> GetCurrentAsync(
            Guid projectId, Guid planId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            read();
            return Task.FromResult<PlanRevisionSnapshot?>(
                revision.ProjectId == projectId && revision.PlanId == planId ? revision : null);
        }

        public Task<IReadOnlyList<PlanRevisionSnapshot>> GetHistoryAsync(
            Guid projectId, Guid planId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("AI facade tests must not list revision history.");

        public Task<AppendRevisionResult> TryAppendAtomicallyAsync(
            Guid expectedBaseRevisionId,
            PlanRevisionSnapshot proposedRevision,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("AI facade tests must not append revisions.");
    }

    internal sealed class CandidateStoreDouble : ICandidatePreviewStore, ICandidatePreviewTransaction
    {
        private CandidatePreviewSnapshot? candidate;
        public int CreateCalls { get; private set; }

        public Task CreateAsync(CandidatePreviewSnapshot value, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CreateCalls++;
            candidate = value;
            return Task.CompletedTask;
        }

        public Task<CandidatePreviewSnapshot?> GetAsync(Guid candidateId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(candidate?.CandidateId == candidateId ? candidate : null);
        }

        public Task<CandidateActionResult> TryApplyAtomicallyAsync(
            CandidatePreviewSnapshot expectedCandidate, PlanRevisionSnapshot proposedRevision,
            DateTimeOffset now, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("AI facade tests must not apply candidates.");

        public Task<CandidateActionResult> TryRejectAtomicallyAsync(
            CandidatePreviewSnapshot expectedCandidate, DateTimeOffset now,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("AI facade tests must not reject candidates.");

        public Task<CandidateActionResult> TryExpireAtomicallyAsync(
            CandidatePreviewSnapshot expectedCandidate, DateTimeOffset now,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("AI facade tests must not expire candidates.");
    }

    private sealed class ValidationEvidenceSourceDouble(
        Func<Guid, Guid, string, CancellationToken, Task<PlanValidationReferenceDto?>> handler)
        : ICandidateValidationEvidenceSource
    {
        public Task<PlanValidationReferenceDto?> GetAsync(
            Guid projectId, Guid planId, string exactGeometryHash, CancellationToken cancellationToken) =>
            handler(projectId, planId, exactGeometryHash, cancellationToken);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PlanValidationReferenceDto Evidence(string geometryHash) => new()
    {
        ValidationId = Id(20),
        ValidatorVersion = "test-only/1",
        GeometryHash = geometryHash,
        GeometryValid = true,
        RequirementsMatch = true,
        RegulatoryEvidenceStatus = "VERIFIED",
        HasBlockingIssues = false,
        ValidatedAtUtc = DateTimeOffset.Parse("2026-11-23T00:00:00Z")
    };

    private static ConfirmedLandRevision Land(Guid projectId, Guid revisionId)
    {
        using var boundary = JsonDocument.Parse("{\"type\":\"Polygon\",\"coordinates\":[]}");
        return new ConfirmedLandRevision(projectId, revisionId, "test-only/1", boundary.RootElement.Clone());
    }

    private static PlanEditCommandDto Command()
    {
        using var payload = JsonDocument.Parse("{\"deltaX\":1,\"deltaY\":0}");
        return new PlanEditCommandDto
        {
            CommandId = Id(7),
            CommandType = PlanEditCommandTypes.MoveRoom,
            FloorId = Id(8),
            TargetId = Id(9),
            Payload = payload.RootElement.Clone()
        };
    }

    private static PlanGeometryDto Geometry(
        Guid projectId, Guid planId, Guid landRevisionId, Guid requirementsRevisionId) => new()
    {
        SchemaVersion = GeometrySchemaInfo.DraftVersion,
        ProjectId = projectId,
        PlanId = planId,
        LandRevisionId = landRevisionId,
        RequirementsRevisionId = requirementsRevisionId,
        CoordinateSystem = new CoordinateSystemDto
        {
            Type = "localCartesian",
            Unit = "m",
            Origin = new CoordinatePointDto { X = 0, Y = 0 },
            XDirection = "right",
            YDirection = "up"
        },
        Floors =
        [
            new FloorDto
            {
                Id = Id(10),
                Level = 0,
                Rooms = [],
                Walls = [],
                Openings = []
            }
        ]
    };

    private static Guid Id(int value) =>
        Guid.Parse($"00000000-0000-0000-0000-{value:D12}");

    private static void CheckThrows<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
