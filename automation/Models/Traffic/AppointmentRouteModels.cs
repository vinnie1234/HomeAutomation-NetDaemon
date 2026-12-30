using System.Text.Json.Serialization;
using NetDaemon.Client.HomeAssistant.Model;

namespace Automation.Models.Traffic;

public enum AppointmentTransport
{
    Car,
    Train
}

/// <summary>An upcoming calendar appointment that needs automatic routes and a departure alert.</summary>
public sealed record AppointmentPlan(
    string Key,
    string OwnerKey,
    string PersonEntity,
    string Title,
    string DestinationLabel,
    string? Address,
    string? VenueQuery,
    AppointmentTransport Transport,
    DateTimeOffset Start,
    DateTimeOffset End)
{
    public string OutboundRouteId => $"agenda_{OwnerKey}_heen_{Key}";
    public string ReturnRouteId => $"agenda_{OwnerKey}_terug_{Key}";
    public string OutboundRouteName => $"Thuis -> {Title}";
    public string ReturnRouteName => $"{Title} -> Thuis";
}

/// <summary>Current travel information read from the ANWB or 9292 sensors of an appointment route.</summary>
public sealed record AppointmentTravelEstimate(
    double DurationMin,
    double DelayMin,
    DateTimeOffset? Departure,
    DateTimeOffset? Arrival,
    string? RouteSensorId,
    string? LineSummary = null);

/// <summary>Result of evaluating whether the 1-hour-before departure alert should be displayed on the dashboard.</summary>
public sealed record AppointmentAlertDecision(
    bool ShouldShow,
    DateTimeOffset? DepartureAt,
    string Title,
    string Label,
    string Icon,
    string Color,
    bool Pulse,
    bool ClearLatch);

/// <summary>Persisted state of the active appointment routes, alert latches, and pending statistics cleanup across NetDaemon restarts.</summary>
public sealed class AppointmentRoutesStore
{
    public Dictionary<string, string> ShownAlertKeys { get; set; } = [];
    public Dictionary<string, string> CreatedRouteSignatures { get; set; } = [];
    public Dictionary<string, string> RouteTypes { get; set; } = [];
    public Dictionary<string, List<string>> RouteEntityIds { get; set; } = [];
    public HashSet<string> PendingStatisticsCleanup { get; set; } = [];
}

// ---- WebSocket commands for ANWB File & 9292 OV ----

public record ListAnwbRoutesCommand : CommandMessage
{
    public ListAnwbRoutesCommand() => Type = "anwb_file/list_routes";
}

public record SaveAnwbRouteCommand : CommandMessage
{
    public SaveAnwbRouteCommand(AnwbRouteInput route)
    {
        Type = "anwb_file/save_route";
        Route = route;
    }

    [JsonPropertyName("route")]
    public AnwbRouteInput Route { get; init; }
}

public record DeleteAnwbRouteCommand : CommandMessage
{
    public DeleteAnwbRouteCommand(string routeId)
    {
        Type = "anwb_file/delete_route";
        RouteId = routeId;
    }

    [JsonPropertyName("route_id")]
    public string RouteId { get; init; }
}

public sealed record AnwbRouteInput(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("person")] string? Person,
    [property: JsonPropertyName("origin")] object Origin,
    [property: JsonPropertyName("destination")] object Destination);

public sealed record AnwbSavedRoute
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("person")]
    public string? Person { get; init; }
}

public record List9292RoutesCommand : CommandMessage
{
    public List9292RoutesCommand() => Type = "ov_9292/list_routes";
}

public record Search9292LocationsCommand : CommandMessage
{
    public Search9292LocationsCommand(string query)
    {
        Type = "ov_9292/locations";
        Query = query;
    }

    [JsonPropertyName("query")]
    public string Query { get; init; }
}

public record Save9292RouteCommand : CommandMessage
{
    public Save9292RouteCommand(TransitRouteInput route)
    {
        Type = "ov_9292/save_route";
        Route = route;
    }

    [JsonPropertyName("route")]
    public TransitRouteInput Route { get; init; }
}

public record Delete9292RouteCommand : CommandMessage
{
    public Delete9292RouteCommand(string routeId)
    {
        Type = "ov_9292/delete_route";
        RouteId = routeId;
    }

    [JsonPropertyName("route_id")]
    public string RouteId { get; init; }
}

public record ClearStatisticsCommand : CommandMessage
{
    public ClearStatisticsCommand(IReadOnlyCollection<string> statisticIds)
    {
        Type = "recorder/clear_statistics";
        StatisticIds = [.. statisticIds];
    }

    [JsonPropertyName("statistic_ids")]
    public IReadOnlyList<string> StatisticIds { get; init; }
}

public sealed record TransitPlaceInput(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("latlong")] double[]? LatLong);

public sealed record TransitRouteInput
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("person")]
    public string? Person { get; init; }

    [JsonPropertyName("from")]
    public TransitPlaceInput From { get; init; } = new("", "", null);

    [JsonPropertyName("to")]
    public TransitPlaceInput To { get; init; } = new("", "", null);

    [JsonPropertyName("timing")]
    public string Timing { get; init; } = "now";

    [JsonPropertyName("time_entity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TimeEntity { get; init; }

    [JsonPropertyName("time_offset")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TimeOffset { get; init; }
}

public sealed record TransitLocation
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("label")]
    public string Label { get; init; } = "";

    [JsonPropertyName("category")]
    public string? Category { get; init; }

    [JsonPropertyName("place")]
    public string? Place { get; init; }

    [JsonPropertyName("latlong")]
    public double[]? LatLong { get; init; }
}

public sealed record TransitSavedRoute
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("person")]
    public string? Person { get; init; }

    [JsonPropertyName("from")]
    public string? From { get; init; }

    [JsonPropertyName("from_label")]
    public string? FromLabel { get; init; }

    [JsonPropertyName("from_latlong")]
    public double[]? FromLatLong { get; init; }

    [JsonPropertyName("timing")]
    public string? Timing { get; init; }
}

public sealed record SaveRouteResult
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";
}
