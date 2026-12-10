using BuildMind.Application.Features.Generation.Contracts;
using System.Globalization;
using System.Text.Json;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.Planning;
using BuildMind.Infrastructure.Persistence;
using BuildMind.Infrastructure.Persistence.Records;
using BuildMind.Infrastructure.Persistence.Records.Planning;
using BuildMind.Infrastructure.Persistence.Repositories.Planning;
using BuildMind.Infrastructure.Persistence.Transactions;
using Microsoft.EntityFrameworkCore;

namespace BuildMind.Infrastructure.CaptainIntegration;

public sealed record LandEdgeDto(Guid EdgeId, double[] Start, double[] End, double LengthM, double GridBearingDeg, Guid? ParentEdgeId,
    string Role, string? RoleSource, string? EvidenceNote, DateTimeOffset? ReviewedAtUtc, string? SuggestedRole);

public sealed record LandEdgeListDto(Guid LandRevisionId, long RevisionNumber, string? GeometryDigest, IReadOnlyList<LandEdgeDto> Edges,
    int RoadFrontageEdges, int UnassignedEdges, bool ReviewComplete, string Notice);

public enum EdgeRoleWriteStatus { Written, NotFound, StaleLandRevision, EdgeNotFound, InvalidRole, Denied }

/// <summary>
/// Boundary roles (road frontage / side / rear) are recorded ONLY from an explicit customer review, bound to the exact
/// land revision and physical edge id (UUIDv5 of the edge's endpoints). Nothing is inferred: an edge without a review
/// stays UNASSIGNED. Across revisions the parent edge's reviewed role is offered as <c>suggestedRole</c> (lineage),
/// never applied. Writes run inside the protected planning transaction (project row lock, owner, authorization version)
/// and only against the CURRENT land revision.
/// <summary>North confirmed for a land revision; a null bearing means north is not established.</summary>
public sealed record LandOrientationDto(Guid LandRevisionId, double? NorthBearingDeg, string? Source, DateTimeOffset? ConfirmedAtUtc);

/// <summary>Boundary sides on which a survey shows a gate, as confirmed for a land revision. Evidence only, never legal access.</summary>
public sealed record LandGatesDto(Guid LandRevisionId, IReadOnlyList<Guid> EdgeIds);

/// </summary>
public sealed class LandEdgeRoleService
{
    public static readonly IReadOnlySet<string> Roles = new HashSet<string>(StringComparer.Ordinal) { "ROAD_FRONTAGE", "SIDE", "REAR" };
    private readonly BuildMindDbContext _context;
    private readonly TransactionRunner _transactions;
    private readonly TimeProvider _time;
    private readonly ICurrentUser? _currentUser;

    internal LandEdgeRoleService(BuildMindDbContext context, TransactionRunner transactions, TimeProvider time, ICurrentUser? currentUser = null)
    {
        _context = context;
        _transactions = transactions;
        _time = time;
        _currentUser = currentUser;
    }

    public async Task<LandEdgeListDto?> GetAsync(Guid projectId, CancellationToken token)
    {
        var lands = await _context.Set<LandRevisionRecord>().AsNoTracking().Where(l => l.ProjectId == projectId)
            .OrderByDescending(l => l.RevisionNumber).Take(2).ToListAsync(token).ConfigureAwait(false);
        if (lands.Count == 0 || lands[0].FrameJson is not { } frame) return null;
        var current = lands[0];
        var ids = lands.Select(l => l.Id).ToArray();
        var reviews = await _context.Set<LandEdgeRoleRecord>().AsNoTracking().Where(r => ids.Contains(r.LandRevisionId))
            .ToListAsync(token).ConfigureAwait(false);
        var mine = reviews.Where(r => r.LandRevisionId == current.Id).ToDictionary(r => r.EdgeId);
        var parent = lands.Count > 1 ? reviews.Where(r => r.LandRevisionId == lands[1].Id).ToDictionary(r => r.EdgeId) : [];
        var edges = Edges(frame).Select(e =>
        {
            var review = mine.GetValueOrDefault(e.EdgeId);
            var suggested = review is null
                ? (parent.GetValueOrDefault(e.EdgeId) ?? (e.ParentEdgeId is { } p ? parent.GetValueOrDefault(p) : null))?.Role
                : null;
            return e with
            {
                Role = review?.Role ?? "UNASSIGNED", RoleSource = review?.EvidenceSource, EvidenceNote = review?.EvidenceNote,
                ReviewedAtUtc = review?.ReviewedAtUtc, SuggestedRole = suggested,
            };
        }).ToList();
        var unassigned = edges.Count(e => e.Role == "UNASSIGNED");
        var frontage = edges.Count(e => e.Role == "ROAD_FRONTAGE");
        return new LandEdgeListDto(current.Id, current.RevisionNumber, current.GeometryDigest, edges, frontage, unassigned,
            unassigned == 0 && frontage >= 1,
            "Boundary roles are recorded only from your review; nothing is inferred. Roles are not a cadastral or legal determination.");
    }

