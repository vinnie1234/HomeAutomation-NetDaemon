using System.Globalization;
using System.Text;
using Automation.Models.Traffic;

namespace Automation.Helpers;

/// <summary>
/// A route of a person that can be asked about: a car route (ANWB File) or a public transport route (9292 OV).
/// </summary>
/// <param name="Prefix">The entity id prefix of the route, which the sensors of the route start with.</param>
/// <param name="IsTransit">Whether it is a public transport route (otherwise a car route).</param>
/// <param name="Title">The name of the trip, for example "Thuis -> Werk": the car route and the public transport route of one trip have the same one.</param>
/// <param name="From">Where the trip starts, as the name says.</param>
/// <param name="To">Where the trip ends, as the name says.</param>
/// <param name="Direction">To the office or home when the name has both a place of work and home, otherwise null.</param>
/// <param name="Origin">Where the trip starts, as a point, when it is known.</param>
public sealed record TrafficRoute(string Prefix, bool IsTransit, string Title, string From, string To, CommuteDirection? Direction, GeoPoint? Origin);

/// <summary>
/// Where the person is that the question is about, and what the day looks like for them.
/// </summary>
/// <param name="Position">Where they are, when known.</param>
/// <param name="AtHome">Whether they are home.</param>
/// <param name="AtOffice">Whether they are at the place of work.</param>
/// <param name="IsOfficeDay">Whether today is a day they are at the office.</param>
/// <param name="PrefersTransit">Whether public transport is the way of today (the transport setting of the weekday).</param>
/// <param name="OtherPlace">Where the other person is ("thuis", "werk", or the name of another zone), or null.</param>
public sealed record TrafficSituation(GeoPoint? Position, bool AtHome, bool AtOffice, bool IsOfficeDay, bool PrefersTransit, string? OtherPlace);

/// <summary>
/// The outcome of choosing: the routes to tell about, or a question for the asker.
/// </summary>
/// <param name="Routes">The routes (a car route and/or a public transport route of one trip), empty when there is a question.</param>
/// <param name="Question">What to ask or tell the asker (which route is meant, the list of routes), or null.</param>
/// <param name="Note">A remark to put with the answer ("there is only a public transport route for this"), or null.</param>
public sealed record RouteChoice(List<TrafficRoute> Routes, string? Question = null, string? Note = null);

/// <summary>
/// Chooses the route a question is about, from what was said and where the person is, in this order: a route that was named, a direction
/// that was named, and otherwise the trips that start where the person is. When that does not make one trip, the trip to where the other person
/// is, or to the office on an office day, wins; when it is still not one, the asker gets the choices as a question. The way (car or public
/// transport) is what was said, otherwise the way of the day.
/// </summary>
public static class TrafficRouteChooser
{
    /// <summary>How far from the start of a trip a person can be and still start there, in kilometres (a station and the street next to it).</summary>
    public const double NearKm = 1.5;

    /// <summary>Words in the name of a route that say nothing about which route is meant.</summary>
    private static readonly string[] FillerWords = ["naar", "van", "de", "het", "een", "route", "routes", "richting", "mijn", "met", "bij", "voor"];

    private sealed record Trip(string Title, string From, string To, CommuteDirection? Direction, GeoPoint? Origin, List<TrafficRoute> Routes);

    /// <summary>
    /// Chooses.
    /// </summary>
    /// <param name="routes">All routes of the person the question is about.</param>
    /// <param name="situation">Where they are and what the day looks like.</param>
    /// <param name="request">The question.</param>
    /// <returns>The routes to tell about, or a question.</returns>
    public static RouteChoice Choose(List<TrafficRoute> routes, TrafficSituation situation, TrafficRequest request)
    {
        var trips = TripsOf(routes);
        var name = request.Subject.Name;
        if (trips.Count == 0) return Ask($"Ik heb geen routes voor {name}.");
        if (request.ShowRoutes) return Ask(ListText($"Dit zijn de routes van {name}:", trips, withHint: true));

        var pool = PoolFor(trips, situation, request, out var problem);
        if (problem is not null) return Ask($"{problem}\n\n{ListText($"De routes van {name}:", trips, withHint: false)}");

        if (pool.Count > 1) pool = Prefer(pool, situation, request);
        return pool.Count == 1
            ? Answer(pool[0], request.Mode, situation)
            : Ask(ListText($"Welke route van {name} bedoel je?", pool, withHint: false));
    }

    /// <summary>The trips the question can be about: the one that was named, the ones in the direction that was named, or the ones that start here.</summary>
    private static List<Trip> PoolFor(List<Trip> trips, TrafficSituation situation, TrafficRequest request, out string? problem)
    {
        problem = null;
        var words = Words(request.Route);
        if (words.Count > 0)
        {
            var named = trips.Where(trip => words.All(word => Plain($"{trip.From} {trip.To}").Contains(word, StringComparison.Ordinal))).ToList();
            if (named.Count == 0) problem = $"Een route \"{request.Route}\" ken ik niet.";
            return named;
        }

        if (request.Direction is { } direction)
        {
            var wanted = trips.Where(trip => trip.Direction == direction).ToList();
            if (wanted.Count == 0) problem = $"Ik heb geen route {(direction == CommuteDirection.ToWork ? "naar kantoor" : "naar huis")}.";
            return wanted;
        }

        var here = trips.Where(trip => StartsHere(trip, situation)).ToList();
        return here.Count > 0 ? here : trips;
    }

