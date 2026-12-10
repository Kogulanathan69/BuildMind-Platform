using System.Text.Json;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Abstractions.Errors;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Versioning;

namespace BuildMind.Application.ContractTests.Integration;

internal static class FinalPlanConfirmationApplicationFacadeContractScenarios
{
    private static readonly Guid ProjectId = Id(1);
    private static readonly Guid PlanId = Id(2);
    private static readonly Guid RevisionId = Id(3);
    private static readonly Guid LandRevisionId = Id(4);
    private static readonly Guid RequirementsRevisionId = Id(5);
    private static readonly Guid ValidationId = Id(6);
    private static readonly Guid OwnerId = Id(7);
    private const string ProtectedOwnerMarker = "final-confirmation-facade-owner";

    public static void Register(Action<string, Action> run)
    {
        run("FC-TU-01 trusted facade denies missing authentication before protected work", () =>
        {
            foreach (Guid? actorId in new Guid?[] { null, Guid.Empty })
            {
                var currentUser = new CurrentUserDouble(actorId);
                var facade = new FinalPlanConfirmationApplicationFacade(
                    currentUser,
                    UnreachableConfirmationService());

                var result = facade.ConfirmAsync(Command("anonymous-protected-hash"))
                    .GetAwaiter().GetResult();

                Check(result.Status == ConfirmationStatus.Unauthorized,
                    "Unauthenticated final confirmation was not denied.");
                Check(result.Confirmation is null &&
                      result.ExpectedConfirmationId is null &&
                      result.ExpectedRevisionId is null &&
                      result.PublicationStatus == ConfirmationPublicationStatus.NotAttempted,
                    "Authentication denial returned protected confirmation state.");
                Check(currentUser.RequiredUserCalls == 1,
                    "Trusted identity was not resolved exactly once.");
                Check(Sanitized(result, "anonymous-protected-hash"),
                    "Authentication denial disclosed protected request data.");
            }
        });

        run("FC-TU-02 trusted facade delegates the authenticated actor exactly", () =>
        {
            var fixture = new Fixture(OwnerId, ownsProject: true);

            var result = fixture.Confirm();

            Check(result.Status == ConfirmationStatus.Confirmed && result.Confirmation is not null,
                "Valid trusted confirmation was not delegated successfully.");
            Check(result.Confirmation!.ConfirmedBy == OwnerId,
                "Confirmation did not bind the trusted current actor.");
            Check(fixture.CurrentUser.RequiredUserCalls == 1,
                "Trusted identity was resolved more than once.");
            Check(fixture.ObservedActors.Count > 0 &&
                  fixture.ObservedActors.All(actor => actor == OwnerId),
                "A non-authenticated actor reached ownership checks.");
            Check(fixture.TransactionCalls == 1 && fixture.ReportCalls == 1,
                "Valid delegation did not preserve confirmation side effects.");
        });

        run("FC-TU-03 trusted facade preserves cross-owner denial without side effects", () =>
        {
            var foreignActor = Id(8);
            var fixture = new Fixture(foreignActor, ownsProject: false);

            var result = fixture.Confirm();

            Check(result.Status == ConfirmationStatus.Unauthorized,
                "Cross-owner final confirmation was not denied.");
            Check(result.Confirmation is null &&
                  result.ExpectedConfirmationId is null &&
                  result.ExpectedRevisionId is null &&
                  result.PublicationStatus == ConfirmationPublicationStatus.NotAttempted,
                "Cross-owner denial returned protected confirmation state.");
            Check(fixture.TransactionCalls == 0 && fixture.ReportCalls == 0,
                "Cross-owner denial reached confirmation side effects.");
            Check(fixture.ObservedActors.SequenceEqual([foreignActor]),
                "Ownership did not receive the exact trusted foreign actor.");
            Check(Sanitized(result, fixture.GeometryHash, foreignActor.ToString(), ProtectedOwnerMarker),
                "Cross-owner denial disclosed protected scope or validation data.");
        });

        run("FC-TU-04 trusted facade rejects pre-cancelled work before identity resolution", () =>
        {
            var currentUser = new CurrentUserDouble(OwnerId);
            var facade = new FinalPlanConfirmationApplicationFacade(
                currentUser,
                UnreachableConfirmationService());
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            CheckThrows<OperationCanceledException>(() =>
                facade.ConfirmAsync(Command("cancelled-protected-hash"), cancellation.Token)
                    .GetAwaiter().GetResult());
            Check(currentUser.RequiredUserCalls == 0,
                "Pre-cancelled confirmation resolved identity or reached protected work.");
        });

        run("FC-TU-05 trusted facade propagates genuine caller cancellation", () =>
        {
            using var cancellation = new CancellationTokenSource();
            var fixture = new Fixture(
                OwnerId,
                ownsProject: true,
                onOwnership: () => cancellation.Cancel());

            CheckThrows<OperationCanceledException>(() =>
                fixture.Confirm(cancellation.Token));
            Check(fixture.CurrentUser.RequiredUserCalls == 1,
                "Caller cancellation caused repeated identity resolution.");
            Check(fixture.TransactionCalls == 0 && fixture.ReportCalls == 0,
                "Caller cancellation reached confirmation side effects.");
        });
    }

