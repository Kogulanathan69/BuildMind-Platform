using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Application.Features.PlanEditor.Integration;
using BuildMind.Application.Features.PlanEditor.Versioning;

namespace BuildMind.Infrastructure.CaptainIntegration;

/// <summary>
/// RULE-BASED LOCAL proposal adapter for natural-language plan edits. This is NOT an LLM and must never be presented
/// as one (the API labels results <c>RULE_BASED_LOCAL</c>). It parses a small deterministic English grammar into
/// exactly one bounded structured command; the existing M3 orchestration then previews it in Python, validates it on
/// the server and stores a candidate that the customer must explicitly apply. Nothing leaves the host and nothing
/// from the instruction text is copied into the command except bounded numbers.
/// Grammar (all optional words in brackets):
///   make|enlarge|shrink|resize [the] &lt;room&gt; larger|bigger|smaller|more spacious [by N%]
///   make|enlarge|shrink|resize [the] &lt;room&gt; wider|narrower|longer|shorter|deeper [by N m|cm|mm|%]
///   increase|extend|grow|expand|decrease|reduce|shrink [the] &lt;room&gt; width|depth|length by N m|cm|mm|%
///   widen|narrow|deepen|lengthen|shorten [the] &lt;room&gt; by N m|cm|mm|%
///   move [the] &lt;room&gt; north|south|east|west|up|down|left|right by N m
/// A resize may end with "toward the east|west|north|south" to say which wall moves. Every command carries the
/// <c>adjustAdjacent</c> neighbour policy: in a connected plan almost every room shares a wall, and the planner
/// refuses to touch shared walls without it. The planner still rejects any result that overlaps, leaves the land,
/// strands a door or window, or fails validation.
/// </summary>
internal sealed partial class RuleBasedAiEditProposalPort(IPlanRevisionStore revisions) : IAiEditProposalPort
{
    public const string Source = "RULE_BASED_LOCAL";
    private const string NeighbourPolicy = "adjustAdjacent";
    private const double MinMetres = 0.05, MaxMetres = 5, MinPercent = 1, MaxPercent = 50, DefaultAreaPercent = 10, DefaultMetres = 0.5;
    private const string Supported =
        "Supported: 'make Bedroom 1 bigger', 'increase the kitchen width by 5%', 'reduce Bathroom 2 depth by 0.1 metres', " +
        "'make the living room more spacious', 'move the bathroom east by 1 m'.";

    private const string Amount = @"(?:\s+by\s+(?<n>\d+(?:\.\d+)?)\s*(?<unit>%|percent|per cent|m|metres?|meters?|cm|centimetres?|centimeters?|mm|millimetres?|millimeters?))?";
    private const string Toward = @"(?:\s+(?:toward|towards|to)\s+(?:the\s+)?(?<toward>(?:north|south|east|west)(?:[\s-]*(?:north|south|east|west))?))?";
    private const string RoomWords = @"[a-z0-9 ]{2,40}?";

    [GeneratedRegex(@"^(?:please\s+)?(?:make|enlarge|shrink|resize)\s+(?:the\s+)?(?<room>" + RoomWords + @")\s+(?<dir>larger|bigger|smaller|wider|narrower|longer|shorter|deeper|more spacious|roomier|more roomy)" + Amount + Toward + @"\.?$")]
    private static partial Regex Resize();

    [GeneratedRegex(@"^(?:please\s+)?(?<verb>increase|extend|grow|expand|enlarge|decrease|reduce|shrink|cut|trim)\s+(?:the\s+)?(?:(?<dim>width|depth|length)\s+of\s+(?:the\s+)?(?<room>" + RoomWords + @")|(?<room2>" + RoomWords + @")(?:'s)?\s+(?<dim2>width|depth|length))" + Amount + Toward + @"\.?$")]
    private static partial Regex Dimension();

    [GeneratedRegex(@"^(?:please\s+)?(?<verb>widen|narrow|deepen|lengthen|shorten)\s+(?:the\s+)?(?<room>" + RoomWords + @")" + Amount + Toward + @"\.?$")]
    private static partial Regex AxisVerb();

    [GeneratedRegex(@"^(?:please\s+)?move\s+(?:the\s+)?(?<room>" + RoomWords + @")\s+(?<dir>north|south|east|west|up|down|left|right)\s+by\s+(?<n>\d+(?:\.\d+)?)\s*(?:m|metres|meters)\.?$")]
    private static partial Regex Move();

    private enum Axis { Both, Width, Depth }

