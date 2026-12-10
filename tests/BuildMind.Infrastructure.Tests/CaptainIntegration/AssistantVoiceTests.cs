using System.Net;
using BuildMind.Infrastructure.CaptainIntegration.Assistant;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

public sealed class AssistantVoiceTests : IDisposable
{
    private readonly string keyFile = Path.Combine(Path.GetTempPath(), "voice-key-" + Guid.NewGuid().ToString("N"));
    private const string Key = "sk-test-0123456789abcdefghij";

    public void Dispose() => File.Delete(keyFile);

    private sealed class Handler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        public string? Url, Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Url = request.RequestUri!.ToString();
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return respond();
        }
    }

    private IConfiguration Config(bool enabled = true, bool key = true, Dictionary<string, string?>? extra = null)
    {
        if (key) File.WriteAllText(keyFile, Key);
        var values = new Dictionary<string, string?>
        {
            ["CaptainIntegration:AiEdit:BaseUrl"] = "https://provider.test",
            ["CaptainIntegration:AiEdit:ApiKeyFile"] = keyFile,
            ["CaptainIntegration:Voice:Enabled"] = enabled ? "true" : "false",
        };
        foreach (var pair in extra ?? []) values[pair.Key] = pair.Value;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private AssistantVoiceClient Client(Handler handler, IConfiguration? config = null) =>
        new(new HttpClient(handler), config ?? Config(), NullLogger<AssistantVoiceClient>.Instance);

    private static byte[] Webm(int length = 4000)
    {
        var bytes = new byte[length];
        new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }.CopyTo(bytes, 0);
        return bytes;
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Audio() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[900]) };

    [Fact]
    public async Task A_recording_is_transcribed_with_the_configured_model()
    {
        var handler = new Handler(() => Json("""{"text":" make bedroom 1 bigger "}"""));
        var result = await Client(handler).TranscribeAsync(Webm(), "en", CancellationToken.None);
        Assert.Equal(VoiceStatus.Ok, result.Status);
        Assert.Equal("make bedroom 1 bigger", result.Text);
        Assert.Equal("https://provider.test/v1/audio/transcriptions", handler.Url);
        Assert.Contains("gpt-4o-transcribe", handler.Body);
        Assert.DoesNotContain(Key, handler.Body);
    }

    [Theory]
    [InlineData(100, VoiceStatus.InvalidAudio)]      // empty or accidental recording
    [InlineData(6_000_000, VoiceStatus.TooLong)]
    public async Task Unusable_recordings_never_reach_the_provider(int length, VoiceStatus expected)
    {
        var handler = new Handler(() => Json("{}"));
        Assert.Equal(expected, (await Client(handler).TranscribeAsync(Webm(length), "auto", CancellationToken.None)).Status);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Bytes_that_are_not_audio_are_refused_before_any_call()
    {
        var handler = new Handler(() => Json("{}"));
        Assert.Equal(VoiceStatus.InvalidAudio, (await Client(handler).TranscribeAsync(new byte[4000], "auto", CancellationToken.None)).Status);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, VoiceStatus.AuthFailed)]
    [InlineData(HttpStatusCode.TooManyRequests, VoiceStatus.RateLimited)]
    [InlineData(HttpStatusCode.BadGateway, VoiceStatus.Unavailable)]
    public async Task Provider_failures_are_reported_never_faked(HttpStatusCode code, VoiceStatus expected)
    {
        var handler = new Handler(() => new HttpResponseMessage(code));
        Assert.Equal(expected, (await Client(handler).TranscribeAsync(Webm(), "auto", CancellationToken.None)).Status);
        Assert.Equal(expected, (await Client(handler).SpeakAsync(Guid.NewGuid(), "hello " + code, null, "en", CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Speech_is_generated_once_and_replayed_from_the_private_cache()
    {
        var handler = new Handler(Audio);
        var client = Client(handler);
        var owner = Guid.NewGuid();
        var first = await client.SpeakAsync(owner, "Your plan has ten rooms.", "nova", "en", CancellationToken.None);
        var replay = await client.SpeakAsync(owner, "Your plan has ten rooms.", "nova", "en", CancellationToken.None);
        Assert.Equal(VoiceStatus.Ok, first.Status);
        Assert.False(first.Cached);
        Assert.True(replay.Cached);
        Assert.Equal(1, handler.Calls);
        await client.SpeakAsync(Guid.NewGuid(), "Your plan has ten rooms.", "nova", "en", CancellationToken.None);
        Assert.Equal(2, handler.Calls); // another customer never shares the entry
    }

    [Fact]
    public async Task Speech_text_is_bounded_and_unknown_voices_fall_back_to_the_default()
    {
        var handler = new Handler(Audio);
        var client = Client(handler);
        Assert.Equal(VoiceStatus.TooLong, (await client.SpeakAsync(Guid.NewGuid(), new string('a', 4001), null, "en", CancellationToken.None)).Status);
        Assert.Equal(0, handler.Calls);
        var result = await client.SpeakAsync(Guid.NewGuid(), "வணக்கம்", "not-a-voice", "ta", CancellationToken.None);
        Assert.Equal("coral", result.Voice);
        Assert.Contains("Tamil", handler.Body);
    }

    [Fact]
    public async Task Disabled_or_keyless_voice_makes_no_call()
    {
        var handler = new Handler(Audio);
        Assert.Equal(VoiceStatus.Disabled, (await Client(handler, Config(enabled: false)).TranscribeAsync(Webm(), "en", CancellationToken.None)).Status);
        Assert.Equal(VoiceStatus.NotConfigured, (await Client(handler, Config(key: false, extra: new() { ["CaptainIntegration:AiEdit:ApiKeyFile"] = keyFile + "-missing" }))
            .SpeakAsync(Guid.NewGuid(), "hi there", null, "en", CancellationToken.None)).Status);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void Hourly_usage_is_capped_per_customer()
    {
        var usage = new AssistantVoiceUsage(Config(extra: new() { ["CaptainIntegration:Voice:MaxTranscriptionsPerHour"] = "2" }));
        var user = Guid.NewGuid();
        Assert.True(usage.TryUse(user, "stt", 1));
        Assert.True(usage.TryUse(user, "stt", 1));
        Assert.False(usage.TryUse(user, "stt", 1));
        Assert.True(usage.TryUse(Guid.NewGuid(), "stt", 1));
    }
}
