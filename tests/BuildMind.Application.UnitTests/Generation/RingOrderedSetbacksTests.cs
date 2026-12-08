using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.Planning;

namespace BuildMind.Application.UnitTests.Generation;

/// <summary>
/// Capacity and validation index setbacks by the boundary ring (<c>ParcelEdgeIndex</c>); the reviewed edges are stored in the
/// calculation-frame order, which may start elsewhere or run the other way. Setbacks must follow the geometry, not the index.
/// </summary>
public sealed class RingOrderedSetbacksTests
{
    private static readonly CoordinatePointDto[] Ring =
        [P(6.5768, 30.5632), P(0, 7.9437), P(27.3537, 0), P(36.0593, 22.4344), P(6.5768, 30.5632)];

    private static CoordinatePointDto P(double x, double y) => new() { X = x, Y = y };

    private static LandEdge Edge(CoordinatePointDto a, CoordinatePointDto b, string role) =>
        new(Guid.NewGuid(), [a.X, a.Y], [b.X, b.Y], 1, 0, role, null);

    // ring edge i: SIDE, REAR, SIDE, ROAD_FRONTAGE; the frame lists them starting at vertex 1
    private static LandEdge[] FrameShiftedByOne() =>
    [
        Edge(Ring[1], Ring[2], "REAR"), Edge(Ring[2], Ring[3], "SIDE"),
        Edge(Ring[3], Ring[0], "ROAD_FRONTAGE"), Edge(Ring[0], Ring[1], "SIDE"),
    ];

    [Fact]
    public void Setbacks_follow_the_ring_edge_not_the_frame_position()
    {
        var result = SiteContextV3Mapper.RingOrderedSetbacks(Ring, FrameShiftedByOne(), front: 3, rear: 2, side: 1, fallback: null);
        Assert.Equal([1d, 2d, 1d, 3d], result);
    }

    [Fact]
    public void Reversed_frame_edges_still_match_their_ring_edge()
    {
        var reversed = FrameShiftedByOne().Select(e => e with { Start = e.End, End = e.Start }).ToArray();
        Assert.Equal([1d, 2d, 1d, 3d], SiteContextV3Mapper.RingOrderedSetbacks(Ring, reversed, 3, 2, 1, null));
    }

    [Fact]
    public void Unmatched_ring_edge_is_not_invented()
    {
        var partial = FrameShiftedByOne().Take(3).ToArray();
        Assert.Null(SiteContextV3Mapper.RingOrderedSetbacks(Ring, partial, 3, 2, 1, 5));
    }

    [Fact]
    public void Role_without_a_published_value_and_no_fallback_is_unresolved()
    {
        Assert.Null(SiteContextV3Mapper.RingOrderedSetbacks(Ring, FrameShiftedByOne(), front: 3, rear: null, side: 1, fallback: null));
    }

    [Fact]
    public void Fallback_fills_only_the_roles_without_their_own_value()
    {
        Assert.Equal([1d, 4d, 1d, 3d], SiteContextV3Mapper.RingOrderedSetbacks(Ring, FrameShiftedByOne(), 3, null, 1, 4));
    }

    [Fact]
    public void Unassigned_role_is_unresolved()
    {
        var edges = FrameShiftedByOne();
        edges[0] = edges[0] with { Role = "UNASSIGNED" };
        Assert.Null(SiteContextV3Mapper.RingOrderedSetbacks(Ring, edges, 3, 2, 1, 5));
    }

    [Fact]
    public void Ring_ordered_setbacks_applied_to_synthetic_ring_constraints_land_on_the_right_edge()
    {
        var ringOrder = SiteContextV3Mapper.RingOrderedSetbacks(Ring, FrameShiftedByOne(), 3, 2, 1, null)!;
        var source = new RegulatoryEvidenceDto
        {
            Status = RegulatoryEvidenceStatuses.Reviewed, RuleSetVersion = "v",
            Constraints = Enumerable.Range(0, 4).Select(i => new ReviewedConstraintDto
            {
                RuleId = $"r{i}", Type = GenerationConstraintTypes.Setback,
                Source = new SourceProvenanceDto { SourceVersion = "v", SourceLocator = "l", Jurisdiction = "j" },
                ParcelEdgeIndex = i, DistanceM = 1,
                Applicability = new ConstraintApplicabilityDto { Status = "APPLICABLE", Basis = "b" },
                ReviewedBy = Guid.NewGuid(), ReviewReference = "y",
            }).ToArray(),
            Gaps = [],
        };
        var applied = GenerationService.ApplyResolvedSetbacks(source, ringOrder);
        Assert.Equal([1d, 2d, 1d, 3d], applied.Constraints.OrderBy(c => c.ParcelEdgeIndex).Select(c => c.DistanceM).ToArray());
    }

    public static TheoryData<string, double, int> PlotSizes() => new()
    {
        { "small 12x8 m", 0.4, 0 }, { "medium 30x20 m", 1.0, 1 }, { "large 90x60 m", 3.0, 2 }, { "irregular quad rotated frame", 1.0, 3 },
    };

    [Theory]
    [MemberData(nameof(PlotSizes))]
    public void Setbacks_land_on_the_matching_edge_for_small_medium_large_and_irregular_plots(string _, double scale, int frameShift)
    {
        CoordinatePointDto[] ring = [P(0, 0), P(30 * scale, 0), P(30 * scale, 20 * scale), P(0, 20 * scale), P(0, 0)];
        string[] byRingEdge = ["ROAD_FRONTAGE", "SIDE", "REAR", "SIDE"];
        var frame = Enumerable.Range(0, 4).Select(k =>
        {
            var i = (k + frameShift) % 4;
            return Edge(ring[i], ring[i + 1], byRingEdge[i]);
        }).ToArray();
        Assert.Equal([3d, 1d, 2d, 1d], SiteContextV3Mapper.RingOrderedSetbacks(ring, frame, 3, 2, 1, null));
    }
}
