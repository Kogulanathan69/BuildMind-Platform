using System.Text.Json.Serialization;
using BuildMind.API.Errors;
using BuildMind.API.Routing;
using BuildMind.API.Security;
using BuildMind.Application.Abstractions;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Infrastructure.CaptainIntegration.Assistant;
using Microsoft.AspNetCore.Http.Features;
using P = BuildMind.API.Endpoints.Planning.PlanningEndpointModule;

namespace BuildMind.API.Endpoints.Planning;

/// <summary>
/// Voice for BuildMind AI: a recording becomes a transcript the customer reviews (nothing is sent to the assistant or
/// applied by this route), and the assistant's own written reply becomes speech. Both need a signed-in customer; with a
/// project in the route, ownership is checked before any provider call. Size/length/rate limited per customer, never log content, and never keep the recording. /assistant/ask answers read-only
/// questions on any page. Spoken input never
/// edits a plan: edits still go through the assistant turn, the planner preview and the customer's explicit Apply.
/// </summary>
public sealed class AssistantVoiceEndpointModule : IApiEndpointModule
{
    public void MapEndpoints(RouteGroupBuilder apiV1)
    {
        ArgumentNullException.ThrowIfNull(apiV1);
        apiV1.MapGet("/assistant/voice/status", StatusAsync).WithName("AssistantVoiceStatus").RequireAuthorization().Produces(200);
        var account = apiV1.MapGroup("/assistant").WithTags("Planning").RequireAuthorization();
        account.MapPost("/ask", AskAsync).WithName("AssistantAsk").RequireExpensiveOperationLimit().Accepts<AskHttpRequest>("application/json").Produces(200);
        account.MapPost("/transcribe", (HttpContext c, ICurrentUser u, IProjectOwnershipGate g, AssistantVoiceClient v, AssistantVoiceUsage m, CancellationToken t) =>
            TranscribeAsync(null, c, u, g, v, m, t)).WithName("AccountAssistantTranscribe").RequireExpensiveOperationLimit().Produces(200);
        account.MapPost("/speech", (HttpContext c, ICurrentUser u, IProjectOwnershipGate g, AssistantVoiceClient v, AssistantVoiceUsage m, CancellationToken t) =>
            SpeechAsync(null, c, u, g, v, m, t)).WithName("AccountAssistantSpeech").RequireExpensiveOperationLimit().Accepts<SpeechHttpRequest>("application/json").Produces(200);
        var project = apiV1.MapGroup("/projects/{projectId}/assistant").WithTags("Planning").RequireAuthorization();
        project.MapPost("/transcribe", TranscribeAsync).WithName("AssistantTranscribe").RequireExpensiveOperationLimit().Produces(200);
        project.MapPost("/speech", SpeechAsync).WithName("AssistantSpeech").RequireExpensiveOperationLimit().Accepts<SpeechHttpRequest>("application/json").Produces(200);
    }

    private static string Code(VoiceStatus s) => s switch
    {
        VoiceStatus.Disabled or VoiceStatus.NotConfigured => "VOICE_NOT_CONFIGURED",
        VoiceStatus.RateLimited => "VOICE_PROVIDER_RATE_LIMITED",
        VoiceStatus.Timeout => "VOICE_TIMEOUT",
        VoiceStatus.AuthFailed => "VOICE_AUTH_FAILED",
        VoiceStatus.InvalidAudio => "VOICE_INVALID_AUDIO",
        VoiceStatus.TooLong => "VOICE_TOO_LONG",
        VoiceStatus.QuotaExceeded => "VOICE_QUOTA_EXCEEDED",
        VoiceStatus.InvalidResponse => "VOICE_INVALID_RESPONSE",
        _ => "VOICE_UNAVAILABLE",
    };

    private static int HttpFor(VoiceStatus s) => s switch
    {
        VoiceStatus.InvalidAudio => 422,
        VoiceStatus.TooLong => 413,
        VoiceStatus.QuotaExceeded or VoiceStatus.RateLimited => 429,
        VoiceStatus.Timeout => 504,
        _ => 503,
    };

    private static IResult Problem(int status, string code) => Results.Problem(statusCode: status,
        type: ProblemDetailsDefaults.GetTypeForCode(code),
        extensions: new Dictionary<string, object?> { [ProblemDetailsDefaults.CodeExtension] = code });

    private static async Task<IResult> StatusAsync(HttpContext context, ICurrentUser user, AssistantVoiceClient voice, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (user.UserId is null) return Problem(401, "UNAUTHENTICATED");
        var (stt, tts) = await voice.CheckAsync(token);
        return Results.Json(new
        {
            transcription = new { available = stt == VoiceStatus.Ok, model = stt == VoiceStatus.Ok ? voice.SttModel : null, reason = stt == VoiceStatus.Ok ? null : Code(stt), maxSeconds = voice.MaxRecordingSeconds, maxBytes = voice.MaxAudioBytes },
            speech = new { available = tts == VoiceStatus.Ok, model = tts == VoiceStatus.Ok ? voice.TtsModel : null, reason = tts == VoiceStatus.Ok ? null : Code(tts), voices = AssistantVoiceClient.AllVoices, defaultVoice = voice.DefaultVoice, maxChars = voice.MaxSpeechChars },
            languages = AssistantVoiceClient.Languages,
            disclosure = "Your recording is sent to an external speech-to-text service to produce a transcript, and the assistant's replies are sent to a text-to-speech service. The voice you hear is AI-generated. Recordings are not stored.",
        });
    }

