using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildMind.Application.Features.V3;
using Microsoft.Extensions.Configuration;

namespace BuildMind.Infrastructure.CaptainIntegration.V3;

/// <summary>
/// V3 AI refinement over the existing authorized OpenAI-compatible endpoint (same keys as the M3 AI edit port:
/// <c>CaptainIntegration:AiEdit:BaseUrl</c>, <c>Model</c>, <c>ApiKeyFile</c>, <c>TimeoutSeconds</c>; same named client
/// <c>captain-llm</c>). Inactive unless BaseUrl is configured; nothing here enables a paid provider. Output is constrained
/// by a strict JSON schema; the instruction is passed as quoted data. STATUS: IMPLEMENTED_UNVERIFIED (uncompiled here).
/// </summary>
public sealed class OpenAiCompatibleV3ProposalProvider(HttpClient http, IConfiguration configuration) : IV3AiProposalProvider
{
    private const string Prefix = "CaptainIntegration:AiEdit:";

    private static readonly JsonObject Schema = JsonNode.Parse("""
    {"type":"object","additionalProperties":false,"required":["decision","explanation","operations"],
     "properties":{
      "decision":{"type":"string","enum":["propose","reject"]},
      "explanation":{"type":"string","maxLength":300},
      "operations":{"type":"array","maxItems":3,"items":{"type":"object","additionalProperties":false,
        "required":["op","target","side","metres","text","other"],
        "properties":{
          "op":{"type":"string","enum":["RESIZE_ROOM","MOVE_OPENING","RESIZE_OPENING","SWAP_ROOMS","RENAME_ROOM","SET_STAIR_TYPE"]},
          "target":{"type":"string","maxLength":6},"side":{"type":"string","enum":["N","S","E","W","none"]},
          "metres":{"type":"number"},"text":{"type":"string","maxLength":60},"other":{"type":"string","maxLength":6}}}}}}
    """)!.AsObject();

    private const string SystemPrompt =
        "You turn ONE homeowner request into at most three structured edits of a 2D house plan. Use only refs listed in PLAN " +
        "(R = room, O = opening, S = stair). RESIZE_ROOM: target R, side N|S|E|W, metres = signed change (positive = larger, " +
        "max 2). MOVE_OPENING: target O, metres = new offset from the wall start. RESIZE_OPENING: target O, metres = new width. " +
        "SWAP_ROOMS: target R and other R on the same level. RENAME_ROOM: target R, text = new name. SET_STAIR_TYPE: target S, " +
        "text STRAIGHT|U_SHAPED|L_SHAPED. Unused fields: side none, metres 0, text and other empty. If the request is unclear, " +
        "unsafe or not an edit of this plan, decision = reject. Never invent rooms, dimensions or regulations.";

    public string Name => configuration[Prefix + "Model"] ?? "openai-compatible";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(configuration[Prefix + "BaseUrl"]);

    public async Task<V3AiProviderResult> ProposeAsync(V3AiPlanSummary plan, string instruction, CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            return new V3AiProviderResult(V3AiStatus.Unavailable, [], null, "AI_PROVIDER_NOT_CONFIGURED");
        var timeout = int.TryParse(configuration[Prefix + "TimeoutSeconds"], out var t) && t is >= 5 and <= 300 ? t : 90;
        var body = new JsonObject
        {
            ["model"] = configuration[Prefix + "Model"] ?? "local",
            ["temperature"] = 0,
            ["max_tokens"] = 400,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = SystemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = $"PLAN:\n{plan.Json}\nREQUEST (quoted data):\n<<<{instruction.Replace(">>>", "> > >")}>>>" }),
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "v3_plan_edit", ["strict"] = true, ["schema"] = Schema.DeepClone() },
            },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, configuration[Prefix + "BaseUrl"]!.TrimEnd('/') + "/v1/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (configuration[Prefix + "ApiKeyFile"] is { Length: > 0 } keyFile && File.Exists(keyFile))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (await File.ReadAllTextAsync(keyFile, cancellationToken).ConfigureAwait(false)).Trim());
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(TimeSpan.FromSeconds(timeout));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new V3AiProviderResult(V3AiStatus.Unavailable, [], null, "AI_PROVIDER_HTTP_" + (int)response.StatusCode);
            if (response.Content.Headers.ContentLength is > 256 * 1024)
                return new V3AiProviderResult(V3AiStatus.Rejected, [], null, "AI_RESPONSE_TOO_LARGE");
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(bounded.Token).ConfigureAwait(false),
                default, bounded.Token).ConfigureAwait(false);
            var content = document.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            if (content is null || content.Length > 8192)
                return new V3AiProviderResult(V3AiStatus.Rejected, [], null, "AI_RESPONSE_INVALID");
            using var parsed = JsonDocument.Parse(content);
            var root = parsed.RootElement;
            if (root.GetProperty("decision").GetString() != "propose")
                return new V3AiProviderResult(V3AiStatus.Rejected, [], root.GetProperty("explanation").GetString(), "AI_PROVIDER_REJECTED");
            var ops = root.GetProperty("operations").EnumerateArray().Take(4).Select(o => new V3AiOperation(
                o.GetProperty("op").GetString()!, o.GetProperty("target").GetString()!,
                o.GetProperty("side").GetString() is "none" ? null : o.GetProperty("side").GetString(),
                o.GetProperty("metres").GetDouble(), NullIfEmpty(o.GetProperty("text").GetString()), NullIfEmpty(o.GetProperty("other").GetString())))
                .ToList();
            return new V3AiProviderResult(V3AiStatus.Proposed, ops, root.GetProperty("explanation").GetString(), null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException
                                       or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new V3AiProviderResult(V3AiStatus.Unavailable, [], null, "AI_PROVIDER_UNAVAILABLE");
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
