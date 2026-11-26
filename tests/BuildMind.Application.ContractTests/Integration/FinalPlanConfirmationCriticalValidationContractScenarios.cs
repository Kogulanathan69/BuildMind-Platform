using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Versioning;

namespace BuildMind.Application.ContractTests.Integration;

internal static class FinalPlanConfirmationCriticalValidationContractScenarios
{
    private static readonly Guid ProjectId = Guid.Parse("61000000-0000-4000-8000-000000000001");
    private static readonly Guid PlanId = Guid.Parse("61000000-0000-4000-8000-000000000002");
    private static readonly Guid RevisionId = Guid.Parse("61000000-0000-4000-8000-000000000003");
    private static readonly Guid LandRevisionId = Guid.Parse("61000000-0000-4000-8000-000000000004");
    private static readonly Guid RequirementsRevisionId = Guid.Parse("61000000-0000-4000-8000-000000000005");
    private static readonly Guid ValidationId = Guid.Parse("61000000-0000-4000-8000-000000000006");
    private static readonly Guid ActorId = Guid.Parse("61000000-0000-4000-8000-000000000007");

    public static void Register(Action<string, Action> run)
    {
        run("FC-CV-01 invalid geometry blocks confirmation despite warning acknowledgement", () =>
            AssertCriticalValidationRejected(geometryValid: false, hasBlockingIssues: false));

        run("FC-CV-02 blocking issues block confirmation despite warning acknowledgement", () =>
            AssertCriticalValidationRejected(geometryValid: true, hasBlockingIssues: true));
    }

    private static void AssertCriticalValidationRejected(
        bool geometryValid,
        bool hasBlockingIssues)
    {
        var geometry = Geometry();
        var geometryJson = JsonSerializer.Serialize(geometry, PlanEditorJson.StrictOptions);
        var geometryHash = PlanRevisionService.ComputeGeometryHash(geometryJson);
        var revision = Revision(
            geometryJson,
            geometryHash,
            geometryValid,
            hasBlockingIssues);
        var transactionCalls = 0;
        var reportCalls = 0;
        var ownershipCalls = 0;
        var service = new FinalPlanConfirmationService(
            new TestProjectOwnershipGate((projectId, actorId, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ownershipCalls++;
                return Task.FromResult(projectId == ProjectId && actorId == ActorId);
            }),
            new TestPlanRevisionStore(revision),
            new TestApplicableInputRevisionSource((projectId, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Check(projectId == ProjectId, "Critical validation read inputs for another project.");
                return Task.FromResult(new ApplicableInputRevisions(
                    LandRevisionId,
                    RequirementsRevisionId));
            }),
            new TestValidationFreshnessPolicy(true),
            new TestFinalConfirmationTransaction((confirmation, _, _) =>
            {
                transactionCalls++;
                return Task.FromResult(new ConfirmationResult(
                    ConfirmationStatus.Confirmed,
                    confirmation));
            }),
            new TestConfirmedPlanSnapshotSink((_, _, _) =>
            {
                reportCalls++;
                return Task.CompletedTask;
            }),
            TimeProvider.System);

        var result = service.ConfirmAsync(
            new ConfirmPlanCommand(
                ProjectId,
                PlanId,
                RevisionId,
                geometryHash,
                AcknowledgedWarnings: true),
            ActorId).GetAwaiter().GetResult();

        Check(result.Status == ConfirmationStatus.BlockingIssues,
            $"Critical validation returned {result.Status} instead of BlockingIssues.");
        Check(result.Confirmation is null,
            "Critical validation failure returned a confirmed-plan payload.");
        Check(result.ExpectedConfirmationId is null && result.ExpectedRevisionId is null,
            "Pre-transaction validation failure returned reconciliation identities.");
        Check(result.PublicationStatus == ConfirmationPublicationStatus.NotAttempted,
            "Critical validation failure claimed report publication.");
        Check(transactionCalls == 0,
            "Critical validation failure reached the confirmation transaction.");
        Check(reportCalls == 0,
            "Critical validation failure reached the report sink.");
        Check(ownershipCalls == 1,
            "Critical validation failure bypassed or repeated the initial ownership check.");

        AssertNoProtectedDetails(result, revision, geometryHash, geometryJson);
    }

