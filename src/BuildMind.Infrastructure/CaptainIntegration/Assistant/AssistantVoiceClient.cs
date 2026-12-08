using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace BuildMind.Infrastructure.CaptainIntegration.Assistant;

public enum VoiceStatus { Ok, Disabled, NotConfigured, Unavailable, RateLimited, Timeout, AuthFailed, InvalidAudio, InvalidResponse, TooLong, QuotaExceeded }

public sealed record TranscribeResult(VoiceStatus Status, string? Text = null, string? Model = null);

public sealed record SpeechResult(VoiceStatus Status, byte[]? Audio = null, string? ContentType = null, string? Model = null, string? Voice = null, bool Cached = false);

/// <summary>
/// Speech to text and text to speech for the Design Assistant over the project's existing OpenAI-compatible provider
/// (<c>CaptainIntegration:AiEdit:BaseUrl|ApiKeyFile</c>), switched on with <c>CaptainIntegration:Voice:Enabled</c>. Models, limits
/// and voices are configuration, not code. The key is read per call from its secret file and is never logged or returned.
/// Raw recordings are held in memory for the single request only and are never written to disk. Logs hold outcome codes only.
/// </summary>
public sealed class AssistantVoiceClient(HttpClient http, IConfiguration configuration, ILogger<AssistantVoiceClient> logger)
{
    private const string Prefix = "CaptainIntegration:AiEdit:", Voice = "CaptainIntegration:Voice:";

    public static readonly IReadOnlyList<string> AllVoices =
        ["alloy", "ash", "ballad", "coral", "echo", "fable", "nova", "onyx", "sage", "shimmer", "verse"];
    public static readonly IReadOnlyList<string> Languages = ["auto", "en", "ta", "tanglish"];

