using System.Reflection;
using System.Text.Json;
using BuildMind.Application.Features.Generation.Contracts;
using BuildMind.Application.Features.Planning;
using BuildMind.Infrastructure.CaptainIntegration.V3;

namespace BuildMind.Infrastructure.Tests.Integration;

public sealed class EnvelopeConstraintResolverTests
{
    [Fact]
    public void A_stored_run_outcome_gives_back_its_input_stamp_and_older_ones_give_none()
    {
        var stamp = EfPlanningInputStampStore.Read("""{"status":"SUCCESS","inputStamp":{"roles":"a","site":"b","rules":"c","preferences":"d"}}""");

        Assert.Equal(new PlanningInputStamp("a", "b", "c", "d"), stamp);
        Assert.Null(EfPlanningInputStampStore.Read("""{"status":"SUCCESS"}"""));
    }

    [Fact]
    public async Task Envelope_constraints_are_sent_without_the_null_lists_the_validator_refuses()
    {
        var resolved = await Resolve("AUTHORITY-1", new EnvelopeLimits([3, 1, 1, 1], 120));

        var sent = JsonSerializer.Serialize(resolved.Constraints, JsonSerializerOptions.Web);
        Assert.DoesNotContain("\"minRoomAreasM2\":null", sent, StringComparison.Ordinal);
        Assert.DoesNotContain("\"unresolvedCategories\":null", sent, StringComparison.Ordinal);
        Assert.Equal([3, 1, 1, 1], resolved.MappedEdgeSetbacksM);
    }

    [Fact]
    public async Task With_no_jurisdiction_and_no_limits_only_the_setbacks_are_checked()
    {
        var resolved = await Resolve(null, new EnvelopeLimits([3, 1, 1, 1], null));

        Assert.Null(resolved.Constraints);
        Assert.Equal([3, 1, 1, 1], resolved.MappedEdgeSetbacksM);
    }

    private static Task<ResolvedRegulatoryProfile> Resolve(string? jurisdiction, EnvelopeLimits limits)
    {
        var context = new V3GenerationContext(
            new SiteContextV3Dto(null, "MANUAL", ["FRONT", "SIDE", "REAR", "SIDE"], [], []),
            new RegulationContextV3Dto(jurisdiction, new DateOnly(2026, 1, 1), null, "RESIDENTIAL", null, null, []),
            new DesignInputsV3Dto(null, null, null));
        var compute = DispatchProxy.Create<IPlanningComputeClient, LimitsOnly>();
        ((LimitsOnly)(object)compute).Limits = limits;
        var land = new LandRevision(Guid.NewGuid(), Guid.NewGuid(), 1,
            new MetricLandDto { SchemaVersion = "x", CoordinateSystem = null!, Boundary = null! }, 400, 4, null, Guid.NewGuid(),
            DateTimeOffset.UnixEpoch);
        return new EnvelopeConstraintResolver(new NothingPublished(), new FixedContext(context), compute)
            .ResolveAsync(land.ProjectId, land, null, CancellationToken.None);
    }

    private sealed class NothingPublished : IApplicableRegulatoryConstraintResolver
    {
        public Task<ResolvedRegulatoryProfile> ResolveAsync(Guid projectId, LandRevision land, GenerationPolicy? policy,
            CancellationToken cancellationToken, int floorCount = 1) => Task.FromResult(new ResolvedRegulatoryProfile(null, null, null));
    }

    private sealed class FixedContext(V3GenerationContext context) : IV3GenerationContextProvider
    {
        public Task<V3GenerationContext?> GetAsync(GenerationInputDto input, CancellationToken cancellationToken) =>
            Task.FromResult<V3GenerationContext?>(context);
    }

    public class LimitsOnly : DispatchProxy
    {
        internal EnvelopeLimits? Limits { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IPlanningComputeClient.EnvelopeLimitsAsync)
                ? Task.FromResult(Limits)
                : throw new NotSupportedException(targetMethod?.Name);
    }
}
