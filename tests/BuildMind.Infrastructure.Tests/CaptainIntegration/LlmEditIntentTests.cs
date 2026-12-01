using System.Text.Json;
using BuildMind.Application.Features.PlanEditor.Contracts;
using BuildMind.Infrastructure.CaptainIntegration;

namespace BuildMind.Infrastructure.Tests.CaptainIntegration;

/// <summary>Server-side half of the LLM pipeline: schema re-validation and bounded intent → command mapping.</summary>
public sealed class LlmEditIntentTests
{
    private static readonly Guid Floor = Guid.NewGuid(), Kitchen = Guid.NewGuid(), Bed1 = Guid.NewGuid(), Bed2 = Guid.NewGuid();
    private static readonly Guid KitchenNorth = Guid.NewGuid(), Door = Guid.NewGuid();

    private static FloorDto Plan()
    {
        RoomDto Room(Guid id, string name, string type, double x0, double y0, double x1, double y1, params Guid[] walls) => new()
        {
            Id = id, Name = name, Type = type, WallIds = walls,
            Polygon = [new() { X = x0, Y = y0 }, new() { X = x1, Y = y0 }, new() { X = x1, Y = y1 }, new() { X = x0, Y = y1 }],
        };
        WallDto Wall(Guid id, double x0, double y0, double x1, double y1) =>
            new() { Id = id, Start = new() { X = x0, Y = y0 }, End = new() { X = x1, Y = y1 }, Thickness = 0.1 };
        return new FloorDto
        {
            Id = Floor, Level = 0,
            Rooms = [Room(Kitchen, "Kitchen 1", "kitchen", 0, 0, 4, 3, KitchenNorth), Room(Bed1, "Bedroom 1", "bedroom", 4, 0, 8, 3),
                     Room(Bed2, "Bedroom 2", "bedroom", 8, 0, 12, 3)],
            Walls = [Wall(KitchenNorth, 4, 3, 0, 3)],
            Openings = [new OpeningDto { Id = Door, Type = "door", WallId = KitchenNorth, Offset = 1, Width = 0.9 }],
        };
    }

    private static JsonElement Intent(string commandType, string room = "", double amount = 0, string unit = "none", string direction = "none",
        string axis = "none", string openingRef = "", string openingType = "none", string decision = "propose",
        string? resizeMode = null) =>
        JsonSerializer.SerializeToElement(new
        {
            decision, commandType, room, amount, unit, direction,
            axis = commandType == "resizeRoom" && unit == "percent" && axis == "none" ? "both" : axis,
            openingRef, openingType,
            resizeMode = resizeMode ?? (commandType == "resizeRoom" ? "relative" : "none")
        });

    private static PlanEditCommandDto? Map(JsonElement intent)
    {
        var floor = Plan();
        return OpenAiCompatibleEditProposalPort.ToCommand(intent, floor, [("D1", floor.Openings[0])]);
    }

    [Fact]
    public void Valid_intents_map_to_one_bounded_server_computed_command()
    {
        var resize = Map(Intent("resizeRoom", "kitchen", 10, "percent", "larger"))!;
        Assert.Equal((PlanEditCommandTypes.ResizeRoom, Kitchen), (resize.CommandType, resize.TargetId));
        Assert.Equal(0, resize.Payload.GetProperty("anchorX").GetDouble());
        var move = Map(Intent("moveRoom", "Bedroom 2", 1, "m", "east"))!;
        Assert.Equal(1, move.Payload.GetProperty("deltaX").GetDouble());
        var add = Map(Intent("addOpening", "kitchen", 0, "none", "north", openingType: "window"))!;
        Assert.Equal(KitchenNorth, add.Payload.GetProperty("opening").GetProperty("wallId").GetGuid());
        Assert.Equal(Door, Map(Intent("removeOpening", openingRef: "d1"))!.TargetId);
        Assert.Equal(1.5, Map(Intent("moveOpening", amount: 0.5, unit: "m", direction: "west", openingRef: "D1"))!.Payload.GetProperty("offset").GetDouble());
    }

    [Theory]
    [InlineData("resizeRoom", "bedroom", 10, "percent", "larger")]   // ambiguous: two bedrooms
    [InlineData("resizeRoom", "garage", 10, "percent", "larger")]    // unknown room
    [InlineData("resizeRoom", "kitchen", 90, "percent", "larger")]   // out of bounds
    [InlineData("moveRoom", "kitchen", 50, "m", "east")]             // out of bounds
    [InlineData("moveRoom", "kitchen", 1, "percent", "east")]        // wrong unit
    public void Unsafe_or_ambiguous_intents_produce_no_command(string type, string room, double amount, string unit, string direction) =>
        Assert.Null(Map(Intent(type, room, amount, unit, direction)));

