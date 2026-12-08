using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BuildMind.Infrastructure.CaptainIntegration.Assistant;

public sealed record AssistantRoom(string Name, string Type, double WidthM, double DepthM, bool Selected);

public sealed record AssistantTurnMessage(string Role, string Text);

public sealed record AssistantOption(string Label, string Send);

/// <summary>What the language model understood. Untrusted until <see cref="AssistantResolver"/> has validated it.</summary>
public sealed record AssistantIntent(
    string Action, string Reply, string Room, string Operation, string Axis, string Change,
    double Amount, string Unit, string Direction, IReadOnlyList<string> Options);

public enum AssistantOutcomeKind { Clarify, Answer, Decline, Propose }

/// <summary>
/// The validated result of one turn. For <see cref="AssistantOutcomeKind.Propose"/>, <see cref="Instruction"/> is a
/// canonical sentence rendered by the server from allowlisted fields and a room name that exists in the plan; it is
/// the only text that reaches the existing refinement engine.
/// </summary>
public sealed record AssistantOutcome(
    AssistantOutcomeKind Kind, string Reply, IReadOnlyList<AssistantOption> Options,
    string? Instruction = null, string? RoomName = null);

/// <summary>Strict schema for the model's reply, and the server-side re-check of it (never trust constrained decoding alone).</summary>
public static class AssistantSchema
{
    public const int MaxReply = 400, MaxAnswer = 1500, MaxOptions = 4, MaxOption = 60;
    private static readonly string[] Keys = ["action", "reply", "room", "operation", "axis", "change", "amount", "unit", "direction", "options"];

    public static readonly JsonObject Json = JsonNode.Parse("""
    {"type":"object","additionalProperties":false,
     "required":["action","reply","room","operation","axis","change","amount","unit","direction","options"],
     "properties":{
      "action":{"type":"string","enum":["clarify","propose","answer","decline"]},
      "reply":{"type":"string"},
      "room":{"type":"string"},
      "operation":{"type":"string","enum":["resize","move","none"]},
      "axis":{"type":"string","enum":["area","width","depth","none"]},
      "change":{"type":"string","enum":["larger","smaller","none"]},
      "amount":{"type":"number"},
      "unit":{"type":"string","enum":["percent","m","none"]},
      "direction":{"type":"string","enum":["north","south","east","west","none"]},
      "options":{"type":"array","items":{"type":"string"}}}}
    """)!.AsObject();

    private static readonly Dictionary<string, string[]> Enums = new()
    {
        ["action"] = ["clarify", "propose", "answer", "decline"],
        ["operation"] = ["resize", "move", "none"],
        ["axis"] = ["area", "width", "depth", "none"],
        ["change"] = ["larger", "smaller", "none"],
        ["unit"] = ["percent", "m", "none"],
        ["direction"] = ["north", "south", "east", "west", "none"],
    };

    /// <summary>Exact key set, allowlisted enums, finite number, bounded strings. Anything else is a schema violation.</summary>
    public static AssistantIntent Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || e.EnumerateObject().Count() != Keys.Length || Keys.Any(k => !e.TryGetProperty(k, out _)))
            throw new JsonException("schema violation");
        string S(string k) => e.GetProperty(k).ValueKind == JsonValueKind.String ? e.GetProperty(k).GetString()! : throw new JsonException("schema violation");
        foreach (var (key, allowed) in Enums)
            if (!allowed.Contains(S(key))) throw new JsonException("schema violation");
        var amount = e.GetProperty("amount");
        if (amount.ValueKind != JsonValueKind.Number || !amount.TryGetDouble(out var n) || !double.IsFinite(n))
            throw new JsonException("schema violation");
        var options = e.GetProperty("options");
        if (options.ValueKind != JsonValueKind.Array || options.GetArrayLength() > 12 || options.EnumerateArray().Any(o => o.ValueKind != JsonValueKind.String))
            throw new JsonException("schema violation");
        if (S("reply").Length > 6000 || S("room").Length > 80) throw new JsonException("schema violation");
        return new AssistantIntent(S("action"), S("reply"), S("room"), S("operation"), S("axis"), S("change"), n, S("unit"), S("direction"),
            options.EnumerateArray().Select(o => o.GetString()!).ToArray());
    }
}

/// <summary>
/// Turns the model's untrusted intent into a validated outcome. The model can only choose among allowlisted values
/// and name a room; the server checks the room exists and is unambiguous, bounds every number, and renders the
/// canonical instruction itself. Nothing the model writes in free text can become a command.
/// </summary>
public static class AssistantResolver
{
    public const double MinMetres = 0.05, MaxMetres = 5, MinMoveMetres = 0.1, MinPercent = 1, MaxPercent = 50;

