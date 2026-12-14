namespace Automation.Models.Travel;

/// <summary>A stop of a train with the time the train gets there and its delay in minutes.</summary>
public sealed record RideStop(string Name, DateTimeOffset? At, int DelayMin);

/// <summary>
/// One train ride of a person, from the NS integration or from the zones around the stations: where the train is, where they get off, when
/// the train gets there and how far the ride has come. Everything that is not known is null. <see cref="ExitKnown"/> is false when the train is
/// not one of their routes: <see cref="ExitStation"/> is then the end of the line.
/// </summary>
public sealed record TrainRide(
    string Name,
    string? Direction,
    RideStop? Next,
    string ExitStation,
    DateTimeOffset? PlannedArrival,
    DateTimeOffset? ExpectedArrival,
    int DelayMin,
    string? Track,
    string? Side,
    int? StopsLeft,
    int? Percent,
    bool ExitKnown = true)
{
    /// <summary>When the train gets to the station where the person gets off: the expected time, else the planned time.</summary>
    public DateTimeOffset? Arrival => ExpectedArrival ?? PlannedArrival;
}

/// <summary>A person on their way home by car: how far they still are and when they are there.</summary>
public sealed record CarRide(double RemainingKm, DateTimeOffset Arrival, int? Percent);

/// <summary>When to leave home to be at the station a few minutes before the train gets there.</summary>
public sealed record PickUp(int DriveMinutes, DateTimeOffset LeaveAt)
{
    /// <summary>How long before the train the one who picks up is at the station.</summary>
    public const int MarginMinutes = 5;

    public static PickUp For(DateTimeOffset arrival, int driveMinutes) =>
        new(driveMinutes, arrival - TimeSpan.FromMinutes(driveMinutes + MarginMinutes));
}

/// <summary>A station where a trip home ends, and the drive from home to it when someone picks the person up there.</summary>
public sealed record HomeStation(string NameContains, string? DriveMinutesSensor);