    [Fact]
    public void Model_rejection_and_unknown_opening_refs_produce_no_command()
    {
        Assert.Null(Map(Intent("resizeRoom", "kitchen", 10, "percent", "larger", decision: "reject")));
        Assert.Null(Map(Intent("removeOpening", openingRef: "W9")));
        Assert.Null(Map(Intent("none")));
    }

    [Theory]
    [InlineData("""{"decision":"propose"}""")]                                                          // missing fields
    [InlineData("""{"decision":"propose","commandType":"dropTable","room":"","amount":0,"unit":"none","direction":"none","axis":"none","openingRef":"","openingType":"none","resizeMode":"none"}""")]
    [InlineData("""{"decision":"propose","commandType":"moveRoom","room":"x","amount":"1","unit":"m","direction":"east","axis":"none","openingRef":"","openingType":"none","resizeMode":"none"}""")]
    [InlineData("""{"decision":"propose","commandType":"moveRoom","room":"x","amount":1,"unit":"m","direction":"east","axis":"none","openingRef":"","openingType":"none","resizeMode":"none","sql":"x"}""")]
    public void Schema_violations_are_rejected_server_side(string json) =>
        Assert.Throws<JsonException>(() => OpenAiCompatibleEditProposalPort.ValidateSchema(JsonDocument.Parse(json).RootElement));


    [Theory]
    [InlineData("absolute", 4.5, "m", "none", "width", 4.5, 3.0)]
    [InlineData("relative", 0.5, "m", "larger", "width", 4.5, 3.0)]
    [InlineData("absolute", 3.5, "m", "none", "width", 3.5, 3.0)]
    [InlineData("relative", 0.5, "m", "smaller", "width", 3.5, 3.0)]
    [InlineData("absolute", 3.5, "m", "none", "depth", 4.0, 3.5)]
    [InlineData("relative", 10, "percent", "larger", "width", 4.4, 3.0)]
    [InlineData("relative", 10, "percent", "smaller", "width", 3.6, 3.0)]
    [InlineData("relative", 10, "percent", "larger", "depth", 4.0, 3.3)]
    public void Resize_intent_produces_exact_requested_dimensions(
        string mode, double amount, string unit, string direction,
        string axis, double expectedWidth, double expectedDepth)
    {
        var intent = Intent("resizeRoom", "Bedroom 1", amount, unit,
            direction, axis, resizeMode: mode);
        OpenAiCompatibleEditProposalPort.ValidateSchema(intent);
        var command = Map(intent);
        Assert.NotNull(command);
        Assert.Equal(Bed1, command.TargetId);
        var width = 4.0 * command.Payload.GetProperty("scaleX").GetDouble();
        var depth = 3.0 * command.Payload.GetProperty("scaleY").GetDouble();
        Assert.InRange(Math.Abs(width - expectedWidth), 0, 0.00001);
        Assert.InRange(Math.Abs(depth - expectedDepth), 0, 0.00001);
    }

    [Fact]
    public void Whole_room_percentage_preserves_area_semantics()
    {
        var command = Map(Intent("resizeRoom", "Bedroom 1", 10,
            "percent", "larger", "both", resizeMode: "relative"));
        Assert.NotNull(command);
        var area = 12.0 * command.Payload.GetProperty("scaleX").GetDouble()
                        * command.Payload.GetProperty("scaleY").GetDouble();
        Assert.InRange(Math.Abs(area - 13.2), 0, 0.0001);
    }

    [Theory]
    [InlineData("absolute", -1, "m", "none", "width")]
    [InlineData("absolute", 0, "m", "none", "width")]
    [InlineData("absolute", 20, "m", "none", "width")]
    [InlineData("absolute", 4.5, "m", "larger", "width")]
    [InlineData("absolute", 10, "percent", "none", "width")]
    [InlineData("relative", 5, "m", "smaller", "width")]
    [InlineData("relative", 51, "percent", "larger", "width")]
    [InlineData("none", 4.5, "m", "none", "width")]
    [InlineData("unknown", 4.5, "m", "none", "width")]
    public void Invalid_resize_intents_are_rejected(
        string mode, double amount, string unit, string direction, string axis)
    {
        Assert.Null(Map(Intent("resizeRoom", "Bedroom 1", amount,
            unit, direction, axis, resizeMode: mode)));
    }

    [Fact]
    public void Schema_rejects_unknown_resize_mode()
    {
        var intent = Intent("resizeRoom", "Bedroom 1", 4.5,
            "m", "none", "width", resizeMode: "unknown");
        Assert.Throws<JsonException>(() =>
            OpenAiCompatibleEditProposalPort.ValidateSchema(intent));
    }


