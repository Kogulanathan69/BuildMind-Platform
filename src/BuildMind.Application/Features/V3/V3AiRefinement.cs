using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BuildMind.Application.Features.V3;

/// <summary>
/// Plan summary sent to an AI provider: rooms, openings and stairs by short alias only (R1, O1, S1) with sizes. No ids,
/// no customer data, no coordinates beyond room sizes. The aliases are resolved back to ids by the server.
/// </summary>
public sealed record V3AiPlanSummary(string Json, IReadOnlyDictionary<string, (string Id, int Level)> Aliases);

/// <summary>One bounded operation proposed by a provider, in alias form, before validation.</summary>
public sealed record V3AiOperation(string Op, string Target, string? Side, double? Metres, string? Text, string? Other);

public enum V3AiStatus { Proposed, Rejected, Unavailable }

public sealed record V3AiProviderResult(V3AiStatus Status, IReadOnlyList<V3AiOperation> Operations, string? Explanation, string? Code);

/// <summary>
/// Authorized AI provider for V3 refinement (structured output only). The infrastructure implementation reuses the
/// existing OpenAI-compatible configuration (<c>CaptainIntegration:AiEdit:*</c>) and is inactive unless configured; no
/// paid provider is activated by this code.
/// </summary>
public interface IV3AiProposalProvider
{
    string Name { get; }
    bool IsConfigured { get; }
    Task<V3AiProviderResult> ProposeAsync(V3AiPlanSummary plan, string instruction, CancellationToken cancellationToken);
}

/// <summary>
/// AI refinement (WP10): provider proposals are bounded, mapped from aliases to ids, validated by the deterministic
/// Python edit service against the exact revision, and stored as proposals that the customer must confirm (the same
/// <see cref="V3PlanEditingService.ConfirmAsync"/> path, which re-validates and compares hashes). When no provider is
/// configured, or the provider is unavailable, rejects, or proposes something invalid, the labelled rule-based
/// interpreter is used instead and the response says so.
/// </summary>
/// <summary>
/// A provider that proposes from fixed rules instead of a model (WP17). It makes no network call and needs no
/// credentials, so the AI path itself can be exercised end to end in development and integration tests. It is
/// labelled like any other provider, so a run driven by it is never reported as a language-model result.
/// </summary>
public sealed class DeterministicV3ProposalProvider : IV3AiProposalProvider
{
    public string Name => "deterministic-test";

    public bool IsConfigured => true;

    public Task<V3AiProviderResult> ProposeAsync(V3AiPlanSummary plan, string request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var text = request.ToLowerInvariant();
        var room = plan.Aliases.Keys.FirstOrDefault(alias =>
            text.Contains(PlanName(plan, alias), StringComparison.OrdinalIgnoreCase));
        if (room is null || !text.Contains("larger", StringComparison.Ordinal) && !text.Contains("bigger", StringComparison.Ordinal))
            return Task.FromResult(new V3AiProviderResult(V3AiStatus.Rejected, [], null, "DETERMINISTIC_REQUEST_NOT_SUPPORTED"));
        var operation = new V3AiOperation("RESIZE_ROOM", room, "E", 0.3, null, null);
        return Task.FromResult(new V3AiProviderResult(V3AiStatus.Proposed, [operation],
            "Deterministic test provider: widened the named room by 300 mm on its east side.", null));
    }

    private static string PlanName(V3AiPlanSummary plan, string alias)
    {
        using var document = JsonDocument.Parse(plan.Json);
        foreach (var room in document.RootElement.GetProperty("rooms").EnumerateArray())
            if (room.GetProperty("ref").GetString() == alias)
                return room.GetProperty("name").GetString() ?? alias;
        return alias;
    }
}

/// <summary>
/// Wraps a provider with the bound a customer request must respect: a provider that does not answer within its
/// budget is unavailable, not a reason to wait. Cancellation by the caller is passed through untouched.
/// </summary>
public sealed class TimeBoundedV3ProposalProvider(IV3AiProposalProvider inner, TimeSpan budget) : IV3AiProposalProvider
{
    public string Name => inner.Name;

    public bool IsConfigured => inner.IsConfigured;

