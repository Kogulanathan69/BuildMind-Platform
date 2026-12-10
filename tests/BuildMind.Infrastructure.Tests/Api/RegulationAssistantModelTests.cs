using System.Net;
using System.Text;
using System.Text.Json;
using BuildMind.API.Endpoints.Regulations;
using BuildMind.Application.Abstractions.Regulations;
using Microsoft.Extensions.Configuration;

namespace BuildMind.Infrastructure.Tests.Api;

public sealed class RegulationAssistantModelTests
{
    private static readonly RegulationPassage Passage = new("p-1", new string('a', 64), "UDA Planning Regulations", null, 19, 0, 40,
        "Rear space shall be 2.3 m.", 0.9, PassageEvidenceStatus.EvidenceCandidate, []);

    [Fact]
    public async Task Summarises_when_the_assistant_is_enabled_even_if_plan_edits_are_rule_based()
    {
        var model = new FakeModel();
        var source = new FakeSource(query => true);
        var response = await Ask("What is the rear space setback?", source, model, assistant: true);

        Assert.StartsWith("The rear space is 2.3 m.", response.Answer, StringComparison.Ordinal);
        Assert.Equal(["assistant_rag_reply"], model.Calls);
    }

    [Fact]
    public async Task Never_calls_the_model_when_both_the_assistant_and_ai_edits_are_off()
    {
        var model = new FakeModel();
        var response = await Ask("What is the rear space setback?", new FakeSource(query => true), model, assistant: false);

        Assert.Contains("• [UDA Planning Regulations, p.19]", response.Answer, StringComparison.Ordinal);
        Assert.Empty(model.Calls);
    }

    [Fact]
    public async Task Searches_again_in_english_when_a_tanglish_question_finds_nothing()
    {
        var model = new FakeModel();
        var source = new FakeSource(query => query == "rear space setback");
        var response = await Ask("veedu katta rear space setback evvalavu venum?", source, model, assistant: true);

        Assert.Equal(["veedu katta rear space setback evvalavu venum?", "rear space setback"], source.Queries);
        Assert.Single(response.Citations);
        Assert.StartsWith("The rear space is 2.3 m.", response.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Asks_for_the_language_the_customer_chose()
    {
        var model = new FakeModel();
        await Ask("What is the rear space setback?", new FakeSource(query => true), model, assistant: true, language: "tanglish");

        Assert.Contains("WRITE THE ANSWER IN Tanglish", model.LastRequest, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_chosen_language_the_model_names_the_questions_language_before_answering()
    {
        var model = new FakeModel();
        await Ask("veedu katta rear space setback evvalavu venum?", new FakeSource(query => true), model, assistant: true);

        using var body = JsonDocument.Parse(model.LastRequest);
        var schema = body.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema");
        Assert.Equal(["questionLanguage", "answer"], schema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.Contains("Tamil written in English letters", model.LastRequest, StringComparison.Ordinal);
        Assert.Contains("WRITE THE ANSWER IN the language you set in questionLanguage", model.LastRequest, StringComparison.Ordinal);
    }

    private static Task<AssistantResponseHttpResponse> Ask(string question, FakeSource source, FakeModel model, bool assistant,
        string? language = null)
    {
        var keyFile = Path.GetTempFileName();
        File.WriteAllText(keyFile, "test-key");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CaptainIntegration:AiEdit:Provider"] = "rule-based-local",
            ["CaptainIntegration:AiEdit:BaseUrl"] = "http://model.test",
            ["CaptainIntegration:AiEdit:ApiKeyFile"] = keyFile,
            ["CaptainIntegration:Assistant:Enabled"] = assistant ? "true" : "false",
        }).Build();
        return BuildMindAssistantService.HandleAsync(new AssistantQuestionHttpRequest(question, Language: language), source, configuration, model,
            null, null, 0, CancellationToken.None);
    }

    private sealed class FakeSource(Func<string, bool> finds) : IRegulationEvidenceSource
    {
        public List<string> Queries { get; } = [];

        public Task<RegulationEvidence> SearchAsync(RegulationSearchQuery query, CancellationToken cancellationToken)
        {
            Queries.Add(query.Query);
            return Task.FromResult(finds(query.Query)
                ? new RegulationEvidence(RegulationEvidenceStatus.EvidenceFound, [Passage], [])
                : new RegulationEvidence(RegulationEvidenceStatus.NoMatchingEvidence, [], []));
        }
    }

    private sealed class FakeModel : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Calls { get; } = [];
        public string LastRequest { get; private set; } = "";

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var body = JsonDocument.Parse(LastRequest);
            var schema = body.RootElement.GetProperty("response_format").GetProperty("json_schema").GetProperty("name").GetString()!;
            Calls.Add(schema);
            var content = schema == "assistant_search_terms"
                ? """{"query":"rear space setback"}"""
                : """{"answer":"The rear space is 2.3 m."}""";
            var reply = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply, Encoding.UTF8, "application/json") };
        }
    }
}