    [Theory]
    [InlineData("Increase the width of Bedroom 1 to 3.5 metres.", "absolute", 3.5, "none", "width", true)]
    [InlineData("Increase the width of Bedroom 1 to 3.5 metres.", "relative", 3.5, "larger", "width", false)]
    [InlineData("Set Bedroom 1 width to 3.5m", "absolute", 4.5, "none", "width", false)]
    [InlineData("Set Bedroom 1 width to 3.5m", "absolute", 3.5, "none", "depth", false)]
    [InlineData("Set Bedroom 1 width to 3.5m", "absolute", 3.5, "larger", "width", false)]
    [InlineData("Increase Bedroom 1 width by 0.5m", "relative", 0.5, "larger", "width", true)]
    [InlineData("Increase Bedroom 1 width by 0.5m", "relative", 0.5, "smaller", "width", false)]
    [InlineData("Increase Bedroom 1 width by 0.5m", "absolute", 0.5, "none", "width", false)]
    [InlineData("Reduce Bedroom 1 width by 0.5m", "relative", 0.5, "smaller", "width", true)]
    [InlineData("Reduce Bedroom 1 width by 0.5m", "relative", 0.5, "larger", "width", false)]
    [InlineData("Set Bedroom 1 depth to 3.5 meters", "absolute", 3.5, "none", "depth", true)]
    [InlineData("Set Bedroom 1 width to 3.5m and depth to 4m", "absolute", 3.5, "none", "width", false)]
    [InlineData("Change Bedroom 1 width by 0.5m", "relative", 0.5, "larger", "width", false)]
    [InlineData("Increase Bedroom 1 width by 0m", "relative", 0, "larger", "width", false)]
    public void Explicit_resize_instruction_must_match_model_intent(
        string instruction, string mode, double amount,
        string direction, string axis, bool expected)
    {
        var intent = Intent("resizeRoom", "Bedroom 1", amount,
            "m", direction, axis, resizeMode: mode);

        Assert.Equal(expected,
            OpenAiCompatibleEditProposalPort.ResizeInstructionMatchesIntent(
                instruction, intent));
    }

    [Fact]
    public void Explicit_resize_instruction_rejects_wrong_command_type()
    {
        var intent = Intent("moveRoom", "Bedroom 1", 3.5, "m", "east");

        Assert.False(
            OpenAiCompatibleEditProposalPort.ResizeInstructionMatchesIntent(
                "Set Bedroom 1 width to 3.5m", intent));
    }

    [Fact]
    public void Non_resize_instruction_preserves_existing_move_behavior()
    {
        var intent = Intent("moveRoom", "Bedroom 1", 1, "m", "east");

        Assert.True(
            OpenAiCompatibleEditProposalPort.ResizeInstructionMatchesIntent(
                "Move Bedroom 1 east by 1 metre", intent));
    }

    private static PlanEditCommandDto Target(Guid room) => new()
    {
        CommandId = Guid.NewGuid(), CommandType = "resizeRoom", FloorId = Floor, TargetId = room,
        Payload = System.Text.Json.JsonDocument.Parse("{}").RootElement.Clone(),
    };

    [Theory]
    [InlineData("Make the bedroom bigger", true)]           // two bedrooms: the model picked one arbitrarily
    [InlineData("make bedroom 1 bigger", false)]
    [InlineData("Please enlarge Bedroom 1 by 10%", false)]
    [InlineData("make bed 1 larger", false)]
    [InlineData("make bedroom 2 bigger", true)]             // names the OTHER bedroom than the targeted one
    public void Ambiguous_room_reference_is_detected_deterministically(string instruction, bool ambiguous) =>
        Assert.Equal(ambiguous, OpenAiCompatibleEditProposalPort.AmbiguousRoomReference(Target(Bed1), Plan(), instruction));

    [Fact]
    public void A_unique_room_type_is_never_ambiguous() =>
        Assert.False(OpenAiCompatibleEditProposalPort.AmbiguousRoomReference(Target(Kitchen), Plan(), "make it bigger"));

    [Fact]
    public void AddOpening_avoids_overlapping_existing_opening_on_the_same_wall()
    {
        // KitchenNorth is 4.0m long and already has Door at [1.0, 1.9]; centered 1.4 would overlap it.
        var add = Map(Intent("addOpening", "kitchen", 0, "none", "north", openingType: "window"))!;
        var offset = add.Payload.GetProperty("opening").GetProperty("offset").GetDouble();
        Assert.Equal(2.05, offset, precision: 3);

        // If another opening already fills the remaining span, addOpening returns null cleanly.
        var baseFloor = Plan();
        var crowdedFloor = new FloorDto
        {
            Id = baseFloor.Id,
            Level = baseFloor.Level,
            Rooms = baseFloor.Rooms,
            Walls = baseFloor.Walls,
            Openings = [.. baseFloor.Openings, new OpeningDto { Id = Guid.NewGuid(), Type = "window", WallId = KitchenNorth, Offset = 2.05, Width = 1.2 }],
        };
        Assert.Null(OpenAiCompatibleEditProposalPort.ToCommand(
            Intent("addOpening", "kitchen", 0, "none", "north", openingType: "window"),
            crowdedFloor,
            [("D1", crowdedFloor.Openings[0]), ("W1", crowdedFloor.Openings[1])]));
    }
}
