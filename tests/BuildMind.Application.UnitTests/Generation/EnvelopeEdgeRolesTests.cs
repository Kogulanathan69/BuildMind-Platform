using System.Globalization;
using System.Text;
using BuildMind.Application.Features.Generation.Contracts;

namespace BuildMind.Application.UnitTests.Generation;

/// <summary>
/// The envelope request must give the Python envelope one role per edge of the ring it indexes by (<c>land.boundary.exterior</c>).
/// The saved frame lists its edges in its own order, which is not necessarily the ring order, so roles are matched by geometry.
/// </summary>
public sealed class EnvelopeEdgeRolesTests
{
    private sealed record Geo((double X, double Y)[] Ring, string[] RolesByRingEdge);

    private static string C(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static string LandJson((double X, double Y)[] ring)
    {
        var closed = ring.Append(ring[0]);
        return "{\"boundary\":{\"exterior\":[" + string.Join(",", closed.Select(p => $"{{\"x\":{C(p.X)},\"y\":{C(p.Y)}}}")) + "]}}";
    }

    private static string FrameJson(IEnumerable<(Guid Id, (double X, double Y) A, (double X, double Y) B)> edges) =>
        "{\"frame\":{\"crs\":\"EPSG:5235\"},\"edges\":[" + string.Join(",", edges.Select(e =>
            $"{{\"edgeId\":\"{e.Id}\",\"start\":[{C(e.A.X)},{C(e.A.Y)}],\"end\":[{C(e.B.X)},{C(e.B.Y)}],\"lengthM\":1,\"gridBearingDeg\":0}}")) + "]}";

    /// <summary>The frame edges of a ring, rotated by <paramref name="frameShift"/> positions, with reviewed roles by geometry.</summary>
    private static (string Frame, Dictionary<Guid, string> Reviewed) FrameOf((double X, double Y)[] canonical, string[] reviewedRoles, int frameShift,
        bool reverseEdgeDirection = false)
    {
        var n = canonical.Length;
        var edges = new List<(Guid, (double, double), (double, double))>();
        var reviewed = new Dictionary<Guid, string>();
        for (var k = 0; k < n; k++)
        {
            var i = (k + frameShift) % n;
            var a = canonical[i];
            var b = canonical[(i + 1) % n];
            var id = Guid.NewGuid();
            edges.Add(reverseEdgeDirection ? (id, b, a) : (id, a, b));
            if (reviewedRoles[i] != "") reviewed[id] = reviewedRoles[i];
        }
        return (FrameJson(edges), reviewed);
    }

    private static string Wire(string role) => role == "ROAD_FRONTAGE" ? "FRONT" : role;

    // ------------------------------------------------------------------ the defect observed on the live irregular lot
    private static readonly (double X, double Y)[] Irregular =
        [(6.5768, 30.5632), (0, 7.9437), (27.3537, 0), (36.0593, 22.4344)];

    [Fact]
    public void Irregular_lot_whose_frame_starts_one_edge_after_the_ring_keeps_every_role_on_its_own_edge()
    {
        // Ring edge i runs Irregular[i] -> Irregular[i+1]. The frame lists REAR, SIDE, ROAD_FRONTAGE, SIDE for the edges that start at
        // vertices 1, 2, 3, 0, i.e. frame position k describes ring edge (k + 1) mod 4 (as stored for project 017816a1).
        string[] byRingEdge = ["SIDE", "REAR", "SIDE", "ROAD_FRONTAGE"];
        var (frame, reviewed) = FrameOf(Irregular, byRingEdge, frameShift: 1);
        var roles = SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(Irregular), frame, reviewed);
        Assert.Equal(["SIDE", "REAR", "SIDE", "FRONT"], roles);
    }

