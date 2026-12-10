using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.Planning;

namespace BuildMind.Application.UnitTests.Generation;

public sealed class SiteContextV3MapperTests
{
    private static CoordinatePointDto P(double x, double y) => new() { X = x, Y = y };

    private static LandEdge Edge(double x0, double y0, double x1, double y1, string role) =>
        new(Guid.NewGuid(), [x0, y0], [x1, y1], Math.Sqrt(((x1 - x0) * (x1 - x0)) + ((y1 - y0) * (y1 - y0))), 0, role, null);

    private static readonly CoordinatePointDto[] Rect = [P(0, 0), P(20, 0), P(20, 30), P(0, 30), P(0, 0)];

    [Fact]
    public void Maps_reviewed_roles_by_coordinates_in_ring_order()
    {
        // Reviewed edges arrive in a different (canonical) order and one is reversed.
        var edges = new[]
        {
            Edge(20, 30, 0, 30, "REAR"),
            Edge(0, 0, 20, 0, "ROAD_FRONTAGE"),
            Edge(20, 30, 20, 0, "SIDE"),
            Edge(0, 30, 0, 0, "SIDE"),
        };
        Assert.Equal(["FRONT", "SIDE", "REAR", "SIDE"], SiteContextV3Mapper.EdgeRoles(Rect, edges));
    }

    [Fact]
    public void Unreviewed_or_missing_edges_are_unknown_never_inferred()
    {
        var edges = new[] { Edge(0, 0, 20, 0, "ROAD_FRONTAGE"), Edge(20, 0, 20, 30, "UNASSIGNED") };
        Assert.Equal(["FRONT", "UNKNOWN", "UNKNOWN", "UNKNOWN"], SiteContextV3Mapper.EdgeRoles(Rect, edges));
    }

    [Fact]
    public void Grid_north_only_with_a_crs_frame()
    {
        Assert.Equal(0.0, SiteContextV3Mapper.GridNorthBearing("EPSG:5235"));
        Assert.Null(SiteContextV3Mapper.GridNorthBearing(null));
    }
}
