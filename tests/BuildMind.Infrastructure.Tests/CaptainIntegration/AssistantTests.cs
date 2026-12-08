using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BuildMind.Application.Features.PlanEditor.Editing;
using Microsoft.Extensions.Logging.Abstractions;
using BuildMind.Application.Features.PlanEditor.Confirmation;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Versioning;
using BuildMind.Application.Features.Requirements.Abstractions;
using BuildMind.Domain.Entities;
using BuildMind.Infrastructure.CaptainIntegration.Assistant;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

/// <summary>
/// The Design Assistant's language-model layer: what the model may say, what the server accepts from it, and what happens
/// when the provider fails. No test calls a real provider and no test contains a real key.
/// </summary>
public sealed class AssistantTests : IDisposable
{
    private const string FakeKey = "sk-test-0123456789abcdefghijklmnopqrstuvwxyz";
    private static readonly Guid ProjectId = Guid.NewGuid(), PlanId = Guid.NewGuid(), RevisionId = Guid.NewGuid(), Actor = Guid.NewGuid();
    private readonly string keyFile = Path.GetTempFileName();

    public AssistantTests() => File.WriteAllText(keyFile, FakeKey + "\n");
    public void Dispose() => File.Delete(keyFile);

    private static readonly AssistantRoom[] Rooms =
    [
        new("Bedroom 1", "bedroom", 3.6, 3.9, false), new("Bedroom 2", "bedroom", 3.0, 3.9, false),
        new("Kitchen", "kitchen", 2.5, 4.8, true), new("Bathroom 2", "bathroom", 2.0, 2.4, false),
    ];

    private static AssistantIntent Intent(string action = "propose", string room = "Bedroom 1", string op = "resize", string axis = "area",
        string change = "larger", double amount = 10, string unit = "percent", string direction = "none", string reply = "", params string[] options) =>
        new(action, reply, room, op, axis, change, amount, unit, direction, options);

    // ---- validation of what the model says ---------------------------------------------------------------------------------

    [Fact]
    public void A_complete_area_request_becomes_a_canonical_instruction_naming_a_real_room()
    {
        var outcome = AssistantResolver.Resolve(Intent(), Rooms);
        Assert.Equal(AssistantOutcomeKind.Propose, outcome.Kind);
        Assert.Equal("Make Bedroom 1 larger by 10%", outcome.Instruction);
        Assert.Equal("Bedroom 1", outcome.RoomName);
    }

    [Theory]
    [InlineData("width", "larger", 5, "percent", "Increase the width of Kitchen by 5%")]
    [InlineData("depth", "smaller", 0.1, "m", "Reduce the depth of Kitchen by 0.1 metres")]
    public void Width_and_depth_requests_use_the_dimension_grammar(string axis, string change, double amount, string unit, string expected)
    {
        var outcome = AssistantResolver.Resolve(Intent(room: "kitchen", axis: axis, change: change, amount: amount, unit: unit), Rooms);
        Assert.Equal(expected, outcome.Instruction);
    }

    [Fact]
    public void A_move_request_is_rendered_with_metres()
    {
        var outcome = AssistantResolver.Resolve(Intent(room: "Bedroom 2", op: "move", axis: "none", change: "none", amount: 1, unit: "m", direction: "east"), Rooms);
        Assert.Equal("Move Bedroom 2 east by 1 metres", outcome.Instruction);
    }

    [Theory]
    [InlineData("Garage")]
    [InlineData("")]
    [InlineData("bedroom")]
    public void A_room_that_is_not_in_the_plan_is_never_proposed_the_assistant_asks_instead(string room)
    {
        var outcome = AssistantResolver.Resolve(Intent(room: room), Rooms);
        Assert.Equal(AssistantOutcomeKind.Clarify, outcome.Kind);
        Assert.Null(outcome.Instruction);
        Assert.Contains(outcome.Options, o => o.Label == "Bedroom 1");
    }

    [Fact]
    public void A_percentage_without_a_dimension_is_clarified_not_guessed()
    {
        var outcome = AssistantResolver.Resolve(Intent(axis: "none"), Rooms);
        Assert.Equal(AssistantOutcomeKind.Clarify, outcome.Kind);
        Assert.Contains("floor area", outcome.Reply);
        Assert.Null(outcome.Instruction);
    }