    public async Task<AiEditProposal> ProposeAsync(Guid projectId, Guid planId, Guid baseRevisionId, string customerInstruction, string correlationId,
        CancellationToken cancellationToken)
    {
        var text = Regex.Replace((customerInstruction ?? "").Trim().ToLowerInvariant(), @"\s+", " ");
        if (text.Length is 0 or > 300) return Reject("INSTRUCTION_NOT_SUPPORTED", "Instruction is empty or too long.");
        var head = await revisions.GetCurrentAsync(projectId, planId, cancellationToken).ConfigureAwait(false);
        if (head is null || head.RevisionId != baseRevisionId) return Reject("STALE_BASE_REVISION", "The plan has changed; reload it first.");
        var geometry = JsonSerializer.Deserialize<PlanGeometryDto>(head.GeometryJson, PlanEditorJson.StrictOptions);
        if (geometry is null) return Reject("PLAN_UNREADABLE", "The plan could not be read.");

        var move = Move().Match(text);
        if (move.Success) return ProposeMove(geometry, move);

        string phrase;
        bool grow;
        Axis axis;
        var legacy = false;
        var resize = Resize().Match(text);
        var dimension = resize.Success ? Match.Empty : Dimension().Match(text);
        var axisVerb = resize.Success || dimension.Success ? Match.Empty : AxisVerb().Match(text);
        if (!resize.Success && !dimension.Success && !axisVerb.Success) return Reject("INSTRUCTION_NOT_SUPPORTED", Supported);
        Match match;
        if (resize.Success)
        {
            match = resize;
            phrase = match.Groups["room"].Value.Trim();
            var dir = match.Groups["dir"].Value;
            legacy = true;
            (grow, axis) = dir switch
            {
                "larger" or "bigger" or "more spacious" or "roomier" or "more roomy" => (true, Axis.Both),
                "smaller" => (false, Axis.Both),
                "wider" => (true, Axis.Width),
                "narrower" => (false, Axis.Width),
                "longer" or "deeper" => (true, Axis.Depth),
                _ => (false, Axis.Depth), // shorter
            };
        }
        else if (dimension.Success)
        {
            match = dimension;
            phrase = (match.Groups["room"].Success ? match.Groups["room"].Value : match.Groups["room2"].Value).Trim();
            var dim = match.Groups["dim"].Success ? match.Groups["dim"].Value : match.Groups["dim2"].Value;
            grow = match.Groups["verb"].Value is "increase" or "extend" or "grow" or "expand" or "enlarge";
            axis = dim == "width" ? Axis.Width : Axis.Depth;
        }
        else
        {
            match = axisVerb;
            phrase = match.Groups["room"].Value.Trim();
            var verb = match.Groups["verb"].Value;
            grow = verb is "widen" or "deepen" or "lengthen";
            axis = verb is "widen" or "narrow" ? Axis.Width : Axis.Depth;
        }

        var target = FindRoom(geometry, phrase);
        if (target.Error is { } error) return Reject(error, target.Message!);
        var (floor, room) = (target.Floor!, target.Room!);
        var xs = room.Polygon.Select(p => p.X).ToArray();
        var ys = room.Polygon.Select(p => p.Y).ToArray();
        double minX = xs.Min(), maxX = xs.Max(), minY = ys.Min(), maxY = ys.Max();
        double width = maxX - minX, depth = maxY - minY;

        double? n = match.Groups["n"].Success ? double.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture) : null;
        var unit = match.Groups["unit"].Value;
        var isPercent = unit is "%" or "percent" or "per cent";
        double? metres = n is null || isPercent ? null : n * UnitToMetres(unit);

        double scaleX = 1, scaleY = 1;
        if (axis == Axis.Both)
        {
            if (n is not null && !isPercent)
                return Reject("INSTRUCTION_NOT_SUPPORTED",
                    $"Say which side to change when you give a length, for example 'increase the {room.Name.ToLowerInvariant()} width by {n.Value.ToString(CultureInfo.InvariantCulture)} {unit}'.");
            var percent = n ?? DefaultAreaPercent;
            if (percent is < MinPercent or > MaxPercent) return Reject("AMOUNT_OUT_OF_RANGE", "Size changes must be 1–50%.");
            scaleX = scaleY = Math.Sqrt(1 + (grow ? percent : -percent) / 100);
        }
        else
        {
            if (n is null && !legacy)
                return Reject("AMOUNT_REQUIRED", $"By how much should the {(axis == Axis.Width ? "width" : "depth")} of {room.Name} change? For example '5%' or '0.3 m'.");
            double scale;
            if (isPercent)
            {
                if (n is < MinPercent or > MaxPercent) return Reject("AMOUNT_OUT_OF_RANGE", "Width and depth changes must be 1–50%.");
                scale = 1 + (grow ? n!.Value : -n!.Value) / 100;
            }
            else
            {
                var m = metres ?? DefaultMetres;
                if (m is < MinMetres or > MaxMetres) return Reject("AMOUNT_OUT_OF_RANGE", "Width and depth changes must be between 0.05 m and 5 m.");
                var along = axis == Axis.Width ? width : depth;
                scale = (along + (grow ? m : -m)) / along;
                if (scale <= 0.2) return Reject("AMOUNT_OUT_OF_RANGE", "The room would become too small.");
            }
            if (axis == Axis.Width) scaleX = scale; else scaleY = scale;
        }