    public async Task<EdgeRoleWriteStatus> SetAsync(Guid projectId, Guid actor, long authorizationVersion, Guid expectedLandRevisionId,
        Guid edgeId, string role, string? note, CancellationToken token)
    {
        if (role != "UNASSIGNED" && !Roles.Contains(role)) return EdgeRoleWriteStatus.InvalidRole;
        if (note is { Length: > 500 }) return EdgeRoleWriteStatus.InvalidRole;
        var outcome = EdgeRoleWriteStatus.Written;
        var status = await new ProtectedPlanningWriter(_context, _transactions).RunAsync(projectId, actor, authorizationVersion, async inner =>
        {
            var current = await _context.Set<LandRevisionRecord>().AsNoTracking().Where(l => l.ProjectId == projectId)
                .OrderByDescending(l => l.RevisionNumber).Select(l => new { l.Id, l.FrameJson }).FirstOrDefaultAsync(inner).ConfigureAwait(false);
            if (current?.FrameJson is null) { outcome = EdgeRoleWriteStatus.NotFound; return ProtectedWriteStatus.Conflict; }
            if (current.Id != expectedLandRevisionId) { outcome = EdgeRoleWriteStatus.StaleLandRevision; return ProtectedWriteStatus.Conflict; }
            if (!Edges(current.FrameJson).Any(e => e.EdgeId == edgeId)) { outcome = EdgeRoleWriteStatus.EdgeNotFound; return ProtectedWriteStatus.Conflict; }
            await _context.Set<LandEdgeRoleRecord>().Where(r => r.LandRevisionId == current.Id && r.EdgeId == edgeId)
                .ExecuteDeleteAsync(inner).ConfigureAwait(false);
            if (role != "UNASSIGNED")
            {
                _context.Add(new LandEdgeRoleRecord
                {
                    Id = Guid.NewGuid(), ProjectId = projectId, LandRevisionId = current.Id, EdgeId = edgeId, Role = role,
                    EvidenceSource = "CUSTOMER_DECLARED", EvidenceNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                    ReviewedBy = actor, ReviewedAtUtc = Micro(_time.GetUtcNow()),
                });
                await _context.SaveChangesAsync(inner).ConfigureAwait(false);
            }
            return ProtectedWriteStatus.Written;
        }, token, _currentUser?.TokenVersion).ConfigureAwait(false);
        return status switch
        {
            ProtectedWriteStatus.Written => EdgeRoleWriteStatus.Written,
            ProtectedWriteStatus.Denied => EdgeRoleWriteStatus.Denied,
            _ => outcome == EdgeRoleWriteStatus.Written ? EdgeRoleWriteStatus.StaleLandRevision : outcome,
        };
    }

    /// <summary>The one review row of a land revision that records north; no boundary edge has this id.</summary>
    public static readonly Guid OrientationRowId = new("6e6f7274-6800-4000-8000-000000000001");

    public static readonly IReadOnlySet<string> OrientationSources =
        new HashSet<string>(StringComparer.Ordinal) { "SURVEY_ARROW", "CUSTOMER_DECLARED" };

    private static string? Crs(string? frameJson)
    {
        if (frameJson is null) return null;
        using var document = JsonDocument.Parse(frameJson);
        return document.RootElement.TryGetProperty("frame", out var f) && f.TryGetProperty("crs", out var c)
            && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
    }

    /// <summary>North as confirmed for a revision (degrees clockwise from its +Y axis), or null when not established.</summary>
    internal static double? NorthOf(IEnumerable<LandEdgeRoleRecord> reviews) =>
        reviews.FirstOrDefault(r => r.EdgeId == OrientationRowId) is { } row
        && double.TryParse(row.EvidenceNote, NumberStyles.Float, CultureInfo.InvariantCulture, out var bearing) ? bearing : null;