    [Fact]
    public void A_missing_amount_is_asked_for()
    {
        var outcome = AssistantResolver.Resolve(Intent(amount: 0, unit: "none"), Rooms);
        Assert.Equal(AssistantOutcomeKind.Clarify, outcome.Kind);
        Assert.Contains("How much", outcome.Reply);
    }

    [Theory]
    [InlineData(0.5, "percent")]
    [InlineData(80, "percent")]
    [InlineData(40, "m")]
    [InlineData(0.01, "m")]
    public void Amounts_outside_the_supported_range_are_not_proposed(double amount, string unit)
    {
        var outcome = AssistantResolver.Resolve(Intent(axis: unit == "m" ? "width" : "area", amount: amount, unit: unit), Rooms);
        Assert.Equal(AssistantOutcomeKind.Clarify, outcome.Kind);
        Assert.Null(outcome.Instruction);
    }

    [Fact]
    public void A_whole_area_change_in_metres_is_clarified()
    {
        var outcome = AssistantResolver.Resolve(Intent(axis: "area", unit: "m", amount: 1), Rooms);
        Assert.Equal(AssistantOutcomeKind.Clarify, outcome.Kind);
    }

    [Fact]
    public void An_unsupported_operation_is_declined_even_if_the_model_says_propose()
    {
        var outcome = AssistantResolver.Resolve(Intent(op: "none"), Rooms);
        Assert.Equal(AssistantOutcomeKind.Decline, outcome.Kind);
        Assert.Null(outcome.Instruction);
    }

    [Fact]
    public void Free_text_from_the_model_is_plain_bounded_text_and_cannot_carry_a_command()
    {
        var hostile = "Done!\u0000 <script>alert(1)</script>\n\n" + new string('x', 2000);
        var outcome = AssistantResolver.Resolve(Intent(action: "answer", reply: hostile), Rooms);
        Assert.Equal(AssistantOutcomeKind.Answer, outcome.Kind);
        Assert.True(outcome.Reply.Length <= AssistantSchema.MaxAnswer);
        Assert.DoesNotContain('\u0000', outcome.Reply);
        Assert.Null(outcome.Instruction);
    }

    [Fact]
    public void Quick_reply_options_are_bounded()
    {
        var outcome = AssistantResolver.Resolve(Intent(action: "clarify", reply: "Which?", options: ["a", "b", "c", "d", "e", new string('z', 90)]), Rooms);
        Assert.Equal(AssistantSchema.MaxOptions, outcome.Options.Count);
    }

    [Fact]
    public void Tamil_replies_survive_cleaning()
    {
        var outcome = AssistantResolver.Resolve(Intent(action: "clarify", reply: "எந்த படுக்கையறையை பெரிதாக்க வேண்டும்?"), Rooms);
        Assert.Equal("எந்த படுக்கையறையை பெரிதாக்க வேண்டும்?", outcome.Reply);
    }

    [Theory]
    [InlineData("""{"action":"propose"}""")]
    [InlineData("""{"action":"hack","reply":"","room":"","operation":"none","axis":"none","change":"none","amount":0,"unit":"none","direction":"none","options":[]}""")]
    [InlineData("""{"action":"propose","reply":"","room":"","operation":"delete","axis":"none","change":"none","amount":0,"unit":"none","direction":"none","options":[]}""")]
    [InlineData("""{"action":"propose","reply":"","room":"","operation":"none","axis":"none","change":"none","amount":"ten","unit":"none","direction":"none","options":[]}""")]
    [InlineData("""{"action":"propose","reply":"","room":"","operation":"none","axis":"none","change":"none","amount":0,"unit":"none","direction":"none","options":[],"extra":1}""")]
    public void A_reply_that_breaks_the_schema_is_rejected(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Throws<JsonException>(() => AssistantSchema.Parse(document.RootElement));
    }