    [Fact]
    public void Rectangle_with_matching_order_is_unchanged()
    {
        (double, double)[] rect = [(0, 0), (30, 0), (30, 20), (0, 20)];
        string[] byRingEdge = ["ROAD_FRONTAGE", "SIDE", "REAR", "SIDE"];
        var (frame, reviewed) = FrameOf(rect, byRingEdge, frameShift: 0);
        Assert.Equal(["FRONT", "SIDE", "REAR", "SIDE"], SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(rect), frame, reviewed));
    }

    public static TheoryData<string> Shapes() => new() { "rectangle", "rotated-rectangle", "irregular-quad", "concave-L", "pentagon" };

    private static Geo ShapeOf(string name) => name switch
    {
        "rectangle" => new([(0, 0), (30, 0), (30, 20), (0, 20)], ["ROAD_FRONTAGE", "SIDE", "REAR", "SIDE"]),
        "rotated-rectangle" => new([(10, 0), (31.2132034, 21.2132034), (17.0710678, 35.3553391), (-4.1421356, 14.1421356)],
            ["ROAD_FRONTAGE", "SIDE", "REAR", "SIDE"]),
        "irregular-quad" => new(Irregular, ["SIDE", "REAR", "SIDE", "ROAD_FRONTAGE"]),
        "concave-L" => new([(0, 0), (30, 0), (30, 10), (12, 10), (12, 25), (0, 25)],
            ["ROAD_FRONTAGE", "SIDE", "REAR", "SIDE", "REAR", "SIDE"]),
        _ => new([(0, 0), (20, 0), (26, 12), (10, 22), (-4, 10)], ["ROAD_FRONTAGE", "SIDE", "REAR", "REAR", "SIDE"]),
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Every_start_vertex_and_winding_of_the_ring_and_every_frame_order_maps_roles_by_geometry(string shape)
    {
        var geo = ShapeOf(shape);
        var n = geo.Ring.Length;
        for (var winding = 0; winding < 2; winding++)
            for (var start = 0; start < n; start++)
                for (var frameShift = 0; frameShift < n; frameShift++)
                    foreach (var reversed in new[] { false, true })
                    {
                        // The ring the project stores: rotated to a different first vertex and optionally traversed the other way.
                        var order = Enumerable.Range(0, n).Select(k => (start + k) % n).ToArray();
                        if (winding == 1) order = order.Reverse().ToArray();
                        var ring = order.Select(i => geo.Ring[i]).ToArray();
                        var (frame, reviewed) = FrameOf(geo.Ring, geo.RolesByRingEdge, frameShift, reversed);

                        var roles = SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(ring), frame, reviewed);

                        Assert.Equal(n, roles.Count);
                        for (var j = 0; j < n; j++)
                        {
                            var a = ring[j];
                            var b = ring[(j + 1) % n];
                            // the canonical edge with these two endpoints, in either direction
                            var canon = Enumerable.Range(0, n).Single(i =>
                                (geo.Ring[i] == a && geo.Ring[(i + 1) % n] == b) || (geo.Ring[i] == b && geo.Ring[(i + 1) % n] == a));
                            Assert.True(Wire(geo.RolesByRingEdge[canon]) == roles[j],
                                $"{shape} start={start} winding={winding} frameShift={frameShift} reversed={reversed} edge={j}: expected {Wire(geo.RolesByRingEdge[canon])} got {roles[j]}");
                        }
                    }
    }

    // ------------------------------------------------------------------ missing, ambiguous and unmatched roles are never invented
    [Fact]
    public void An_edge_without_a_customer_review_is_unknown_not_assigned()
    {
        (double, double)[] rect = [(0, 0), (30, 0), (30, 20), (0, 20)];
        string[] byRingEdge = ["ROAD_FRONTAGE", "", "REAR", "SIDE"];
        var (frame, reviewed) = FrameOf(rect, byRingEdge, frameShift: 2);
        Assert.Equal(["FRONT", "UNKNOWN", "REAR", "SIDE"], SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(rect), frame, reviewed));
    }

    [Fact]
    public void An_explicitly_unassigned_edge_is_unknown()
    {
        (double, double)[] rect = [(0, 0), (30, 0), (30, 20), (0, 20)];
        string[] byRingEdge = ["ROAD_FRONTAGE", "UNASSIGNED", "REAR", "SIDE"];
        var (frame, reviewed) = FrameOf(rect, byRingEdge, frameShift: 1);
        Assert.Equal(["FRONT", "UNKNOWN", "REAR", "SIDE"], SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(rect), frame, reviewed));
    }

    [Fact]
    public void A_ring_edge_with_no_frame_edge_at_its_coordinates_is_unknown()
    {
        (double, double)[] rect = [(0, 0), (30, 0), (30, 20), (0, 20)];
        string[] byRingEdge = ["ROAD_FRONTAGE", "SIDE", "REAR", "SIDE"];
        var (frame, reviewed) = FrameOf(rect, byRingEdge, frameShift: 0);
        // the land ring was edited afterwards: one vertex moved by 1 mm, so two ring edges no longer match any frame edge
        (double, double)[] edited = [(0, 0), (30, 0), (30.001, 20), (0, 20)];
        Assert.Equal(["FRONT", "UNKNOWN", "UNKNOWN", "SIDE"], SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(edited), frame, reviewed));
    }

    [Fact]
    public void Coordinates_within_the_matching_tolerance_still_match()
    {
        (double, double)[] rect = [(0, 0), (30, 0), (30, 20), (0, 20)];
        string[] byRingEdge = ["ROAD_FRONTAGE", "SIDE", "REAR", "SIDE"];
        var (frame, reviewed) = FrameOf(rect, byRingEdge, frameShift: 3);
        (double, double)[] jitter = [(1e-9, 0), (30, -1e-9), (30 + 1e-9, 20), (0, 20 - 1e-9)];
        Assert.Equal(["FRONT", "SIDE", "REAR", "SIDE"], SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(jitter), frame, reviewed));
    }

    [Fact]
    public void Two_reviewed_edges_on_the_same_coordinates_with_different_roles_are_ambiguous_and_unknown()
    {
        (double, double)[] rect = [(0, 0), (30, 0), (30, 20), (0, 20)];
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        var others = new[] { (Guid.NewGuid(), (30.0, 0.0), (30.0, 20.0)), (Guid.NewGuid(), (30.0, 20.0), (0.0, 20.0)), (Guid.NewGuid(), (0.0, 20.0), (0.0, 0.0)) };
        var frame = FrameJson([(one, (0, 0), (30, 0)), (two, (30, 0), (0, 0)), .. others]);
        var reviewed = new Dictionary<Guid, string> { [one] = "ROAD_FRONTAGE", [two] = "REAR" };
        foreach (var o in others) reviewed[o.Item1] = "SIDE";
        Assert.Equal(["UNKNOWN", "SIDE", "SIDE", "SIDE"], SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(rect), frame, reviewed));
    }

    [Fact]
    public void Duplicate_frame_edges_that_agree_on_the_role_are_not_ambiguous()
    {
        (double, double)[] rect = [(0, 0), (30, 0), (30, 20), (0, 20)];
        var one = Guid.NewGuid();
        var two = Guid.NewGuid();
        var others = new[] { (Guid.NewGuid(), (30.0, 0.0), (30.0, 20.0)), (Guid.NewGuid(), (30.0, 20.0), (0.0, 20.0)), (Guid.NewGuid(), (0.0, 20.0), (0.0, 0.0)) };
        var frame = FrameJson([(one, (0, 0), (30, 0)), (two, (0, 0), (30, 0)), .. others]);
        var reviewed = new Dictionary<Guid, string> { [one] = "ROAD_FRONTAGE", [two] = "ROAD_FRONTAGE" };
        foreach (var o in others) reviewed[o.Item1] = "SIDE";
        Assert.Equal(["FRONT", "SIDE", "SIDE", "SIDE"], SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(rect), frame, reviewed));
    }

    [Fact]
    public void Without_a_frame_there_are_no_roles()
    {
        (double, double)[] rect = [(0, 0), (30, 0), (30, 20), (0, 20)];
        Assert.Empty(SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(rect), null, new Dictionary<Guid, string>()));
        Assert.Empty(SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(rect), "{\"frame\":{}}", new Dictionary<Guid, string>()));
    }

    [Fact]
    public void Generation_and_envelope_paths_agree_for_the_same_land()
    {
        var geo = ShapeOf("irregular-quad");
        var (frame, reviewed) = FrameOf(geo.Ring, geo.RolesByRingEdge, frameShift: 1);
        var envelope = SiteContextV3Mapper.EnvelopeEdgeRoles(LandJson(geo.Ring), frame, reviewed);
        var read = SiteContextV3Mapper.ReadFrame(frame, reviewed);
        var ring = geo.Ring.Select(p => new BuildMind.Application.Features.PlanEditor.Contracts.CoordinatePointDto { X = p.X, Y = p.Y }).ToArray();
        Assert.Equal("EPSG:5235", read.Crs);
        Assert.Equal(SiteContextV3Mapper.EdgeRoles(ring, read.Edges), envelope);
        _ = new StringBuilder();
    }
}
