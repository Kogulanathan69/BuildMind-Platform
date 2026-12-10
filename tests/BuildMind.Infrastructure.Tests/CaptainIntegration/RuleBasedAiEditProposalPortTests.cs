using System.Reflection;
using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Infrastructure.CaptainIntegration;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

/// <summary>
/// The rule-based proposal parser against a real generated plan (3 bedrooms, 3 bathrooms, shared walls). The commands
/// it proposes are what the planner then previews, so every resize must carry the approved neighbour policy that
/// connected plans require, and every refusal must say which part of the request was the problem.
/// </summary>
public sealed class RuleBasedAiEditProposalPortTests
{
    private static readonly Guid ProjectId = Guid.Parse("9bd9c2fc-6945-4041-945a-eaf68db26c1f");
    private static readonly Guid PlanId = Guid.Parse("bfc37dae-3630-55a8-a290-d3a35ee3b428");
    private static readonly Guid RevisionId = Guid.Parse("f35584cd-b394-4aa5-ba46-03e59fdc9dbc");
    private static readonly Guid Bedroom1 = Guid.Parse("f2fbf5e0-5bce-5937-b20d-77a282fe3d2e");
    private static readonly Guid Kitchen = Guid.Parse("79bff3d9-28ff-5e78-8692-a57125c48cc0");
    private static readonly Guid Bathroom2 = Guid.Parse("f23bb884-9d0c-5bd1-9736-dbdd15ac5b90");
    private static readonly Guid LivingRoom = Guid.Parse("f60b981f-e320-5ae0-b97f-e24c25c54dab");