    public bool Enabled => string.Equals(configuration[Voice + "Enabled"], "true", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(configuration[Prefix + "BaseUrl"]);
    public string SttModel => configuration[Voice + "SttModel"] is { Length: > 0 } m ? m : "gpt-4o-transcribe";
    public string TtsModel => configuration[Voice + "TtsModel"] is { Length: > 0 } m ? m : "gpt-4o-mini-tts";
    public string DefaultVoice => configuration[Voice + "DefaultVoice"] is { Length: > 0 } v && AllVoices.Contains(v) ? v : "coral";
    public int MaxAudioBytes => Bounded(Voice + "MaxAudioBytes", 5_000_000, 100_000, 15_000_000);
    public int MaxRecordingSeconds => Bounded(Voice + "MaxRecordingSeconds", 60, 5, 300);
    public int MaxSpeechChars => Bounded(Voice + "MaxSpeechChars", 1500, 100, 4000);
    private int Timeout => Bounded(Voice + "TimeoutSeconds", 40, 5, 120);
    private int Bounded(string key, int fallback, int min, int max) =>
        int.TryParse(configuration[key], out var v) && v >= min && v <= max ? v : fallback;

    /// <summary>Audio containers the provider accepts, recognised from the bytes (the declared type is never trusted).</summary>
    public static string? SniffExtension(ReadOnlySpan<byte> b)
    {
        if (b.Length < 12) return null;
        if (b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3) return "webm";
        if (b[0] == 'O' && b[1] == 'g' && b[2] == 'g' && b[3] == 'S') return "ogg";
        if (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p') return "mp4";
        if (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'A' && b[10] == 'V' && b[11] == 'E') return "wav";
        if ((b[0] == 'I' && b[1] == 'D' && b[2] == '3') || (b[0] == 0xFF && (b[1] & 0xE0) == 0xE0)) return "mp3";
        return null;
    }

    public async Task<TranscribeResult> TranscribeAsync(byte[] audio, string language, CancellationToken token)
    {
        if (!Enabled) return new(VoiceStatus.Disabled);
        if (audio.Length < 1500) return new(VoiceStatus.InvalidAudio); // an empty or accidental recording
        if (audio.Length > MaxAudioBytes) return new(VoiceStatus.TooLong);
        var extension = SniffExtension(audio);
        if (extension is null) return new(VoiceStatus.InvalidAudio);
        var key = await KeyAsync(token).ConfigureAwait(false);
        if (key is null) return Report("transcribe", VoiceStatus.NotConfigured);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(audio);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "recording." + extension);
        form.Add(new StringContent(SttModel), "model");
        form.Add(new StringContent("json"), "response_format");
        form.Add(new StringContent("0"), "temperature");
        switch (language)
        {
            case "en":
                form.Add(new StringContent("en"), "language");
                form.Add(new StringContent("Home design request. Words such as bedroom, kitchen, living room, hallway, bathroom, wider, deeper, bigger, smaller, percent, metres."), "prompt");
                break;
            case "ta":
                form.Add(new StringContent("ta"), "language");
                form.Add(new StringContent("வீட்டு வடிவமைப்பு கோரிக்கை. படுக்கையறை, சமையலறை, வரவேற்பறை, குளியலறை, சதவீதம், மீட்டர்."), "prompt");
                break;
            case "tanglish":
                form.Add(new StringContent("Home design request spoken in Tamil mixed with English (Tanglish). Write it in English letters, for example: Bedroom 1 ah konjam periya aakunga, kitchen width 5 percent increase pannunga."), "prompt");
                break;
            default:
                form.Add(new StringContent("Home design request in English, Tamil or Tamil mixed with English. Words such as bedroom, kitchen, living room, hallway, bathroom, percent, metres."), "prompt");
                break;
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, Base + "/v1/audio/transcriptions") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(TimeSpan.FromSeconds(Timeout));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded.Token).ConfigureAwait(false);
            var failed = Map(response.StatusCode);
            if (failed is not null) return Report("transcribe", failed.Value);
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(bounded.Token).ConfigureAwait(false), default, bounded.Token).ConfigureAwait(false);
            var text = doc.RootElement.GetProperty("text").GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(text)) return Report("transcribe", VoiceStatus.InvalidAudio); // nothing intelligible
            return new(VoiceStatus.Ok, text.Length > 1000 ? text[..1000] : text, SttModel);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return Report("transcribe", VoiceStatus.Timeout); }
        catch (HttpRequestException) { return Report("transcribe", VoiceStatus.Unavailable); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return Report("transcribe", VoiceStatus.InvalidResponse); }
    }

    private static string StyleFor(string language) => language switch
    {
        "ta" => "Speak in natural, fluent Tamil with correct Tamil pronunciation, at a calm, clear pace like a professional architect presenting to a client. Read numbers and units naturally in Tamil.",
        "tanglish" => "The text is Tamil written in English letters (Tanglish). Pronounce it as natural, fluent spoken Tamil, saying English words such as room names as English, at a calm professional pace.",
        _ => "Speak clear, warm, professional English at a calm, even pace, like an architect presenting a design to a client. Pronounce measurements naturally.",
    };

    private static readonly ConcurrentDictionary<string, (byte[] Audio, DateTime At)> Replays = new();

    public async Task<SpeechResult> SpeakAsync(Guid owner, string text, string? voice, string language, CancellationToken token)
    {
        if (!Enabled) return new(VoiceStatus.Disabled);
        text = text.Trim();
        if (text.Length == 0) return new(VoiceStatus.InvalidAudio);
        if (text.Length > MaxSpeechChars) return new(VoiceStatus.TooLong);
        voice = voice is not null && AllVoices.Contains(voice) ? voice : DefaultVoice;
        language = Languages.Contains(language) && language != "auto" ? language : "en";

        // Replaying the same words in the same voice never calls the provider again. The cache is per customer and short-lived.
        var cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{owner}|{TtsModel}|{voice}|{language}|{text}")));
        foreach (var stale in Replays.Where(e => DateTime.UtcNow - e.Value.At > TimeSpan.FromMinutes(15)).Select(e => e.Key).ToList()) Replays.TryRemove(stale, out _);
        if (Replays.TryGetValue(cacheKey, out var hit)) return new(VoiceStatus.Ok, hit.Audio, "audio/mpeg", TtsModel, voice, true);

        var key = await KeyAsync(token).ConfigureAwait(false);
        if (key is null) { Report("speech", VoiceStatus.NotConfigured); return new(VoiceStatus.NotConfigured); }
        var body = new JsonObject { ["model"] = TtsModel, ["input"] = text, ["voice"] = voice, ["response_format"] = "mp3" };
        if (TtsModel.StartsWith("gpt-4o", StringComparison.Ordinal)) body["instructions"] = StyleFor(language);
        using var request = new HttpRequestMessage(HttpMethod.Post, Base + "/v1/audio/speech")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(TimeSpan.FromSeconds(Timeout));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded.Token).ConfigureAwait(false);
            var failed = Map(response.StatusCode);
            if (failed is not null) return new(Report("speech", failed.Value).Status);
            if (response.Content.Headers.ContentLength is > 8_000_000) return new(VoiceStatus.InvalidResponse);
            var audio = await response.Content.ReadAsByteArrayAsync(bounded.Token).ConfigureAwait(false);
            if (audio.Length < 200 || audio.Length > 8_000_000) return new(Report("speech", VoiceStatus.InvalidResponse).Status);
            if (Replays.Count > 40) Replays.Clear();
            Replays[cacheKey] = (audio, DateTime.UtcNow);
            return new(VoiceStatus.Ok, audio, "audio/mpeg", TtsModel, voice);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(Report("speech", VoiceStatus.Timeout).Status); }
        catch (HttpRequestException) { return new(Report("speech", VoiceStatus.Unavailable).Status); }
    }

    private (string Model, VoiceStatus Status, DateTime At)? cachedStt, cachedTts;

    /// <summary>Is each speech model usable right now? A free metadata call per model, cached briefly.</summary>
    public async Task<(VoiceStatus Stt, VoiceStatus Tts)> CheckAsync(CancellationToken token)
    {
        if (!Enabled) return (VoiceStatus.Disabled, VoiceStatus.Disabled);
        var stt = await CheckOneAsync(SttModel, cachedStt, token).ConfigureAwait(false);
        cachedStt = (SttModel, stt, DateTime.UtcNow);
        var tts = await CheckOneAsync(TtsModel, cachedTts, token).ConfigureAwait(false);
        cachedTts = (TtsModel, tts, DateTime.UtcNow);
        return (stt, tts);
    }

    private async Task<VoiceStatus> CheckOneAsync(string model, (string Model, VoiceStatus Status, DateTime At)? cache, CancellationToken token)
    {
        if (cache is { } c && c.Model == model && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(60)) return c.Status;
        var key = await KeyAsync(token).ConfigureAwait(false);
        if (key is null) return VoiceStatus.NotConfigured;
        using var request = new HttpRequestMessage(HttpMethod.Get, Base + "/v1/models/" + Uri.EscapeDataString(model));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(TimeSpan.FromSeconds(8));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded.Token).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK ? VoiceStatus.Ok : Map(response.StatusCode) ?? VoiceStatus.Unavailable;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return VoiceStatus.Timeout; }
        catch (HttpRequestException) { return VoiceStatus.Unavailable; }
    }

    private string Base => configuration[Prefix + "BaseUrl"]!.TrimEnd('/');

    private static VoiceStatus? Map(HttpStatusCode code) => code switch
    {
        HttpStatusCode.OK => null,
        HttpStatusCode.TooManyRequests => VoiceStatus.RateLimited,
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => VoiceStatus.AuthFailed,
        HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType or HttpStatusCode.RequestEntityTooLarge => VoiceStatus.InvalidAudio,
        _ => VoiceStatus.Unavailable,
    };

    private async Task<string?> KeyAsync(CancellationToken token)
    {
        try
        {
            var file = configuration[Prefix + "ApiKeyFile"];
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return null;
            var key = (await File.ReadAllTextAsync(file, token).ConfigureAwait(false)).Trim();
            return key.Length is >= 20 and <= 400 && key.All(c => c > ' ' && c < 127) ? key : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private TranscribeResult Report(string what, VoiceStatus status)
    {
        logger.LogWarning("Design Assistant voice {Operation} outcome {Outcome}", what, status);
        return new(status);
    }
}

/// <summary>Per-customer hourly usage caps so voice cannot be used to run up provider cost. In memory, per API instance.</summary>
public sealed class AssistantVoiceUsage(Microsoft.Extensions.Configuration.IConfiguration configuration)
{
    private readonly ConcurrentDictionary<(Guid, string), List<(DateTime At, int Units)>> used = new();

    private int Limit(string kind) => kind == "stt"
        ? (int.TryParse(configuration["CaptainIntegration:Voice:MaxTranscriptionsPerHour"], out var a) && a > 0 ? a : 60)
        : (int.TryParse(configuration["CaptainIntegration:Voice:MaxSpeechCharsPerHour"], out var b) && b > 0 ? b : 30000);

    /// <summary>Reserves <paramref name="units"/> (one transcription, or characters spoken); false when the hour's allowance is spent.</summary>
    public bool TryUse(Guid user, string kind, int units)
    {
        var list = used.GetOrAdd((user, kind), _ => []);
        lock (list)
        {
            list.RemoveAll(e => DateTime.UtcNow - e.At > TimeSpan.FromHours(1));
            if (list.Sum(e => e.Units) + units > Limit(kind)) return false;
            list.Add((DateTime.UtcNow, units));
            return true;
        }
    }
}