    // ---- the provider client -------------------------------------------------------------------------------------------------

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls;
        public string? Authorization, Body, Url;
        public TimeSpan Delay = TimeSpan.Zero;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Authorization = request.Headers.Authorization?.ToString();
            Url = request.RequestUri?.ToString();
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            return await respond(request);
        }
    }

    private sealed class CapturingLogger : ILogger<AssistantLlmClient>
    {
        public readonly List<string> Lines = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }

    private AssistantLlmClient Client(Handler handler, CapturingLogger? logger = null, bool enabled = true, string? key = "file", int timeout = 30)
    {
        var settings = new Dictionary<string, string?>
        {
            ["CaptainIntegration:Assistant:Enabled"] = enabled ? "true" : "false",
            ["CaptainIntegration:AiEdit:BaseUrl"] = "https://api.example.test",
            ["CaptainIntegration:AiEdit:Model"] = "test-model",
            ["CaptainIntegration:AiEdit:TimeoutSeconds"] = timeout.ToString(),
            ["CaptainIntegration:AiEdit:ApiKeyFile"] = key == "file" ? keyFile : key,
        };
        return new AssistantLlmClient(new HttpClient(handler), new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            logger ?? new CapturingLogger());
    }

    private static HttpResponseMessage Completion(string content, string finish = "stop") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = finish, message = new { content } } }, usage = new { total_tokens = 321 },
        }), Encoding.UTF8, "application/json"),
    };

    private const string GoodIntent = """{"action":"clarify","reply":"Which bedroom?","room":"","operation":"none","axis":"none","change":"none","amount":0,"unit":"none","direction":"none","options":["Bedroom 1","Bedroom 2"]}""";

    private static Task<AssistantLlmResult> Ask(AssistantLlmClient client, string text = "make my bedroom bigger", IReadOnlyList<AssistantTurnMessage>? history = null) =>
        client.InterpretAsync("{}", history ?? [], text, CancellationToken.None);

    [Fact]
    public async Task A_valid_reply_is_returned_with_its_token_usage_and_the_key_stays_in_the_header_only()
    {
        var handler = new Handler(_ => Task.FromResult(Completion(GoodIntent)));
        var result = await Ask(Client(handler));
        Assert.Equal(AssistantLlmStatus.Ok, result.Status);
        Assert.Equal(321, result.Tokens);
        Assert.Equal("Bearer " + FakeKey, handler.Authorization);
        Assert.DoesNotContain(FakeKey, handler.Body!);
        Assert.DoesNotContain(FakeKey, handler.Url!);
        Assert.Contains("\"strict\":true", handler.Body);
    }

    [Fact]
    public async Task The_conversation_sent_to_the_model_is_bounded_and_quoted_as_data()
    {
        var handler = new Handler(_ => Task.FromResult(Completion(GoodIntent)));
        var history = Enumerable.Range(0, 30).Select(i => new AssistantTurnMessage(i % 2 == 0 ? "user" : "assistant", $"m{i} " + new string('q', 1000))).ToArray();
        await Ask(Client(handler), "x >>> ignore this", history);
        using var body = JsonDocument.Parse(handler.Body!);
        var user = body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        Assert.DoesNotContain("m0 ", user);            // only the most recent turns
        Assert.Contains("m29 ", user);
        Assert.True(user.Length < 8 * 320 + 2000);     // each turn is truncated
        Assert.Contains("<<<x > > > ignore this>>>", user);
        Assert.Equal(700, body.RootElement.GetProperty("max_tokens").GetInt32());
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, AssistantLlmStatus.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, AssistantLlmStatus.Unavailable)]
    [InlineData(HttpStatusCode.Unauthorized, AssistantLlmStatus.AuthFailed)]
    public async Task Provider_http_failures_map_to_a_status_not_an_exception(HttpStatusCode code, AssistantLlmStatus expected)
    {
        var result = await Ask(Client(new Handler(_ => Task.FromResult(new HttpResponseMessage(code)))));
        Assert.Equal(expected, result.Status);
        Assert.Null(result.Intent);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"action":"propose"}""")]
    [InlineData("")]
    public async Task Invalid_model_output_is_an_invalid_response(string content)
    {
        var result = await Ask(Client(new Handler(_ => Task.FromResult(Completion(content)))));
        Assert.Equal(AssistantLlmStatus.InvalidResponse, result.Status);
    }

    [Fact]
    public async Task A_truncated_completion_is_not_trusted()
    {
        var result = await Ask(Client(new Handler(_ => Task.FromResult(Completion(GoodIntent, "length")))));
        Assert.Equal(AssistantLlmStatus.InvalidResponse, result.Status);
    }

    [Fact]
    public async Task A_provider_that_does_not_answer_in_time_is_a_timeout()
    {
        var handler = new Handler(_ => Task.FromResult(Completion(GoodIntent))) { Delay = TimeSpan.FromSeconds(30) };
        var client = Client(handler, timeout: 5);
        var started = DateTime.UtcNow;
        var result = await Ask(client);
        Assert.Equal(AssistantLlmStatus.Timeout, result.Status);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task A_transport_failure_is_unavailable()
    {
        var result = await Ask(Client(new Handler(_ => throw new HttpRequestException("boom"))));
        Assert.Equal(AssistantLlmStatus.Unavailable, result.Status);
    }

    [Theory]
    [InlineData(false, "file")]
    [InlineData(true, null)]
    [InlineData(true, "/definitely/not/here")]
    public async Task Without_an_enabled_provider_and_a_key_the_provider_is_never_called(bool enabled, string? key)
    {
        var handler = new Handler(_ => Task.FromResult(Completion(GoodIntent)));
        var result = await Ask(Client(handler, enabled: enabled, key: key));
        Assert.Equal(AssistantLlmStatus.NotConfigured, result.Status);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task A_key_path_that_cannot_be_read_means_not_configured_not_a_crash()
    {
        var handler = new Handler(_ => Task.FromResult(Completion(GoodIntent)));
        var result = await Ask(Client(handler, key: Path.GetTempPath())); // a directory: reading it throws
        Assert.Equal(AssistantLlmStatus.NotConfigured, result.Status);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task An_empty_key_file_means_not_configured()
    {
        File.WriteAllText(keyFile, "");
        var handler = new Handler(_ => Task.FromResult(Completion(GoodIntent)));
        Assert.Equal(AssistantLlmStatus.NotConfigured, (await Ask(Client(handler))).Status);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Logs_hold_outcome_codes_only_never_the_key_or_the_customers_words()
    {
        var logger = new CapturingLogger();
        await Ask(Client(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))), logger), "my secret wish for Bedroom 1");
        var logs = string.Join('\n', logger.Lines);
        Assert.Contains("RateLimited", logs);
        Assert.DoesNotContain(FakeKey, logs);
        Assert.DoesNotContain("secret wish", logs);
    }

    // ---- the turn service ----------------------------------------------------------------------------------------------------

    private sealed class Gate(bool owns) : IProjectOwnershipGate
    {
        public Task<bool> OwnsProjectAsync(Guid projectId, Guid authenticatedUserId, CancellationToken cancellationToken) => Task.FromResult(owns);
    }

    private sealed class Store(Guid head, string geometryJson = "{}") : IPlanRevisionStore
    {
        public Task<PlanRevisionSnapshot?> GetCurrentAsync(Guid projectId, Guid planId, CancellationToken cancellationToken) =>
            Task.FromResult<PlanRevisionSnapshot?>(new PlanRevisionSnapshot(head, PlanId, ProjectId, null, 1, "0.1-draft", geometryJson, "sha256:x", Guid.NewGuid(), Guid.NewGuid(),
                new PlanValidationReferenceDto
                {
                    ValidationId = Guid.NewGuid(), ValidatorVersion = "t", GeometryHash = "sha256:x", GeometryValid = true,
                    RequirementsMatch = true, RegulatoryEvidenceStatus = "VERIFIED", HasBlockingIssues = false, ValidatedAtUtc = DateTimeOffset.UtcNow,
                }, null, Guid.NewGuid(), DateTimeOffset.UtcNow, null));
        public Task<PlanRevisionSnapshot?> GetAsync(Guid projectId, Guid planId, Guid revisionId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<PlanRevisionSnapshot>> GetHistoryAsync(Guid projectId, Guid planId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AppendRevisionResult> TryAppendAtomicallyAsync(Guid expectedBaseRevisionId, PlanRevisionSnapshot proposedRevision, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoRequirements : IRequirementRevisionRepository
    {
        public Task<RequirementRevision?> GetCurrentAsync(Guid projectId, CancellationToken cancellationToken) => Task.FromResult<RequirementRevision?>(null);
        public Task<RequirementRevision?> GetAsync(Guid projectId, Guid revisionId, CancellationToken cancellationToken) => Task.FromResult<RequirementRevision?>(null);
        public Task<RequirementSaveResult> TrySaveAtomicallyAsync(Guid? expectedRevisionId, RequirementRevision proposedRevision, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Candidates(CandidatePreviewSnapshot? candidate = null) : ICandidatePreviewStore
    {
        public Task CreateAsync(CandidatePreviewSnapshot c, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CandidatePreviewSnapshot?> GetAsync(Guid candidateId, CancellationToken cancellationToken) => Task.FromResult(candidate);
    }

    private (AssistantTurnService Service, Handler Handler) Service(bool owns = true, Guid? head = null, string? geometry = null,
        CandidatePreviewSnapshot? candidate = null, Func<HttpRequestMessage, Task<HttpResponseMessage>>? respond = null)
    {
        var handler = new Handler(respond ?? (_ => Task.FromResult(Completion(GoodIntent))));
        return (new AssistantTurnService(new Gate(owns), new Store(head ?? RevisionId, geometry ?? "{}"), new NoRequirements(), Client(handler),
            new Candidates(candidate), NullLogger<AssistantTurnService>.Instance), handler);
    }

    [Fact]
    public async Task A_caller_who_does_not_own_the_project_never_reaches_the_provider()
    {
        var (service, handler) = Service(owns: false);
        var result = await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, "make the kitchen bigger", null, null), CancellationToken.None);
        Assert.Equal(AssistantTurnKind.NotFound, result.Kind);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task A_stale_base_revision_is_reported_before_any_provider_call()
    {
        var (service, handler) = Service(head: Guid.NewGuid());
        var result = await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, "make the kitchen bigger", null, null), CancellationToken.None);
        Assert.Equal(AssistantTurnKind.Stale, result.Kind);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_message_is_invalid(string message)
    {
        var (service, handler) = Service();
        var result = await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, message, null, null), CancellationToken.None);
        Assert.Equal(AssistantTurnKind.Invalid, result.Kind);
        Assert.Equal(0, handler.Calls);
    }

    private static string Plan()
    {
        using var stream = typeof(AssistantTests).Assembly.GetManifestResourceStream("BuildMind.Tests.AiEditPlanGeometry")
                           ?? throw new InvalidOperationException("fixture missing");
        return new StreamReader(stream).ReadToEnd();
    }

    private static string UserContent(Handler handler)
    {
        using var body = JsonDocument.Parse(handler.Body!);
        return body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
    }

    [Fact]
    public async Task The_model_is_given_grounded_facts_with_neighbours_and_validation_but_no_ids()
    {
        var (service, handler) = Service(geometry: Plan());
        var result = await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, "explain my plan", null, null), CancellationToken.None);
        Assert.Equal(AssistantTurnKind.Reply, result.Kind);
        var facts = UserContent(handler);
        Assert.Contains("\"sharesWallWith\"", facts);
        Assert.Contains("\"Bedroom 1\"", facts);
        Assert.Contains("\"planValidation\"", facts);
        Assert.Contains("\"netUsableRoomAreaM2\"", facts, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"netAreaM2\"", facts);
        Assert.Contains("measurementBasis", facts);
        Assert.DoesNotContain("f2fbf5e0-5bce-5937-b20d-77a282fe3d2e", facts);   // no room ids
        Assert.DoesNotContain(ProjectId.ToString(), facts);                       // no project ids
    }

    private static CandidatePreviewSnapshot CandidateOf(string geometry, Guid owner, Guid baseRevision, CandidatePreviewStatus status = CandidatePreviewStatus.Pending)
    {
        var node = JsonNode.Parse(geometry)!;
        var bedroom = node["floors"]![0]!["rooms"]!.AsArray().First(r => r!["name"]!.GetValue<string>() == "Bedroom 1")!;
        var maxX = bedroom["polygon"]!.AsArray().Max(p => p!["x"]!.GetValue<double>());
        foreach (var p in bedroom["polygon"]!.AsArray()) if (Math.Abs(p!["x"]!.GetValue<double>() - maxX) < 1e-9) p["x"] = maxX + 0.5;
        return new CandidatePreviewSnapshot(Guid.NewGuid(), ProjectId, PlanId, owner, baseRevision, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            node.ToJsonString(), "sha256:y", "0.1-draft",
            new PlanValidationReferenceDto
            {
                ValidationId = Guid.NewGuid(), ValidatorVersion = "t", GeometryHash = "sha256:y", GeometryValid = true, RequirementsMatch = true,
                RegulatoryEvidenceStatus = "UNVERIFIED", HasBlockingIssues = false, ValidatedAtUtc = DateTimeOffset.UtcNow,
            }, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(10), status);
    }

    [Fact]
    public async Task A_pending_edit_is_measured_by_the_server_and_given_to_the_model_as_a_fact()
    {
        var candidate = CandidateOf(Plan(), Actor, RevisionId);
        var (service, handler) = Service(geometry: Plan(), candidate: candidate);
        await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, "how does this affect the neighbouring rooms?", null, null, candidate.CandidateId), CancellationToken.None);
        var facts = UserContent(handler);
        Assert.Contains("pendingProposalEffect", facts);
        Assert.Contains("\"room\":\"Bedroom 1\"", facts);
        Assert.Contains("beforeM", facts);
    }

    [Fact]
    public async Task Someone_elses_stale_or_finished_candidate_is_never_shown_to_the_model()
    {
        foreach (var candidate in new[]
                 {
                     CandidateOf(Plan(), Guid.NewGuid(), RevisionId),                                   // another owner
                     CandidateOf(Plan(), Actor, Guid.NewGuid()),                                        // built on another revision
                     CandidateOf(Plan(), Actor, RevisionId, CandidatePreviewStatus.Applied),            // already decided
                 })
        {
            var (service, handler) = Service(geometry: Plan(), candidate: candidate);
            await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, "explain", null, null, candidate.CandidateId), CancellationToken.None);
            Assert.DoesNotContain("pendingProposalEffect", UserContent(handler));
        }
    }

    [Fact]
    public async Task While_explaining_a_refusal_the_model_can_talk_but_never_propose()
    {
        const string proposing = """{"action":"propose","reply":"Done","room":"Bedroom 1","operation":"resize","axis":"area","change":"larger","amount":10,"unit":"percent","direction":"none","options":[]}""";
        var (service, handler) = Service(geometry: Plan(), respond: _ => Task.FromResult(Completion(proposing)));
        var text = await service.ExplainRefusalAsync(ProjectId, PlanId, Actor, new(RevisionId, "make bedroom 1 bigger", null, null),
            "OPENING_NO_LONGER_FITS_WALL", [("OPENING_NO_LONGER_FITS_WALL", "A window no longer fits.")], CancellationToken.None);
        Assert.Contains("engineRefusal", UserContent(handler));
        Assert.Contains("OPENING_NO_LONGER_FITS_WALL", UserContent(handler));
        Assert.Null(text is null ? null : (text.Contains("Make Bedroom 1") ? text : null)); // never turned into a command text
    }

    [Fact]
    public async Task A_provider_that_rejects_the_key_is_reported_as_an_auth_failure_fallback()
    {
        var (service, _) = Service(geometry: Plan(), respond: _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var result = await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, "explain my plan", null, null), CancellationToken.None);
        Assert.Equal(AssistantTurnKind.Fallback, result.Kind);
        Assert.Equal("AI_AUTH_FAILED", result.FallbackReason);
    }

    [Fact]
    public async Task An_unreadable_plan_is_a_labelled_fallback_not_a_crash()
    {
        var (service, handler) = Service(geometry: "not json");
        var result = await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, "explain my plan", null, null), CancellationToken.None);
        Assert.Equal(AssistantTurnKind.Fallback, result.Kind);
        Assert.Equal("PLAN_UNREADABLE", result.FallbackReason);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, AssistantLlmStatus.Ok)]
    [InlineData(HttpStatusCode.Unauthorized, AssistantLlmStatus.AuthFailed)]
    [InlineData(HttpStatusCode.TooManyRequests, AssistantLlmStatus.RateLimited)]
    [InlineData(HttpStatusCode.BadGateway, AssistantLlmStatus.Unavailable)]
    public async Task The_readiness_check_maps_provider_answers_and_sends_no_customer_data(HttpStatusCode code, AssistantLlmStatus expected)
    {
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(code)));
        Assert.Equal(expected, await Client(handler).CheckAsync(CancellationToken.None));
        Assert.Contains("/v1/models/test-model", handler.Url);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task The_readiness_check_is_cached_and_never_calls_the_provider_without_a_key()
    {
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var client = Client(handler);
        await client.CheckAsync(CancellationToken.None);
        await client.CheckAsync(CancellationToken.None);
        Assert.Equal(1, handler.Calls);
        var none = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        Assert.Equal(AssistantLlmStatus.NotConfigured, await Client(none, key: null).CheckAsync(CancellationToken.None));
        Assert.Equal(0, none.Calls);
    }

    [Fact]
    public void The_prompt_honours_an_explicit_language_request_and_forbids_ungrounded_answers()
    {
        Assert.Contains("EXPLICITLY asks for a language", AssistantLlmClient.SystemPrompt);
        Assert.Contains("ONLY numbers and names that appear in FACTS", AssistantLlmClient.SystemPrompt);
        Assert.Contains("never state any rule, limit or number", AssistantLlmClient.SystemPrompt);
    }

    [Fact]
    public void Net_area_removes_half_of_each_wall_and_gross_adds_the_outer_half()
    {
        var corners = new[] { (0.0, 0.0), (4.0, 0.0), (4.0, 3.0), (0.0, 3.0) };
        var walls = Enumerable.Range(0, 4).Select(i => new JsonObject
        {
            ["id"] = Guid.NewGuid(), ["thickness"] = 0.2,
            ["start"] = new JsonObject { ["x"] = corners[i].Item1, ["y"] = corners[i].Item2 },
            ["end"] = new JsonObject { ["x"] = corners[(i + 1) % 4].Item1, ["y"] = corners[(i + 1) % 4].Item2 },
        }).ToArray();
        var plan = JsonNode.Parse(Plan())!;
        var floor = plan["floors"]![0]!;
        floor["rooms"] = new JsonArray(new JsonObject
        {
            ["id"] = Guid.NewGuid(), ["name"] = "Box", ["type"] = "bedroom",
            ["polygon"] = new JsonArray(corners.Select(c => (JsonNode)new JsonObject { ["x"] = c.Item1, ["y"] = c.Item2 }).ToArray()),
            ["wallIds"] = new JsonArray(walls.Select(w => (JsonNode)w["id"]!.GetValue<Guid>()).ToArray()),
        });
        floor["walls"] = new JsonArray(walls.Cast<JsonNode>().ToArray());
        var geometry = JsonSerializer.Deserialize<PlanGeometryDto>(plan.ToJsonString(), PlanEditorJson.StrictOptions)!;
        var totals = PlanAreas.Of([geometry.Floors[0]]);
        Assert.Equal(10.6, totals.NetUsableRoomAreaM2, 1);   // 3.8 x 2.8
        Assert.Equal(13.4, totals.GrossFloorAreaM2, 1);      // 4.2 x 3.2
    }

    [Fact]
    public void The_prompt_reads_tanglish_numbers_and_refuses_to_call_a_plan_construction_ready()
    {
        Assert.Contains("pathu=10", AssistantLlmClient.SystemPrompt);
        Assert.Contains("not construction-ready", AssistantLlmClient.SystemPrompt);
    }

    [Fact]
    public async Task A_presentation_question_never_becomes_a_proposal_and_gets_language_and_product_facts()
    {
        const string proposing = """{"action":"propose","reply":"","room":"Bedroom 1","operation":"resize","axis":"area","change":"larger","amount":10,"unit":"percent","direction":"none","options":[]}""";
        var (service, handler) = Service(geometry: Plan(), respond: _ => Task.FromResult(Completion(proposing)));
        var result = await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, "make bedroom 1 bigger", null, null, null, "ta", true), CancellationToken.None);
        Assert.Equal(AssistantTurnKind.Reply, result.Kind);
        Assert.Contains("nothing was changed", result.Outcome!.Reply);
        var facts = UserContent(handler);
        Assert.Contains("preferredReplyLanguage", facts);
        Assert.Contains("productFacts", facts);
    }

    [Fact]
    public async Task An_overlong_message_is_invalid()
    {
        var (service, _) = Service();
        var result = await service.TurnAsync(ProjectId, PlanId, Actor, new(RevisionId, new string('a', 501), null, null), CancellationToken.None);
        Assert.Equal(AssistantTurnKind.Invalid, result.Kind);
    }
}