    private sealed class Store(string geometryJson) : IPlanRevisionStore
    {
        public Task<PlanRevisionSnapshot?> GetCurrentAsync(Guid projectId, Guid planId, CancellationToken cancellationToken) =>
            Task.FromResult<PlanRevisionSnapshot?>(new PlanRevisionSnapshot(RevisionId, PlanId, ProjectId, null, 1, "0.1-draft", geometryJson,
                "sha256:x", Guid.NewGuid(), Guid.NewGuid(),
                new PlanValidationReferenceDto
                {
                    ValidationId = Guid.NewGuid(), ValidatorVersion = "t", GeometryHash = "sha256:x", GeometryValid = true,
                    RequirementsMatch = true, RegulatoryEvidenceStatus = "VERIFIED", HasBlockingIssues = false, ValidatedAtUtc = DateTimeOffset.UtcNow,
                }, null, Guid.NewGuid(), DateTimeOffset.UtcNow, null));
        public Task<PlanRevisionSnapshot?> GetAsync(Guid projectId, Guid planId, Guid revisionId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlanRevisionSnapshot>> GetHistoryAsync(Guid projectId, Guid planId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AppendRevisionResult> TryAppendAtomicallyAsync(Guid expectedBaseRevisionId, PlanRevisionSnapshot proposedRevision, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static string PlanJson()
    {
        using var stream = typeof(RuleBasedAiEditProposalPortTests).Assembly
            .GetManifestResourceStream("BuildMind.Tests.AiEditPlanGeometry") ?? throw new InvalidOperationException("fixture missing");
        return new StreamReader(stream).ReadToEnd();
    }

    private static Task<AiEditProposal> Propose(string instruction) =>
        new RuleBasedAiEditProposalPort(new Store(PlanJson())).ProposeAsync(ProjectId, PlanId, RevisionId, instruction, "c", CancellationToken.None);

    private static (PlanEditCommandDto Command, JsonElement Payload) Single(AiEditProposal proposal)
    {
        Assert.Equal(AiEditProposalStatus.Proposed, proposal.Status);
        var command = Assert.Single(proposal.Commands);
        return (command, command.Payload);
    }

    private static double Num(JsonElement payload, string name) => payload.GetProperty(name).GetDouble();

    [Fact]
    public async Task Making_a_connected_room_bigger_asks_the_planner_to_adjust_the_neighbours()
    {
        // Root cause of the Bedroom 1 failure: without a neighbour policy the planner refuses every room that shares a wall.
        var (command, payload) = Single(await Propose("make Bedroom 1 bigger"));
        Assert.Equal(PlanEditCommandTypes.ResizeRoom, command.CommandType);
        Assert.Equal(Bedroom1, command.TargetId);
        Assert.Equal("adjustAdjacent", payload.GetProperty("neighborPolicy").GetString());
        Assert.Equal(Math.Sqrt(1.10), Num(payload, "scaleX"), 5);
        Assert.Equal(Num(payload, "scaleX"), Num(payload, "scaleY"), 9);
    }

    [Fact]
    public async Task Moving_a_connected_room_also_carries_the_neighbour_policy()
    {
        var (command, payload) = Single(await Propose("move the kitchen east by 0.5 m"));
        Assert.Equal(PlanEditCommandTypes.MoveRoom, command.CommandType);
        Assert.Equal("adjustAdjacent", payload.GetProperty("neighborPolicy").GetString());
    }

    [Fact]
    public async Task Increasing_one_dimension_by_a_percentage_scales_only_that_axis()
    {
        var (command, payload) = Single(await Propose("Increase the kitchen width by 5%"));
        Assert.Equal(Kitchen, command.TargetId);
        Assert.Equal(1.05, Num(payload, "scaleX"), 6);
        Assert.Equal(1.0, Num(payload, "scaleY"), 6);
    }

    [Fact]
    public async Task Reducing_a_depth_in_metres_converts_the_length_into_a_scale_of_the_real_room()
    {
        var (command, payload) = Single(await Propose("Reduce Bathroom 2 depth by 0.1 metres"));
        Assert.Equal(Bathroom2, command.TargetId);
        Assert.Equal(1.0, Num(payload, "scaleX"), 6);
        Assert.Equal((2.4 - 0.1) / 2.4, Num(payload, "scaleY"), 4); // Bathroom 2 is 2.00 x 2.40 m
    }

    [Theory]
    [InlineData("reduce the kitchen depth by 10 cm", 0.1)]
    [InlineData("reduce the kitchen depth by 100 mm", 0.1)]
    public async Task Centimetres_and_millimetres_are_accepted(string text, double metres)
    {
        var (_, payload) = Single(await Propose(text));
        Assert.Equal((4.8 - metres) / 4.8, Num(payload, "scaleY"), 4); // Kitchen is 2.50 x 4.80 m
    }

    [Fact]
    public async Task More_spacious_means_a_ten_percent_area_increase_in_both_directions()
    {
        var (command, payload) = Single(await Propose("Make the living room more spacious"));
        Assert.Equal(LivingRoom, command.TargetId);
        Assert.Equal(Math.Sqrt(1.10), Num(payload, "scaleX"), 5);
        Assert.Equal(Num(payload, "scaleX"), Num(payload, "scaleY"), 9);
    }

    [Fact]
    public async Task A_stated_direction_decides_which_side_of_the_room_stays_fixed()
    {
        // Kitchen: x 21.4347 .. 23.9347. Growing toward the west keeps the east wall (max x) fixed.
        var (_, payload) = Single(await Propose("make the kitchen wider by 0.3 m toward the west"));
        Assert.Equal(23.9347, Num(payload, "anchorX"), 3);
        var (_, east) = Single(await Propose("make the kitchen wider by 0.3 m toward the east"));
        Assert.Equal(21.4347, Num(east, "anchorX"), 3);
    }

    [Fact]
    public async Task A_direction_on_the_wrong_axis_is_refused_with_its_own_code()
    {
        var proposal = await Propose("make the kitchen wider by 0.3 m toward the north");
        Assert.Equal(AiEditProposalStatus.Rejected, proposal.Status);
        Assert.Equal("DIRECTION_NOT_APPLICABLE", proposal.Diagnostics[0].Code);
    }

    [Fact]
    public async Task A_room_type_shared_by_several_rooms_is_ambiguous_and_names_the_candidates()
    {
        var proposal = await Propose("make the bedroom bigger");
        Assert.Equal(AiEditProposalStatus.Rejected, proposal.Status);
        Assert.Equal("AMBIGUOUS_TARGET", proposal.Diagnostics[0].Code);
        Assert.All(new[] { "Bedroom 1", "Bedroom 2", "Bedroom 3" }, name => Assert.Contains(name, proposal.Diagnostics[0].Message));
    }

    [Fact]
    public async Task An_unknown_room_is_refused_and_the_plan_rooms_are_listed()
    {
        var proposal = await Propose("make the garage bigger");
        Assert.Equal("TARGET_NOT_FOUND", proposal.Diagnostics[0].Code);
        Assert.Contains("Kitchen", proposal.Diagnostics[0].Message);
    }

    [Fact]
    public async Task A_dimension_change_without_an_amount_is_not_guessed()
    {
        var proposal = await Propose("increase the kitchen width");
        Assert.Equal(AiEditProposalStatus.Rejected, proposal.Status);
        Assert.Equal("AMOUNT_REQUIRED", proposal.Diagnostics[0].Code);
    }

    [Theory]
    [InlineData("increase the kitchen width by 80%")]
    [InlineData("increase the kitchen width by 9 m")]
    public async Task Amounts_outside_the_supported_range_are_refused(string text)
    {
        var proposal = await Propose(text);
        Assert.Equal("AMOUNT_OUT_OF_RANGE", proposal.Diagnostics[0].Code);
    }

    [Fact]
    public async Task Unsupported_operations_are_not_advertised_as_working()
    {
        var proposal = await Propose("add a swimming pool next to the kitchen");
        Assert.Equal("INSTRUCTION_NOT_SUPPORTED", proposal.Diagnostics[0].Code);
    }

    [Fact]
    public void The_fixture_resource_is_embedded() =>
        Assert.NotNull(typeof(RuleBasedAiEditProposalPortTests).Assembly.GetManifestResourceStream("BuildMind.Tests.AiEditPlanGeometry"));
}