    /// <summary>With several trips left: the one that goes where the other person is, otherwise the one the day asks for (to the office from home on an office day, home from the office).</summary>
    private static List<Trip> Prefer(List<Trip> pool, TrafficSituation situation, TrafficRequest request)
    {
        if (situation.OtherPlace is { Length: > 0 } place)
        {
            var toThem = pool.Where(trip => SamePlace(trip.To, place)).ToList();
            if (toThem.Count > 0) pool = toThem;
        }

        if (pool.Count > 1 && request.Route is null && request.Direction is null)
        {
            var wanted = situation.AtOffice ? CommuteDirection.ToHome : situation.AtHome && situation.IsOfficeDay ? CommuteDirection.ToWork : (CommuteDirection?)null;
            var byDay = wanted is null ? [] : pool.Where(trip => trip.Direction == wanted).ToList();
            if (byDay.Count > 0) pool = byDay;
        }

        return pool;
    }

    /// <summary>The routes of a trip for the way that was asked: the car, the public transport, both, or else the way of the day.</summary>
    private static RouteChoice Answer(Trip trip, TrafficMode mode, TrafficSituation situation)
    {
        var car = trip.Routes.Where(route => !route.IsTransit).Take(1).ToList();
        var transit = trip.Routes.Where(route => route.IsTransit).Take(1).ToList();
        return mode switch
        {
            TrafficMode.Both => new RouteChoice([.. car, .. transit]),
            TrafficMode.Car => car.Count > 0 ? new RouteChoice(car) : new RouteChoice(transit, Note: $"Voor {trip.Title} heb ik geen autoroute, alleen het OV."),
            TrafficMode.Transit => transit.Count > 0 ? new RouteChoice(transit) : new RouteChoice(car, Note: $"Voor {trip.Title} heb ik geen OV-route, alleen de auto."),
            _ => situation.PrefersTransit && transit.Count > 0 || car.Count == 0 ? new RouteChoice(transit) : new RouteChoice(car)
        };
    }

    private static RouteChoice Ask(string question) => new([], question);

    private static string ListText(string heading, List<Trip> trips, bool withHint)
    {
        var lines = trips.Select(trip =>
            $"{(trip.Routes.Any(r => !r.IsTransit) ? "🚗" : "▫️")}{(trip.Routes.Any(r => r.IsTransit) ? "🚆" : "▫️")} {trip.Title}");
        var text = $"{heading}\n{string.Join("\n", lines)}";
        return withHint
            ? $"{text}\n\n🚗 = auto, 🚆 = OV. Vraag bijvoorbeeld: \"verkeer naar {trips[0].To}\" of \"hoe is het verkeer met de trein?\""
            : text;
    }

    /// <summary>The routes grouped into trips: the car route and the public transport route of one trip have the same name.</summary>
    private static List<Trip> TripsOf(List<TrafficRoute> routes) =>
    [
        .. routes.GroupBy(route => Plain(route.Title)).Select(group =>
        {
            var first = group.First();
            return new Trip(first.Title, first.From, first.To, group.Select(r => r.Direction).FirstOrDefault(d => d != null),
                group.Select(r => r.Origin).FirstOrDefault(o => o != null), [.. group]);
        })
    ];

    /// <summary>Whether a trip starts where the person is: near the start of the route, or the place the name of the start says (home, the office).</summary>
    private static bool StartsHere(Trip trip, TrafficSituation situation) =>
        (trip.Origin is { } origin && situation.Position is { } position && DistanceKm(origin, position) <= NearKm)
        || (situation.AtHome && IsHomeName(trip.From))
        || (situation.AtOffice && IsWorkName(trip.From));

    /// <summary>Whether the end of a trip is the place the other person is at ("thuis", "werk", or a zone by its name).</summary>
    private static bool SamePlace(string name, string place)
    {
        var plain = Plain(place);
        return (IsHomeName(name) && plain is "thuis" or "huis") || (IsWorkName(name) && plain is "werk" or "kantoor") || Plain(name) == plain;
    }

    private static bool IsHomeName(string name) => Words(name).Any(word => word is "thuis" or "huis");

    private static bool IsWorkName(string name) => Words(name).Any(word => word is "werk" or "kantoor");

    /// <summary>The words of a text without accents and punctuation, lowercase, and without the words that name nothing ("naar", "de", ...).</summary>
    private static List<string> Words(string? text) =>
        [.. Plain(text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => !FillerWords.Contains(word))];

    private static string Plain(string? text)
    {
        var builder = new StringBuilder();
        foreach (var rune in (text ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(Rune.IsLetterOrDigit(rune) ? rune.ToString() : " ");
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>The distance between two points on the earth in kilometres (haversine).</summary>
    private static double DistanceKm(GeoPoint a, GeoPoint b)
    {
        const double EarthRadiusKm = 6371;
        var dLat = (b.Lat - a.Lat) * Math.PI / 180;
        var dLon = (b.Lon - a.Lon) * Math.PI / 180;
        var h = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                + Math.Cos(a.Lat * Math.PI / 180) * Math.Cos(b.Lat * Math.PI / 180) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Sqrt(h));
    }
}