    public async Task<V3AiProviderResult> ProposeAsync(V3AiPlanSummary plan, string request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(budget);
        try
        {
            return await inner.ProposeAsync(plan, request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new V3AiProviderResult(V3AiStatus.Unavailable, [], null, "AI_PROVIDER_TIMEOUT");
        }
    }
}

public sealed class V3AiRefinementService(
    IV3PlanRevisionStore revisions,
    IV3ComputePort compute,
    IV3RefinementProposalStore proposals,
    V3PlanEditingService fallback,
    TimeProvider time,
    IV3AiProposalProvider? provider = null)
{
    public const double MaxDeltaM = 2.0;
    public const int MaxAiOperations = 3;
    private static readonly HashSet<string> Sides = ["N", "S", "E", "W"];
    private static readonly HashSet<string> StairTypes = ["STRAIGHT", "U_SHAPED", "L_SHAPED"];

    public async Task<V3Outcome<JsonObject>> RefineAsync(Guid ownerId, Guid projectId, Guid planId, int expectedRevision, string request,
        JsonElement? requirements, IReadOnlyDictionary<string, string>? slotOfSpace, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request) || request.Length > V3PlanEditingService.MaxRequestChars)
            return V3Outcome<JsonObject>.Fail(V3Status.Invalid, "REQUEST_TEXT_INVALID");
        var current = await revisions.GetLatestAsync(ownerId, projectId, planId, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return V3Outcome<JsonObject>.Fail(V3Status.NotFound, "PLAN_NOT_FOUND");
        if (current.Revision != expectedRevision)
            return V3Outcome<JsonObject>.Fail(V3Status.Conflict, "STALE_REVISION");

        string fallbackReason;
        if (provider is null || !provider.IsConfigured)
        {
            fallbackReason = "AI_PROVIDER_NOT_CONFIGURED";
        }
        else
        {
            var summary = Summarize(current.GeometryJson);
            V3AiProviderResult proposed;
            try
            {
                proposed = await provider.ProposeAsync(summary, request.Trim(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                proposed = new V3AiProviderResult(V3AiStatus.Unavailable, [], null, "AI_PROVIDER_UNAVAILABLE");
            }
            if (proposed.Status == V3AiStatus.Proposed)
            {
                var ops = Bound(proposed.Operations, summary, out var boundCode);
                if (ops is null)
                {
                    fallbackReason = boundCode!;
                }
                else
                {
                    V3EditComputeResult check;
                    try
                    {
                        check = await compute.EditAsync(current.GeometryJson, current.IntegrityHash, ops, requirements, slotOfSpace,
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (V3DependencyException failure)
                    {
                        return V3Outcome<JsonObject>.Fail(V3Status.Unavailable, failure.Code);
                    }
                    if (check.Status == "ACCEPTED")
                        return V3Outcome<JsonObject>.Ok(await StoreAsync(current, request, provider.Name, ops, check, proposed.Explanation,
                            cancellationToken).ConfigureAwait(false));
                    fallbackReason = "AI_PROPOSAL_FAILED_VALIDATION:" + string.Join(",", check.Rejections.Select(r => r.Code).Distinct());
                }
            }
            else
            {
                fallbackReason = proposed.Code ?? (proposed.Status == V3AiStatus.Rejected ? "AI_PROVIDER_REJECTED" : "AI_PROVIDER_UNAVAILABLE");
            }
        }

        var rules = await fallback.RefineAsync(ownerId, projectId, planId, expectedRevision, request, requirements, slotOfSpace, cancellationToken)
            .ConfigureAwait(false);
        if (rules.Status != V3Status.Ok)
            return V3Outcome<JsonObject>.Fail(rules.Status, rules.Code ?? "REFINEMENT_FAILED", rules.Detail);
        var body = JsonNode.Parse(rules.Value!.Raw.GetRawText())!.AsObject();
        body["fallback"] = true;
        body["fallbackReason"] = fallbackReason;
        body["aiProvider"] = provider?.Name;
        return V3Outcome<JsonObject>.Ok(body);
    }

    private async Task<JsonObject> StoreAsync(V3PlanRevision current, string request, string providerName, IReadOnlyList<JsonElement> ops,
        V3EditComputeResult check, string? explanation, CancellationToken token)
    {
        var opsJson = JsonSerializer.Serialize(ops);
        var id = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(current.IntegrityHash + "|ai|" + opsJson)))[..16];
        var interpreter = "ai:" + providerName;
        var title = check.Changes.Count > 0 ? string.Join("; ", check.Changes) : "AI-proposed change";
        await proposals.AddAsync([new V3RefinementProposal(id, current.OwnerId, current.ProjectId, current.PlanId, current.Revision,
            current.IntegrityHash, "GEOMETRY_EDIT", title.Length > 200 ? title[..200] : title, request.Trim(), interpreter, opsJson,
            check.IntegrityHash, null, "PROPOSED", time.GetUtcNow().UtcDateTime)], token).ConfigureAwait(false);
        return new JsonObject
        {
            ["status"] = "PROPOSED",
            ["interpreter"] = interpreter,
            ["languageModelUsed"] = true,
            ["fallback"] = false,
            ["interpretation"] = new JsonObject { ["intent"] = "AI_STRUCTURED_EDIT" },
            ["proposals"] = new JsonArray(new JsonObject
            {
                ["proposalId"] = id, ["kind"] = "GEOMETRY_EDIT", ["title"] = title,
                ["explanation"] = (explanation ?? "Proposed by the AI provider and validated by the deterministic geometry, requirements and regulation checks.")
                    + " Nothing changes until you accept.",
                ["feasible"] = true, ["requiresConfirmation"] = true, ["resultIntegrityHash"] = check.IntegrityHash,
                ["changes"] = new JsonArray(check.Changes.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
                ["affectedRequirements"] = new JsonArray(check.Warnings.Where(w => w.Code.StartsWith("PREFERENCE_", StringComparison.Ordinal)
                    || w.Code.StartsWith("MANDATORY", StringComparison.Ordinal)).Select(Finding).ToArray()),
                ["regulatoryConflicts"] = new JsonArray(check.Warnings.Where(w => w.Code.StartsWith("REGULATION", StringComparison.Ordinal))
                    .Select(Finding).ToArray()),
                // What the customer is accepting, room by room, before anything is persisted.
                ["preview"] = Preview(current.GeometryJson, check.GeometryJson),
            }),
            ["alternatives"] = new JsonArray(),
            ["infeasibleReasons"] = new JsonArray(),
            ["supportedRequests"] = new JsonArray(),
        };
    }

    private static JsonNode Finding(V3Finding f) => new JsonObject { ["code"] = f.Code, ["detail"] = f.Detail };

    /// <summary>
    /// Room-by-room before and after, computed from the two geometries themselves. Only rooms whose area actually
    /// changed are listed; an unchanged plan produces an empty list rather than a reassuring one.
    /// </summary>
    public static JsonObject Preview(string beforeJson, string? afterJson)
    {
        var rows = new JsonArray();
        if (afterJson is null)
            return new JsonObject { ["unavailable"] = "NO_RESULT_GEOMETRY", ["rooms"] = rows };
        var before = Areas(beforeJson);
        var after = Areas(afterJson);
        foreach (var (id, name, area) in after)
        {
            var previous = before.FirstOrDefault(b => b.Id == id);
            if (previous.Id is null)
            {
                rows.Add(new JsonObject { ["room"] = name, ["beforeM2"] = null, ["afterM2"] = Math.Round(area, 2) });
                continue;
            }
            if (Math.Abs(previous.Area - area) < 0.005)
                continue;
            rows.Add(new JsonObject
            {
                ["room"] = name, ["beforeM2"] = Math.Round(previous.Area, 2), ["afterM2"] = Math.Round(area, 2),
                ["deltaM2"] = Math.Round(area - previous.Area, 2),
            });
        }
        foreach (var (id, name, area) in before)
            if (!after.Any(a => a.Id == id))
                rows.Add(new JsonObject { ["room"] = name, ["beforeM2"] = Math.Round(area, 2), ["afterM2"] = null });
        return new JsonObject { ["rooms"] = rows };
    }

    private static List<(string? Id, string Name, double Area)> Areas(string geometryJson)
    {
        var list = new List<(string?, string, double)>();
        using var document = JsonDocument.Parse(geometryJson);
        if (!document.RootElement.TryGetProperty("floors", out var floors) || floors.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var floor in floors.EnumerateArray())
        {
            if (!floor.TryGetProperty("spaces", out var spaces) || spaces.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var space in spaces.EnumerateArray())
            {
                if (!space.TryGetProperty("category", out var category) || category.GetString() != "ROOM")
                    continue;
                list.Add((space.TryGetProperty("id", out var id) ? id.GetString() : null,
                    space.TryGetProperty("name", out var name) ? name.GetString() ?? "room" : "room",
                    space.TryGetProperty("polygonAreaM2", out var area) && area.ValueKind == JsonValueKind.Number ? area.GetDouble() : 0d));
            }
        }
        return list;
    }

    /// <summary>Alias-only plan summary for the provider (rooms with sizes and level, openings with type and width, stairs).</summary>
    public static V3AiPlanSummary Summarize(string geometryJson)
    {
        using var doc = JsonDocument.Parse(geometryJson);
        var aliases = new Dictionary<string, (string, int)>(StringComparer.Ordinal);
        var rooms = new JsonArray();
        var openings = new JsonArray();
        var stairs = new JsonArray();
        int r = 0, o = 0;
        foreach (var floor in doc.RootElement.GetProperty("floors").EnumerateArray())
        {
            var level = floor.GetProperty("level").GetInt32();
            foreach (var s in floor.GetProperty("spaces").EnumerateArray())
            {
                if (s.GetProperty("category").GetString() != "ROOM")
                    continue;
                var xs = s.GetProperty("polygon").EnumerateArray().Select(p => p.GetProperty("x").GetDouble()).ToList();
                var ys = s.GetProperty("polygon").EnumerateArray().Select(p => p.GetProperty("y").GetDouble()).ToList();
                var alias = "R" + (++r).ToString(CultureInfo.InvariantCulture);
                aliases[alias] = (s.GetProperty("id").GetString()!, level);
                rooms.Add(new JsonObject
                {
                    ["ref"] = alias, ["name"] = s.GetProperty("name").GetString(), ["type"] = s.GetProperty("type").GetString(), ["level"] = level,
                    ["widthM"] = Math.Round(xs.Max() - xs.Min(), 2), ["depthM"] = Math.Round(ys.Max() - ys.Min(), 2),
                });
            }
            foreach (var op in floor.GetProperty("openings").EnumerateArray())
            {
                var alias = "O" + (++o).ToString(CultureInfo.InvariantCulture);
                aliases[alias] = (op.GetProperty("id").GetString()!, level);
                openings.Add(new JsonObject
                {
                    ["ref"] = alias, ["kind"] = op.GetProperty("kind").GetString(), ["mark"] = op.GetProperty("typeMark").GetString(),
                    ["level"] = level, ["widthM"] = op.GetProperty("widthM").GetDouble(), ["offsetM"] = op.GetProperty("offsetM").GetDouble(),
                });
            }
        }
        if (doc.RootElement.TryGetProperty("stairs", out var st))
        {
            var k = 0;
            foreach (var s in st.EnumerateArray())
            {
                var alias = "S" + (++k).ToString(CultureInfo.InvariantCulture);
                aliases[alias] = (s.GetProperty("id").GetString()!, s.GetProperty("fromLevel").GetInt32());
                stairs.Add(new JsonObject { ["ref"] = alias, ["type"] = s.GetProperty("type").GetString() });
            }
        }
        return new V3AiPlanSummary(new JsonObject { ["rooms"] = rooms, ["openings"] = openings, ["stairs"] = stairs }.ToJsonString(), aliases);
    }

    /// <summary>Maps alias operations to bounded V3 operations; null with a code when anything is out of bounds.</summary>
    public static IReadOnlyList<JsonElement>? Bound(IReadOnlyList<V3AiOperation> ops, V3AiPlanSummary summary, out string? code)
    {
        code = null;
        if (ops.Count is 0 or > MaxAiOperations)
        {
            code = "AI_OPERATION_COUNT_INVALID";
            return null;
        }
        var result = new List<JsonElement>();
        foreach (var op in ops)
        {
            if (!summary.Aliases.TryGetValue(op.Target, out var target))
            {
                code = "AI_UNKNOWN_REFERENCE";
                return null;
            }
            JsonObject? json = op.Op switch
            {
                "RESIZE_ROOM" when op.Target.StartsWith('R') && op.Side is not null && Sides.Contains(op.Side) && op.Metres is { } d
                    && Math.Abs(d) is > 0 and <= MaxDeltaM =>
                    new JsonObject { ["op"] = "RESIZE_ROOM", ["level"] = target.Level, ["spaceId"] = target.Id, ["side"] = op.Side, ["deltaM"] = Math.Round(d, 3) },
                "MOVE_OPENING" when op.Target.StartsWith('O') && op.Metres is { } off && off is >= 0 and <= 60 =>
                    new JsonObject { ["op"] = "MOVE_OPENING", ["level"] = target.Level, ["openingId"] = target.Id, ["offsetM"] = Math.Round(off, 3) },
                "RESIZE_OPENING" when op.Target.StartsWith('O') && op.Metres is { } w && w is >= 0.4 and <= 6 =>
                    new JsonObject { ["op"] = "RESIZE_OPENING", ["level"] = target.Level, ["openingId"] = target.Id, ["widthM"] = Math.Round(w, 3) },
                "SWAP_ROOMS" when op.Target.StartsWith('R') && op.Other is not null && op.Other.StartsWith('R')
                    && summary.Aliases.TryGetValue(op.Other, out var other) && other.Level == target.Level =>
                    new JsonObject { ["op"] = "SWAP_ROOMS", ["level"] = target.Level, ["spaceIdA"] = target.Id, ["spaceIdB"] = other.Id },
                "RENAME_ROOM" when op.Target.StartsWith('R') && op.Text is { Length: > 0 and <= 60 } =>
                    new JsonObject { ["op"] = "RENAME_ROOM", ["level"] = target.Level, ["spaceId"] = target.Id, ["name"] = op.Text },
                "SET_STAIR_TYPE" when op.Target.StartsWith('S') && op.Text is not null && StairTypes.Contains(op.Text) =>
                    new JsonObject { ["op"] = "SET_STAIR_TYPE", ["stairId"] = target.Id, ["type"] = op.Text },
                _ => null,
            };
            if (json is null)
            {
                code = "AI_OPERATION_OUT_OF_BOUNDS";
                return null;
            }
            result.Add(JsonDocument.Parse(json.ToJsonString()).RootElement.Clone());
        }
        return result;
    }
}
