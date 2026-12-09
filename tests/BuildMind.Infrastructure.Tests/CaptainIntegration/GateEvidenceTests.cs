using System;
using System.Linq;
using BuildMind.Infrastructure.CaptainIntegration;
using BuildMind.Infrastructure.Persistence.Records.Planning;
using Xunit;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

public sealed class GateEvidenceTests
{
    private static LandEdgeRoleRecord Row(Guid edge, string role, string? note) => new()
    {
        Id = Guid.NewGuid(), ProjectId = Guid.NewGuid(), LandRevisionId = Guid.NewGuid(), EdgeId = edge, Role = role,
        EvidenceSource = "SURVEY_EVIDENCE", EvidenceNote = note, ReviewedBy = Guid.NewGuid(), ReviewedAtUtc = DateTimeOffset.UnixEpoch,
    };

    [Fact]
    public void GateSidesAreReadFromTheOneGatesRowOnly()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var rows = new[]
        {
            Row(Guid.NewGuid(), "ROAD_FRONTAGE", a.ToString()), // an ordinary role row is never read as gates
            Row(LandEdgeRoleService.GatesRowId, "GATES", $"{a},{b},not-a-guid,"),
        };
        Assert.Equal(new[] { a, b }, LandEdgeRoleService.GateEdgeIdsOf(rows).ToArray());
    }

    [Fact]
    public void NoGatesRowMeansNoGateEvidence()
    {
        Assert.Empty(LandEdgeRoleService.GateEdgeIdsOf([Row(Guid.NewGuid(), "SIDE", null)]));
    }

    [Fact]
    public void TheGatesRowIsNotABoundaryEdgeAndDiffersFromTheOrientationRow()
    {
        Assert.NotEqual(LandEdgeRoleService.OrientationRowId, LandEdgeRoleService.GatesRowId);
    }
}