    private sealed class Fixture
    {
        private readonly FinalPlanConfirmationApplicationFacade facade;
        private readonly ConfirmPlanCommand command;

        public Fixture(Guid actorId, bool ownsProject, Action? onOwnership = null)
        {
            CurrentUser = new CurrentUserDouble(actorId);
            var geometry = Geometry();
            var geometryJson = JsonSerializer.Serialize(geometry, PlanEditorJson.StrictOptions);
            GeometryHash = PlanRevisionService.ComputeGeometryHash(geometryJson);
            var revision = Revision(geometryJson, GeometryHash);
            var ownership = new TestProjectOwnershipGate((projectId, observedActor, token) =>
            {
                token.ThrowIfCancellationRequested();
                ObservedActors.Add(observedActor);
                onOwnership?.Invoke();
                token.ThrowIfCancellationRequested();
                return Task.FromResult(projectId == ProjectId && ownsProject);
            });
            var service = new FinalPlanConfirmationService(
                ownership,
                new TestPlanRevisionStore(revision),
                new TestApplicableInputRevisionSource((projectId, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    Check(projectId == ProjectId, "Applicable inputs received another project.");
                    return Task.FromResult(new ApplicableInputRevisions(
                        LandRevisionId,
                        RequirementsRevisionId));
                }),
                new TestValidationFreshnessPolicy(true),
                new TestFinalConfirmationTransaction((confirmation, exactRevision, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    TransactionCalls++;
                    Check(exactRevision.RevisionId == RevisionId,
                        "Transaction received another revision.");
                    return Task.FromResult(new ConfirmationResult(
                        ConfirmationStatus.Confirmed,
                        confirmation));
                }),
                new TestConfirmedPlanSnapshotSink((confirmation, exactRevision, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    ReportCalls++;
                    Check(confirmation.ConfirmedBy == actorId && exactRevision.RevisionId == RevisionId,
                        "Report sink lost the trusted confirmation binding.");
                    return Task.CompletedTask;
                }),
                new FixedTimeProvider(DateTimeOffset.Parse("2026-11-23T00:00:00Z")));
            facade = new FinalPlanConfirmationApplicationFacade(CurrentUser, service);
            command = Command(GeometryHash);
        }

        public CurrentUserDouble CurrentUser { get; }
        public List<Guid> ObservedActors { get; } = [];
        public string GeometryHash { get; }
        public int TransactionCalls { get; private set; }
        public int ReportCalls { get; private set; }

        public ConfirmationResult Confirm(CancellationToken cancellationToken = default) =>
            facade.ConfirmAsync(command, cancellationToken).GetAwaiter().GetResult();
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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static FinalPlanConfirmationService UnreachableConfirmationService() =>
        (FinalPlanConfirmationService)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(FinalPlanConfirmationService));

    private static ConfirmPlanCommand Command(string geometryHash) =>
        new(ProjectId, PlanId, RevisionId, geometryHash, AcknowledgedWarnings: true);

    private static PlanRevisionSnapshot Revision(string geometryJson, string geometryHash) => new(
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
            ValidatorVersion = ProtectedOwnerMarker,
            GeometryHash = geometryHash,
            GeometryValid = true,
            RequirementsMatch = true,
            RegulatoryEvidenceStatus = "VERIFIED",
            HasBlockingIssues = false,
            ValidatedAtUtc = DateTimeOffset.Parse("2026-11-23T00:00:00Z")
        },
        null,
        OwnerId,
        DateTimeOffset.Parse("2026-11-23T00:00:00Z"),
        "Trusted confirmation facade fixture");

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
            YDirection = "up"
        },
        Floors =
        [
            new FloorDto
            {
                Id = Id(20),
                Level = 0,
                Rooms = [],
                Walls = [],
                Openings = []
            }
        ]
    };

    private static CoordinatePointDto Point(double x, double y) => new() { X = x, Y = y };

    private static bool Sanitized(ConfirmationResult result, params string[] protectedValues)
    {
        var json = JsonSerializer.Serialize(result, PlanEditorJson.StrictOptions);
        return protectedValues.All(value =>
            !json.Contains(value, StringComparison.OrdinalIgnoreCase));
    }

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

        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