    public static AssistantOutcome Resolve(AssistantIntent intent, IReadOnlyList<AssistantRoom> rooms)
    {
        var reply = Clean(intent.Reply, intent.Action == "answer" ? AssistantSchema.MaxAnswer : AssistantSchema.MaxReply);
        var options = intent.Options.Select(o => Clean(o, AssistantSchema.MaxOption)).Where(o => o.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(AssistantSchema.MaxOptions).Select(o => new AssistantOption(o, o)).ToArray();
        switch (intent.Action)
        {
            case "answer":
                return new(AssistantOutcomeKind.Answer, reply.Length > 0 ? reply : Generic, options);
            case "decline":
                return new(AssistantOutcomeKind.Decline, reply.Length > 0 ? reply : Unsupported, options);
            case "clarify":
                return new(AssistantOutcomeKind.Clarify, reply.Length > 0 ? reply : "Could you tell me a little more about the change you want?", options);
        }

        // action = propose: every field is checked here, whatever the model's reply text says.
        var matches = rooms.Where(r => Norm(r.Name) == Norm(intent.Room)).ToArray();
        if (Norm(intent.Room).Length == 0 || matches.Length != 1)
            return RoomQuestion(rooms, matches.Length > 1);
        var room = matches[0];

        if (intent.Operation == "move") return ResolveMove(intent, room);
        if (intent.Operation != "resize") return new(AssistantOutcomeKind.Decline, Unsupported, []);

        if (intent.Axis == "none")
            return new(AssistantOutcomeKind.Clarify, $"Should the change apply to {room.Name}'s floor area, its width, or its depth?",
                [new("Floor area", "Change the floor area"), new("Width only", "Change the width only"), new("Depth only", "Change the depth only")]);
        if (intent.Change == "none")
            return new(AssistantOutcomeKind.Clarify, $"Would you like {room.Name} to be larger or smaller?",
                [new("Larger", "Make it larger"), new("Smaller", "Make it smaller")]);
        if (intent.Unit == "none" || !(intent.Amount > 0))
            return new(AssistantOutcomeKind.Clarify, $"How much should {room.Name} change? For example 10% or 0.5 metres.", AmountChips(intent.Axis));
        if (intent.Axis == "area" && intent.Unit != "percent")
            return new(AssistantOutcomeKind.Clarify, "I change the whole floor area by a percentage. Would you like a percentage, or to change the width or depth by metres instead?",
                [new("A percentage", "Use a percentage"), new("Width in metres", "Change the width by metres"), new("Depth in metres", "Change the depth by metres")]);
        if (intent.Unit == "percent" && (intent.Amount < MinPercent || intent.Amount > MaxPercent))
            return new(AssistantOutcomeKind.Clarify, $"I can change a room by {MinPercent:0}% to {MaxPercent:0}% at a time. What percentage would you like?", AmountChips(intent.Axis));
        if (intent.Unit == "m" && (intent.Amount < MinMetres || intent.Amount > MaxMetres))
            return new(AssistantOutcomeKind.Clarify, $"I can change a dimension by {MinMetres:0.##} to {MaxMetres:0.##} metres at a time. How much would you like?", AmountChips(intent.Axis));

        var amount = Number(intent.Amount) + (intent.Unit == "percent" ? "%" : " metres");
        var bigger = intent.Change == "larger";
        var instruction = intent.Axis == "area"
            ? $"Make {room.Name} {(bigger ? "larger" : "smaller")} by {amount}"
            : $"{(bigger ? "Increase" : "Reduce")} the {intent.Axis} of {room.Name} by {amount}";
        var what = intent.Axis == "area" ? "floor area" : intent.Axis;
        return new(AssistantOutcomeKind.Propose, $"{(bigger ? "Enlarging" : "Reducing")} {room.Name}'s {what} by {amount}.", [], instruction, room.Name);
    }

    private static AssistantOutcome ResolveMove(AssistantIntent intent, AssistantRoom room)
    {
        if (intent.Direction == "none")
            return new(AssistantOutcomeKind.Clarify, $"Which way should {room.Name} move?",
                [new("North", "Move it north"), new("South", "Move it south"), new("East", "Move it east"), new("West", "Move it west")]);
        if (intent.Unit != "m" || !(intent.Amount >= MinMoveMetres && intent.Amount <= MaxMetres))
            return new(AssistantOutcomeKind.Clarify, $"How far should {room.Name} move? I can move a room {MinMoveMetres:0.#} to {MaxMetres:0.#} metres at a time.",
                [new("0.5 metres", "0.5 metres"), new("1 metre", "1 metre")]);
        var amount = Number(intent.Amount) + " metres";
        return new(AssistantOutcomeKind.Propose, $"Moving {room.Name} {intent.Direction} by {amount}.", [], $"Move {room.Name} {intent.Direction} by {amount}", room.Name);
    }

    private static AssistantOutcome RoomQuestion(IReadOnlyList<AssistantRoom> rooms, bool ambiguous) => new(AssistantOutcomeKind.Clarify,
        ambiguous ? "More than one room has that name. Which one do you mean?" : "Which room would you like to change?",
        rooms.Take(AssistantSchema.MaxOptions + 2).Select(r => new AssistantOption(r.Name, r.Name)).ToArray());

    private static IReadOnlyList<AssistantOption> AmountChips(string axis) => axis == "area"
        ? [new("5%", "5 percent"), new("10%", "10 percent"), new("20%", "20 percent")]
        : [new("5%", "5 percent"), new("10%", "10 percent"), new("0.5 metres", "0.5 metres")];

    public const string Unsupported = "I can resize a room (its floor area, width or depth) or move it. For anything else, use the Edit the plan tools.";
    private const string Generic = "I can resize or move a room for you. What would you like to change?";

    private static string Norm(string? s) => new((s ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string Number(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Plain text only: control characters removed, whitespace collapsed, length bounded.</summary>
    public static string Clean(string? text, int max)
    {
        var sb = new StringBuilder();
        var space = false;
        foreach (var c in text ?? "")
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c)) { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
            if (sb.Length >= max) break;
        }
        return sb.ToString().Trim();
    }
}
