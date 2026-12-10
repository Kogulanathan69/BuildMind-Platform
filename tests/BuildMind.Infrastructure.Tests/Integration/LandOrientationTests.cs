using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Persistence.Records.Planning;

namespace BuildMind.Infrastructure.Tests.Integration;

public sealed class LandOrientationTests
{
    [Fact]
    public void North_comes_only_from_the_orientation_row()
    {
        var edge = Row(Guid.NewGuid(), "SIDE", "12.5");

        Assert.Null(LandEdgeRoleService.NorthOf([edge]));
        Assert.Equal(237.25, LandEdgeRoleService.NorthOf([edge, Row(LandEdgeRoleService.OrientationRowId, "NORTH", "237.25")]));
    }

    private static LandEdgeRoleRecord Row(Guid edge, string role, string note) =>
        new() { EdgeId = edge, Role = role, EvidenceSource = "CUSTOMER_DECLARED", EvidenceNote = note };

    [Xunit.Theory]
    [Xunit.InlineData(null)]
    [Xunit.InlineData("LOCAL")]
    [Xunit.InlineData("local")]
    public void A_boundary_measured_on_its_own_grid_has_no_north(string? crs) =>
        Xunit.Assert.Null(BuildMind.Application.Features.Generation.Contracts.SiteContextV3Mapper.GridNorthBearing(crs));

    [Xunit.Fact]
    public void A_projected_map_frame_keeps_its_grid_north() =>
        Xunit.Assert.Equal(0.0, BuildMind.Application.Features.Generation.Contracts.SiteContextV3Mapper.GridNorthBearing("EPSG:5235"));
}