    private static async Task<IResult> AskAsync(HttpContext context, ICurrentUser user, AssistantGuideService guide, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (user.UserId is not { } actor) return Problem(401, "UNAUTHENTICATED");
        var body = await P.ReadAsync<AskHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        var request = body.Value!;
        var history = (request.History ?? []).Where(h => h?.Text is not null && (h.Role == "user" || h.Role == "assistant")).TakeLast(12)
            .Select(h => new AssistantTurnMessage(h.Role!, h.Text!)).ToArray();
        var result = await guide.AskAsync(actor, new(request.Message, request.ProjectId, request.PlanId, request.Page, request.Language, history), token);
        return result.Kind switch
        {
            AssistantAskKind.Invalid => P.Invalid("request"),
            AssistantAskKind.NotFound => Problem(404, "NOT_FOUND"),
            AssistantAskKind.Fallback => Results.Json(new { kind = "fallback", reason = result.FallbackReason }),
            _ => Results.Json(new
            {
                kind = "reply", reply = result.Reply, options = (result.Options ?? []).Select(o => new { label = o.Label, send = o.Send }),
                model = result.Model, planVersion = result.PlanVersion,
            }),
        };
    }

    private static async Task<IResult> TranscribeAsync(string? projectId, HttpContext context, ICurrentUser user, IProjectOwnershipGate gate,
        AssistantVoiceClient voice, AssistantVoiceUsage usage, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "no-store";
        var project = Guid.Empty;
        if (projectId is not null && !P.TryId(projectId, out project)) return P.Invalid("id");
        if (user.UserId is not { } actor) return Problem(401, "UNAUTHENTICATED");
        if (projectId is not null && !await gate.OwnsProjectAsync(project, actor, token)) return Problem(404, "NOT_FOUND");
        if (!voice.Enabled) return Problem(503, "VOICE_NOT_CONFIGURED");
        var limit = voice.MaxAudioBytes + 64 * 1024;
        if (context.Request.ContentLength is > 0 and var declared && declared > limit) return Problem(413, "VOICE_TOO_LONG");
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } cap) cap.MaxRequestBodySize = limit;
        if (!context.Request.HasFormContentType) return P.Invalid("request");
        IFormCollection form;
        try { form = await context.Request.ReadFormAsync(token); }
        catch (Exception e) when (e is InvalidDataException or BadHttpRequestException or IOException) { return Problem(413, "VOICE_TOO_LONG"); }
        if (form.Files.Count != 1 || form.Files["audio"] is not { } file || file.Length == 0) return P.Invalid("audio");
        if (file.Length > voice.MaxAudioBytes) return Problem(413, "VOICE_TOO_LONG");
        var language = form["language"].ToString();
        if (!AssistantVoiceClient.Languages.Contains(language)) language = "auto";
        if (!usage.TryUse(actor, "stt", 1)) return Problem(429, "VOICE_QUOTA_EXCEEDED");
        byte[] bytes;
        await using (var stream = file.OpenReadStream())
        {
            using var buffer = new MemoryStream((int)file.Length);
            await stream.CopyToAsync(buffer, token);
            bytes = buffer.ToArray();
        }
        var result = await voice.TranscribeAsync(bytes, language, token);
        Array.Clear(bytes); // the recording is never kept
        if (result.Status != VoiceStatus.Ok) return Problem(HttpFor(result.Status), Code(result.Status));
        return Results.Json(new { text = result.Text, model = result.Model, provider = "openai", language, notice = "Review the transcript before sending it. Nothing has been sent to the assistant." });
    }

    private static async Task<IResult> SpeechAsync(string? projectId, HttpContext context, ICurrentUser user, IProjectOwnershipGate gate,
        AssistantVoiceClient voice, AssistantVoiceUsage usage, CancellationToken token)
    {
        context.Response.Headers.CacheControl = "private, no-store";
        var project = Guid.Empty;
        if (projectId is not null && !P.TryId(projectId, out project)) return P.Invalid("id");
        if (user.UserId is not { } actor) return Problem(401, "UNAUTHENTICATED");
        if (projectId is not null && !await gate.OwnsProjectAsync(project, actor, token)) return Problem(404, "NOT_FOUND");
        if (!voice.Enabled) return Problem(503, "VOICE_NOT_CONFIGURED");
        var body = await P.ReadAsync<SpeechHttpRequest>(context, token);
        if (body.Failure is not null) return body.Failure;
        var request = body.Value!;
        if (string.IsNullOrWhiteSpace(request.Text)) return P.Invalid("text");
        if (request.Text.Length > voice.MaxSpeechChars) return Problem(413, "VOICE_TOO_LONG");
        if (!usage.TryUse(actor, "tts", request.Text.Length)) return Problem(429, "VOICE_QUOTA_EXCEEDED");
        var result = await voice.SpeakAsync(actor, request.Text, request.Voice, request.Language ?? "en", token);
        if (result.Status != VoiceStatus.Ok) return Problem(HttpFor(result.Status), Code(result.Status));
        context.Response.Headers["X-Voice-Provider"] = "openai";
        context.Response.Headers["X-Voice-Model"] = result.Model;
        context.Response.Headers["X-Voice-Name"] = result.Voice;
        context.Response.Headers["X-Voice-Cached"] = result.Cached ? "true" : "false";
        context.Response.Headers["X-Voice-Generated"] = "ai";
        return Results.File(result.Audio!, result.ContentType!);
    }
}

public sealed record SpeechHttpRequest(
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("voice")] string? Voice,
    [property: JsonPropertyName("language")] string? Language);

public sealed record AskHttpRequest(
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("projectId")] Guid? ProjectId,
    [property: JsonPropertyName("planId")] Guid? PlanId,
    [property: JsonPropertyName("page")] string? Page,
    [property: JsonPropertyName("language")] string? Language,
    [property: JsonPropertyName("history")] IReadOnlyList<AssistantHistoryHttpItem>? History);