    private static void AssertNoProtectedDetails(
        ConfirmationResult result,
        PlanRevisionSnapshot revision,
        string geometryHash,
        string geometryJson)
    {
        var response = JsonSerializer.Serialize(result, PlanEditorJson.StrictOptions);
        foreach (var protectedValue in new[]
        {
            ProjectId.ToString(),
            PlanId.ToString(),
            RevisionId.ToString(),
            ActorId.ToString(),
            ValidationId.ToString(),
            revision.LandRevisionId.ToString(),
            revision.RequirementsRevisionId.ToString(),
            geometryHash,
            geometryJson,
            "critical-validation-owner",
        })
        {
            Check(!response.Contains(protectedValue, StringComparison.OrdinalIgnoreCase),
                "Critical validation failure disclosed protected confirmation data.");
        }
    }

    private static PlanRevisionSnapshot Revision(
        string geometryJson,
        string geometryHash,
        bool geometryValid,
        bool hasBlockingIssues) => new(
            RevisionId,
            PlanId,
            ProjectId,
            null,
            1,
            GeometrySchemaInfo.DraftVersion,
            geometryJson,
            geometryHash,
            LandRevisionId,
            RequirementsRevisionId,
            new PlanValidationReferenceDto
            {
                ValidationId = ValidationId,
                ValidatorVersion = "critical-validation-owner",
                GeometryHash = geometryHash,
                GeometryValid = geometryValid,
                RequirementsMatch = false,
                RegulatoryEvidenceStatus = "NOT_VERIFIED",
                HasBlockingIssues = hasBlockingIssues,
                ValidatedAtUtc = DateTimeOffset.Parse("2026-11-23T00:00:00Z"),
            },
            null,
            ActorId,
            DateTimeOffset.Parse("2026-11-23T00:00:00Z"),
            "Critical validation fixture");

    private static PlanGeometryDto Geometry() => new()
    {
        SchemaVersion = GeometrySchemaInfo.DraftVersion,
        ProjectId = ProjectId,
        PlanId = PlanId,
        LandRevisionId = LandRevisionId,
        RequirementsRevisionId = RequirementsRevisionId,
        CoordinateSystem = new CoordinateSystemDto
        {
            Type = "localCartesian",
            Unit = "m",
            Origin = Point(0, 0),
            XDirection = "right",
            YDirection = "up",
        },
        Floors =
        [
            new FloorDto
            {
                Id = Guid.Parse("62000000-0000-4000-8000-000000000001"),
                Level = 0,
                Rooms =
                [
                    new RoomDto
                    {
                        Id = Guid.Parse("62000000-0000-4000-8000-000000000002"),
                        Name = "Critical validation room",
                        Type = "bedroom",
                        Polygon = [Point(0, 0), Point(4, 0), Point(4, 3), Point(0, 3), Point(0, 0)],
                        WallIds = WallIds,
                    },
                ],
                Walls =
                [
                    Wall(WallIds[0], 0, 0, 4, 0),
                    Wall(WallIds[1], 4, 0, 4, 3),
                    Wall(WallIds[2], 4, 3, 0, 3),
                    Wall(WallIds[3], 0, 3, 0, 0),
                ],
                Openings = [],
            },
        ],
    };

    private static readonly Guid[] WallIds =
    [
        Guid.Parse("62000000-0000-4000-8000-000000000003"),
        Guid.Parse("62000000-0000-4000-8000-000000000004"),
        Guid.Parse("62000000-0000-4000-8000-000000000005"),
        Guid.Parse("62000000-0000-4000-8000-000000000006"),
    ];

    private static CoordinatePointDto Point(double x, double y) => new() { X = x, Y = y };

    private static WallDto Wall(
        Guid id,
        double startX,
        double startY,
        double endX,
        double endY) => new()
        {
            Id = id,
            Start = Point(startX, startY),
            End = Point(endX, endY),
            Thickness = 0.2,
        };

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