        // Which wall stays put. Growing toward a side keeps the opposite wall fixed; shrinking toward a side keeps that wall fixed.
        double anchorX = minX, anchorY = minY;
        if (match.Groups["toward"].Success)
        {
            var words = Regex.Matches(match.Groups["toward"].Value, "north|south|east|west").Select(w => w.Value).ToArray();
            bool east = words.Contains("east"), west = words.Contains("west"), north = words.Contains("north"), south = words.Contains("south");
            if ((east && west) || (north && south) || words.Length != words.Distinct().Count()
                || (axis == Axis.Width && (north || south)) || (axis == Axis.Depth && (east || west)))
                return Reject("DIRECTION_NOT_APPLICABLE",
                    axis == Axis.Width ? "A width change moves the east or west wall; say 'toward the east' or 'toward the west'."
                    : axis == Axis.Depth ? "A depth change moves the north or south wall; say 'toward the north' or 'toward the south'."
                    : "Name one direction on each axis, for example 'toward the north east'.");
            if (east) anchorX = grow ? minX : maxX;
            if (west) anchorX = grow ? maxX : minX;
            if (north) anchorY = grow ? minY : maxY;
            if (south) anchorY = grow ? maxY : minY;
        }

        return Proposed(PlanEditCommandTypes.ResizeRoom, floor, room,
            new { scaleX = Math.Round(scaleX, 6), scaleY = Math.Round(scaleY, 6), anchorX, anchorY, neighborPolicy = NeighbourPolicy });
    }

    private static AiEditProposal ProposeMove(PlanGeometryDto geometry, Match move)
    {
        var target = FindRoom(geometry, move.Groups["room"].Value.Trim());
        if (target.Error is { } error) return Reject(error, target.Message!);
        var metres = double.Parse(move.Groups["n"].Value, CultureInfo.InvariantCulture);
        if (metres is < 0.1 or > MaxMetres) return Reject("AMOUNT_OUT_OF_RANGE", "Moves must be 0.1–5 m.");
        var (dx, dy) = move.Groups["dir"].Value switch
        {
            "east" or "right" => (metres, 0.0), "west" or "left" => (-metres, 0.0), "north" or "up" => (0.0, metres), _ => (0.0, -metres),
        };
        return Proposed(PlanEditCommandTypes.MoveRoom, target.Floor!, target.Room!, new { deltaX = dx, deltaY = dy, neighborPolicy = NeighbourPolicy });
    }

    private static double UnitToMetres(string unit) => unit.StartsWith("mm", StringComparison.Ordinal) || unit.StartsWith("millimet", StringComparison.Ordinal) ? 0.001
        : unit.StartsWith("cm", StringComparison.Ordinal) || unit.StartsWith("centimet", StringComparison.Ordinal) ? 0.01 : 1.0;

    private static AiEditProposal Proposed(string type, FloorDto floor, RoomDto room, object payload)
    {
        var command = new PlanEditCommandDto
        {
            CommandId = Guid.NewGuid(), CommandType = type, FloorId = floor.Id, TargetId = room.Id,
            Payload = JsonSerializer.SerializeToElement(payload),
        };
        return new AiEditProposal(AiEditProposalStatus.Proposed, [command],
            [new PlanEditDiagnosticDto { Code = Source, Message = "Proposed by the local rule-based parser (not an AI model). Review before applying.", Severity = "INFO" }]);
    }

    private static (FloorDto? Floor, RoomDto? Room, string? Error, string? Message) FindRoom(PlanGeometryDto geometry, string phrase)
    {
        var rooms = geometry.Floors.SelectMany(f => f.Rooms.Select(r => (Floor: f, Room: r))).ToArray();
        static string Norm(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
        var key = Norm(phrase);
        var byName = rooms.Where(x => Norm(x.Room.Name) == key).ToArray();
        if (byName.Length == 1) return (byName[0].Floor, byName[0].Room, null, null);
        var matches = byName.Length > 1 ? byName
            : rooms.Where(x => Norm(x.Room.Type) == key || Norm(x.Room.Type) == key.TrimEnd('s')).ToArray();
        if (matches.Length == 1) return (matches[0].Floor, matches[0].Room, null, null);
        if (matches.Length == 0)
            return (null, null, "TARGET_NOT_FOUND", $"No room is called '{phrase}'. Rooms in this plan: {string.Join(", ", rooms.Select(x => x.Room.Name))}.");
        return (null, null, "AMBIGUOUS_TARGET", $"'{phrase}' matches more than one room: {string.Join(", ", matches.Select(x => x.Room.Name))}. Say which one.");
    }

    private static AiEditProposal Reject(string code, string message) =>
        new(AiEditProposalStatus.Rejected, [], [new PlanEditDiagnosticDto { Code = code, Message = message, Severity = "ERROR" }]);
}