    public async Task<LandOrientationDto?> GetOrientationAsync(Guid projectId, CancellationToken token)
    {
        var land = await _context.Set<LandRevisionRecord>().AsNoTracking().Where(l => l.ProjectId == projectId)
            .OrderByDescending(l => l.RevisionNumber).Select(l => new { l.Id, l.FrameJson }).FirstOrDefaultAsync(token).ConfigureAwait(false);
        if (land is null) return null;
        var rows = await _context.Set<LandEdgeRoleRecord>().AsNoTracking()
            .Where(r => r.LandRevisionId == land.Id && r.EdgeId == OrientationRowId).ToListAsync(token).ConfigureAwait(false);
        if (NorthOf(rows) is { } confirmed)
            return new LandOrientationDto(land.Id, confirmed, rows[0].EvidenceSource, rows[0].ReviewedAtUtc);
        // A map-projected boundary already has grid north, which generation uses; the customer may correct it.
        var grid = SiteContextV3Mapper.GridNorthBearing(Crs(land.FrameJson));
        return new LandOrientationDto(land.Id, grid, grid is null ? null : "MAP_GRID", null);
    }

    /// <summary>Confirms, corrects or clears (null) north for the current revision. The geometry is not changed.</summary>
    public async Task<EdgeRoleWriteStatus> SetOrientationAsync(Guid projectId, Guid actor, long authorizationVersion,
        Guid expectedLandRevisionId, double? northBearingDeg, string source, CancellationToken token)
    {
        if (northBearingDeg is { } given && (!double.IsFinite(given) || given < 0 || given >= 360)) return EdgeRoleWriteStatus.InvalidRole;
        if (!OrientationSources.Contains(source)) return EdgeRoleWriteStatus.InvalidRole;
        var outcome = EdgeRoleWriteStatus.Written;
        var status = await new ProtectedPlanningWriter(_context, _transactions).RunAsync(projectId, actor, authorizationVersion, async inner =>
        {
            var current = await _context.Set<LandRevisionRecord>().AsNoTracking().Where(l => l.ProjectId == projectId)
                .OrderByDescending(l => l.RevisionNumber).Select(l => new { l.Id }).FirstOrDefaultAsync(inner).ConfigureAwait(false);
            if (current is null) { outcome = EdgeRoleWriteStatus.NotFound; return ProtectedWriteStatus.Conflict; }
            if (current.Id != expectedLandRevisionId) { outcome = EdgeRoleWriteStatus.StaleLandRevision; return ProtectedWriteStatus.Conflict; }
            await _context.Set<LandEdgeRoleRecord>().Where(r => r.LandRevisionId == current.Id && r.EdgeId == OrientationRowId)
                .ExecuteDeleteAsync(inner).ConfigureAwait(false);
            if (northBearingDeg is { } bearing)
            {
                _context.Add(new LandEdgeRoleRecord
                {
                    Id = Guid.NewGuid(), ProjectId = projectId, LandRevisionId = current.Id, EdgeId = OrientationRowId, Role = "NORTH",
                    EvidenceSource = source, EvidenceNote = Math.Round(bearing, 3).ToString(CultureInfo.InvariantCulture),
                    ReviewedBy = actor, ReviewedAtUtc = Micro(_time.GetUtcNow()),
                });
                await _context.SaveChangesAsync(inner).ConfigureAwait(false);
            }
            return ProtectedWriteStatus.Written;
        }, token, _currentUser?.TokenVersion).ConfigureAwait(false);
        return status switch
        {
            ProtectedWriteStatus.Written => EdgeRoleWriteStatus.Written,
            ProtectedWriteStatus.Denied => EdgeRoleWriteStatus.Denied,
            _ => outcome == EdgeRoleWriteStatus.Written ? EdgeRoleWriteStatus.StaleLandRevision : outcome,
        };
    }

    /// <summary>The one review row of a land revision that lists the sides showing a survey gate (edge ids, comma separated).</summary>
    public static readonly Guid GatesRowId = new("6e6f7274-6800-4000-8000-000000000002");

    internal static IReadOnlyList<Guid> GateEdgeIdsOf(IEnumerable<LandEdgeRoleRecord> reviews) =>
        reviews.FirstOrDefault(r => r.EdgeId == GatesRowId)?.EvidenceNote is { Length: > 0 } note
            ? [.. note.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v => Guid.TryParse(v, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty)]
            : [];

