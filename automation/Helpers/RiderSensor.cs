using System.Globalization;
using Automation.Models.Travel;

namespace Automation.Helpers;

/// <summary>Reads the train ride of a person from the sensor "Trein" of the NS integration (<c>sensor.ns_{person}_trein</c>).</summary>
public static class RiderSensor
{
    public const string OnTrain = "on_train";

    /// <summary>
    /// The ride when the person is in a train: where they get off when the train is one of their routes, else only where the train ends.
    /// Null when they are not in a train.
    /// </summary>
    public static TrainRide? Read(string? state, JsonElement? attributes)
    {
        if (state != OnTrain || attributes is not { ValueKind: JsonValueKind.Object } a) return null;

        var train = Object(a, "train");
        var exit = Object(a, "exit");
        var knownExit = Text(exit, "station") is { Length: > 0 };
        var end = Object(a, "last");
        var station = knownExit ? Text(exit, "station") : Text(end, "name");
        if (station is not { Length: > 0 }) return null;

        var source = knownExit ? exit : end;
        var delay = Number(exit, "delay_min") ?? Number(end, "delay_min") ?? Number(train, "delay_min") ?? 0;
        return new TrainRide(
            Text(train, "name") ?? "trein",
            Text(train, "direction"),
            Object(a, "next") is { } next && Text(next, "name") is { } name
                ? new RideStop(name, Time(next, "arrival"), (int)(Number(next, "delay_min") ?? 0))
                : null,
            station,
            knownExit ? Time(exit, "arrival") : Time(end, "planned_arrival") ?? Time(end, "arrival"),
            knownExit ? Time(exit, "expected_arrival") : Time(end, "arrival"),
            (int)delay,
            Text(source, "track"),
            knownExit ? Text(exit, "side") : null,
            knownExit ? (int?)Number(exit, "stops_left") : null,
            knownExit ? (int?)Number(exit, "percent") : null,
            knownExit);
    }

    private static JsonElement? Object(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    private static string? Text(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? Number(JsonElement? parent, string name) =>
        parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static DateTimeOffset? Time(JsonElement? parent, string name) =>
        DateTimeOffset.TryParse(Text(parent, name), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;
}
