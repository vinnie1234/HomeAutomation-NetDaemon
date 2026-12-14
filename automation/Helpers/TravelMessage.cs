using System.Globalization;
using Automation.Models.Travel;

namespace Automation.Helpers;

/// <summary>
/// The live notifications of a trip home or a train ride: what the traveler sees on the train, and what the one at home sees (the train
/// that brings them home and when to leave to be at the station in time, or how far the car still is).
/// </summary>
public static class TravelMessage
{
    /// <summary>The page of the dashboard that follows the trip live; a tap on a notification opens it.</summary>
    public const string LivePage = "/dashboard-huis/reis-live";

    /// <summary>Within this time of the arrival the ride is almost over: green.</summary>
    private static readonly TimeSpan AlmostThere = TimeSpan.FromMinutes(5);

    /// <summary>A delay from this many minutes is worth attention: orange.</summary>
    private const int NoticeableDelayMin = 3;

    /// <summary>From this many kilometers away the car is almost home.</summary>
    private const double AlmostHomeKm = 3;

    public static string TagOf(string travelerId) => $"reis-{travelerId}";

    /// <summary>What the traveler sees: where the train is, where to get off (with the side of the doors) and the delay.</summary>
    public static LiveUpdate ForTraveler(string travelerId, TrainRide ride, DateTimeOffset now)
    {
        var lines = new List<string>();
        if (ride.Next is { } next) lines.Add($"📍 Volgende halte: {next.Name} {Clock(next.At)}{Delay(next.DelayMin)}");
        lines.Add(ride.ExitKnown
            ? $"🚪 Uitstappen: {ride.ExitStation} {Clock(ride.Arrival)}{Delay(ride.DelayMin)}{Platform(ride)}"
            : $"🏁 Eindstation: {ride.ExitStation} {Clock(ride.Arrival)}{Delay(ride.DelayMin)}");
        if (ride.StopsLeft is { } left) lines.Add(left <= 1 ? "⚠️ De volgende halte is om uit te stappen" : $"🔢 Nog {left} haltes");
        lines.Add(ride.DelayMin > 0 ? $"⏱️ {ride.DelayMin} min vertraging" : "✅ Op tijd");

        var almostThere = ride.StopsLeft is <= 1 || ride.Arrival - now <= AlmostThere;
        return new LiveUpdate(TagOf(travelerId), TrainTitle(ride), string.Join("\n", lines))
        {
            Percent = ride.Percent,
            CountdownTo = ride.Arrival,
            ShortText = ride.Arrival is null ? null : Clock(ride.Arrival),
            Color = ride.DelayMin >= NoticeableDelayMin ? LiveColors.Orange : almostThere ? LiveColors.Green : LiveColors.Blue,
            ClickAction = LivePage
        };
    }

    /// <summary>What the one at home sees when the traveler comes home by train: when the train arrives and when to leave to be there in time.</summary>
    public static LiveUpdate ForPickUp(string travelerId, string name, TrainRide ride, PickUp? pickUp, DateTimeOffset now)
    {
        var lines = new List<string> { $"🕒 Aankomst {ride.ExitStation}: {Clock(ride.Arrival)}{Delay(ride.DelayMin)}" };
        var leaveNow = false;
        if (pickUp is not null)
        {
            leaveNow = pickUp.LeaveAt - now <= TimeSpan.FromMinutes(1);
            lines.Add(leaveNow
                ? $"🚗 Nu vertrekken! ({pickUp.DriveMinutes} min rijden, {PickUp.MarginMinutes} min marge)"
                : $"🚗 Vertrek om {Clock(pickUp.LeaveAt)} ({pickUp.DriveMinutes} min rijden, {PickUp.MarginMinutes} min marge)");
        }

        if (ride.Next is { } next) lines.Add($"📍 Volgende halte: {next.Name} {Clock(next.At)}{Delay(next.DelayMin)}");
        lines.Add(ride.DelayMin > 0 ? $"⏱️ {ride.DelayMin} min vertraging" : "✅ Op tijd");

        var waiting = pickUp is not null && !leaveNow;
        return new LiveUpdate(TagOf(travelerId), $"🚆 {name} komt thuis met de trein", string.Join("\n", lines))
        {
            Percent = ride.Percent,
            CountdownTo = waiting ? pickUp!.LeaveAt : ride.Arrival,
            ShortText = waiting ? Clock(pickUp!.LeaveAt) : Clock(ride.Arrival),
            Icon = waiting ? "mdi:car-clock" : "mdi:train",
            Color = leaveNow || ride.DelayMin >= NoticeableDelayMin ? LiveColors.Orange : LiveColors.Blue,
            ClickAction = LivePage
        };
    }

    /// <summary>What the one at home sees when the traveler comes home by car: how far they are and when they are home.</summary>
    public static LiveUpdate ForCar(string travelerId, string name, CarRide ride, DateTimeOffset now)
    {
        var minutes = Math.Max(0, (int)Math.Round((ride.Arrival - now).TotalMinutes));
        var lines = new List<string>
        {
            $"📏 Nog ongeveer {ride.RemainingKm.ToString("0", CultureInfo.GetCultureInfo("nl-NL"))} km",
            $"🏠 Thuis ongeveer om {Clock(ride.Arrival)} (over {minutes} min)"
        };
        return new LiveUpdate(TagOf(travelerId), $"🚗 {name} komt naar huis", string.Join("\n", lines))
        {
            Percent = ride.Percent,
            CountdownTo = ride.Arrival.AddSeconds(-ride.Arrival.Second),
            ShortText = Clock(ride.Arrival),
            Icon = "mdi:car",
            Color = ride.RemainingKm <= AlmostHomeKm ? LiveColors.Green : LiveColors.Blue,
            ClickAction = LivePage
        };
    }

    /// <summary>A time as the Dutch clock shows it, or "?" when it is not known.</summary>
    public static string Clock(DateTimeOffset? time) =>
        time is { } at ? Extensions.SchedulerExtensions.ToDutchTime(at).ToString("HH:mm", CultureInfo.InvariantCulture) : "?";

    private static string Delay(int minutes) => minutes > 0 ? $" (+{minutes})" : "";

    private static string TrainTitle(TrainRide ride) =>
        ride.Direction is { Length: > 0 } direction ? $"🚆 {ride.Name} richting {direction}" : $"🚆 {ride.Name}";

    private static string Platform(TrainRide ride)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(ride.Track)) parts.Add($"spoor {ride.Track}");
        if (ride.Side is "left" or "right") parts.Add($"deuren {(ride.Side == "left" ? "links" : "rechts")}");
        return parts.Count == 0 ? "" : ", " + string.Join(", ", parts);
    }
}