    public async Task<LandGatesDto?> GetGatesAsync(Guid projectId, CancellationToken token)
    {
        var land = await _context.Set<LandRevisionRecord>().AsNoTracking().Where(l => l.ProjectId == projectId)
            .OrderByDescending(l => l.RevisionNumber).Select(l => new { l.Id }).FirstOrDefaultAsync(token).ConfigureAwait(false);
        if (land is null) return null;
        var rows = await _context.Set<LandEdgeRoleRecord>().AsNoTracking()
            .Where(r => r.LandRevisionId == land.Id && r.EdgeId == GatesRowId).ToListAsync(token).ConfigureAwait(false);
        return new LandGatesDto(land.Id, GateEdgeIdsOf(rows));
    }

    /// <summary>Replaces the gate sides of the current revision. Every id must be a side of that revision; the geometry is not changed.</summary>
    public async Task<EdgeRoleWriteStatus> SetGatesAsync(Guid projectId, Guid actor, long authorizationVersion,
        Guid expectedLandRevisionId, IReadOnlyList<Guid> edgeIds, CancellationToken token)
    {
        if (edgeIds.Count > 128) return EdgeRoleWriteStatus.InvalidRole;
        var outcome = EdgeRoleWriteStatus.Written;
        var status = await new ProtectedPlanningWriter(_context, _transactions).RunAsync(projectId, actor, authorizationVersion, async inner =>
        {
            var current = await _context.Set<LandRevisionRecord>().AsNoTracking().Where(l => l.ProjectId == projectId)
                .OrderByDescending(l => l.RevisionNumber).Select(l => new { l.Id, l.FrameJson }).FirstOrDefaultAsync(inner).ConfigureAwait(false);
            if (current is null) { outcome = EdgeRoleWriteStatus.NotFound; return ProtectedWriteStatus.Conflict; }
            if (current.Id != expectedLandRevisionId) { outcome = EdgeRoleWriteStatus.StaleLandRevision; return ProtectedWriteStatus.Conflict; }
            var known = current.FrameJson is null ? [] : SiteContextV3Mapper.ReadFrame(current.FrameJson, new Dictionary<Guid, string>()).Edges.Select(e => e.EdgeId).ToHashSet();
            if (edgeIds.Any(id => !known.Contains(id))) { outcome = EdgeRoleWriteStatus.EdgeNotFound; return ProtectedWriteStatus.Conflict; }
            await _context.Set<LandEdgeRoleRecord>().Where(r => r.LandRevisionId == current.Id && r.EdgeId == GatesRowId)
                .ExecuteDeleteAsync(inner).ConfigureAwait(false);
            if (edgeIds.Count > 0)
            {
                _context.Add(new LandEdgeRoleRecord
                {
                    Id = Guid.NewGuid(), ProjectId = projectId, LandRevisionId = current.Id, EdgeId = GatesRowId, Role = "GATES",
                    EvidenceSource = "SURVEY_EVIDENCE", EvidenceNote = string.Join(',', edgeIds.Distinct()),
                    ReviewedBy = actor, ReviewedAtUtc = Micro(_time.GetUtcNow()),
                });
                await _context.SaveChangesAsync(inner).ConfigureAwait(false);
            }
            return ProtectedWriteStatus.Written;
        }, token, _currentUser?.TokenVersion).ConfigureAwait(false);
        return status switch
        {
            ProtectedWriteStatus.Written => EdgeRoleWriteStatus.Written,
            ProtectedWriteStatus.Denied => EdgeRoleWriteStatus.Denied,
            _ => outcome == EdgeRoleWriteStatus.Written ? EdgeRoleWriteStatus.StaleLandRevision : outcome,
        };
    }

    private static DateTimeOffset Micro(DateTimeOffset value) => value.AddTicks(-(value.Ticks % 10));

    private static IEnumerable<LandEdgeDto> Edges(string frameJson)
    {
        using var document = JsonDocument.Parse(frameJson);
        if (!document.RootElement.TryGetProperty("edges", out var edges) || edges.ValueKind != JsonValueKind.Array) yield break;
        foreach (var e in edges.EnumerateArray())
        {
            static double[] P(JsonElement v) => v.EnumerateArray().Select(x => x.GetDouble()).ToArray();
            yield return new LandEdgeDto(e.GetProperty("edgeId").GetGuid(), P(e.GetProperty("start")), P(e.GetProperty("end")),
                e.GetProperty("lengthM").GetDouble(), e.GetProperty("gridBearingDeg").GetDouble(),
                e.TryGetProperty("parentEdgeId", out var parent) && parent.ValueKind == JsonValueKind.String ? parent.GetGuid() : null,
                "UNASSIGNED", null, null, null, null);
        }
    }
}
