using System.Globalization;
using Automation.Models.Travel;

namespace Automation.Helpers;

/// <summary>Reads the train ride of a person from the sensor "Trein" of the NS integration (<c>sensor.ns_{person}_trein</c>).</summary>
public static class RiderSensor
{
    public const string OnTrain = "on_train";

    /// <summary>The ride when the person is in a train that is one of their routes (so we know where they get off); null otherwise.</summary>
    public static TrainRide? Read(string? state, JsonElement? attributes)
    {
        if (state != OnTrain || attributes is not { ValueKind: JsonValueKind.Object } a) return null;
        if (Object(a, "exit") is not { } exit || Text(exit, "station") is not { Length: > 0 } station) return null;

        var train = Object(a, "train");
        var delay = Number(exit, "delay_min") ?? Number(train, "delay_min") ?? 0;
        return new TrainRide(
            Text(train, "name") ?? "trein",
            Text(train, "direction"),
            Object(a, "next") is { } next && Text(next, "name") is { } name
                ? new RideStop(name, Time(next, "arrival"), (int)(Number(next, "delay_min") ?? 0))
                : null,
            station,
            Time(exit, "arrival"),
            Time(exit, "expected_arrival"),
            (int)delay,
            Text(exit, "track"),
            Text(exit, "side"),
            (int?)Number(exit, "stops_left"),
            (int?)Number(exit, "percent"));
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
