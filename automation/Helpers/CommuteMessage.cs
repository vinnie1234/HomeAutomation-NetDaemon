using System.Globalization;
using Automation.Models.Traffic;

namespace Automation.Helpers;

/// <summary>
/// Turns the route of the ANWB File integration and the jams and speed cameras it reports into the message Vincent gets
/// before he leaves for the office or for home: the travel time, the jams on his route and how long they last, and the speed
/// cameras. Jams are matched to the route by road, by where they are and by the direction they go in; speed cameras have no
/// direction we can compare, so they are shown with the direction the ANWB gives.
/// </summary>
public static partial class CommuteMessage
{
    /// <summary>How far outside the straight line between start and end a jam or camera may be and still count as on the route, in degrees (~3 km).</summary>
    private const double Margin = 0.03;

    private static readonly CultureInfo Dutch = new("nl-NL");

    /// <summary>
    /// Which way a route goes, from its name. Only a name with both a place of work ("werk", "kantoor") and home ("thuis", "huis") is a
    /// route between them: when the work comes before home it is the way home, when home comes first the way to work ("Werk => Huis",
    /// "Huis -> Werk", "ANWB Route Thuis - Kantoor"). Null for any other name, such as "Thuis -> Nijmegen".
    /// </summary>
    public static CommuteDirection? DirectionOfName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var work = WorkRegex().Match(name);
        var home = HomeRegex().Match(name);
        if (!work.Success || !home.Success) return null;
        return work.Index < home.Index ? CommuteDirection.ToHome : CommuteDirection.ToWork;
    }

    /// <summary>The jams on the route: on one of its roads, inside its area and going the same way.</summary>
    public static IReadOnlyList<TrafficIncident> JamsOnRoute(RouteSnapshot route, IEnumerable<TrafficIncident> jams) =>
    [
        .. jams.Where(jam =>
                OnRoad(route, jam) && (jam.Path.Count > 0
                                       ? jam.Path.Any(p => InArea(route, p))
                                       : InArea(route, jam.Position))
                                   && SameDirection(route, jam))
            .OrderByDescending(jam => jam.DelayMin ?? 0)
    ];

    /// <summary>The speed cameras on one of the roads of the route, inside its area.</summary>
    public static IReadOnlyList<TrafficIncident> RadarsOnRoute(RouteSnapshot route, IEnumerable<TrafficIncident> radars) =>
        [.. radars.Where(radar => OnRoad(route, radar) && InArea(route, radar.Position))];

    /// <summary>The WhatsApp message for one commute.</summary>
    /// <param name="direction">Whether he goes to the office or home.</param>
    /// <param name="route">The fastest route.</param>
    /// <param name="jams">All jams, any road.</param>
    /// <param name="radars">All speed cameras, any road.</param>
    /// <param name="now">The current time.</param>
    /// <param name="target">When he has to be at the office (to work) or leaves it (home), if known.</param>
    /// <param name="title">The name of the route when it is neither to the office nor home; it replaces the heading.</param>
    public static string Build(CommuteDirection direction, RouteSnapshot route, IEnumerable<TrafficIncident> jams,
        IEnumerable<TrafficIncident> radars, DateTimeOffset now, CommuteTarget? target = null, string? title = null)
    {
        var lines = new List<string>
        {
            title != null ? $"🚗 *{title}*" : direction == CommuteDirection.ToWork ? "🚗 *Naar kantoor*" : "🏠 *Naar huis*"
        };

        var travel = $"⏱️ Reistijd: {Minutes(route.DurationMin)}";
        travel += route.DelayMin >= 1
            ? $" (normaal {Minutes(route.NormalMin)}, +{Minutes(route.DelayMin)} door het verkeer)"
            : " (geen vertraging)";
        lines.Add(travel);
        if (target is { } wanted)
        {
            // A time to be somewhere gets the advice when to leave for it; a time to leave needs none
            var place = direction == CommuteDirection.ToWork ? "op kantoor" : "thuis";
            lines.Add(wanted.IsArrival
                ? $"🎯 {char.ToUpper(place[0])}{place[1..]} om {Clock(wanted.Time)}: uiterlijk vertrekken om {Clock(wanted.Time - TimeSpan.FromMinutes(route.DurationMin))}"
                : $"🎯 Vertrek om {Clock(wanted.Time)}");
        }
        if (route.Arrival is { } arrival) lines.Add($"🕐 Aankomst rond {Clock(arrival)} als je nu vertrekt");
        if (route.Via.Count > 0) lines.Add($"🛣️ Via {string.Join(" · ", route.Via)}");

        var jamsOnRoute = JamsOnRoute(route, jams);
        if (jamsOnRoute.Count == 0)
        {
            lines.Add(route.DelayMin >= 3
                ? "🚦 Geen file gemeld op je route, maar het is wel drukker dan normaal"
                : "✅ Geen files op je route");
        }
        else
        {
            // The route is the fastest the ANWB found: when it has no delay while the jams on its roads have, it goes around them
            var jamDelay = jamsOnRoute.Sum(j => j.DelayMin ?? 0);
            var goesAround = jamDelay >= 5 && route.DelayMin < Math.Max(3, jamDelay * 0.25);
            lines.Add(goesAround
                ? $"ℹ️ Files op de wegen van je route ({jamsOnRoute.Count}), maar de route rijdt eromheen:"
                : $"⚠️ Files op je route ({jamsOnRoute.Count}):");
            lines.AddRange(jamsOnRoute.Take(4).Select(jam => $"• {Describe(jam, now)}"));
        }

        var radarsOnRoute = RadarsOnRoute(route, radars);
        if (radarsOnRoute.Count == 0)
            lines.Add("📸 Geen flitsers gemeld op je route");
        else
        {
            lines.Add("📸 Flitsers op je route (let op de richting):");
            lines.AddRange(radarsOnRoute.Take(6).Select(radar => $"• {DescribeRadar(radar)}"));
        }

        if (route.DelayMin >= 5 && route.Alternatives.MinBy(a => a.DurationMin) is { } alternative)
            lines.Add($"↪️ Alternatief via {string.Join(" · ", alternative.Via)}: {Minutes(alternative.DurationMin)} " +
                      $"({(alternative.DifferenceMin <= 0 ? "-" : "+")}{Minutes(Math.Abs(alternative.DifferenceMin))})");

        return string.Join("\n", lines);
    }


    private static string Heading(CommuteDirection direction, string? title) =>
        title != null ? $"🚆 *{title} met het OV*" : direction == CommuteDirection.ToWork ? "🚆 *Naar kantoor met het OV*" : "🚆 *Naar huis met het OV*";

    /// <summary>The WhatsApp message for a public transport commute: the next trip with its lines, delay and cancellations, and the ones after it.</summary>
    /// <param name="direction">Whether he goes to the office or home.</param>
    /// <param name="route">The next trips.</param>
    /// <param name="target">When he has to be at the office (to work) or leaves it (home), if known.</param>
    /// <param name="title">The name of the route when it is neither to the office nor home; it replaces the heading.</param>
    public static string BuildTransit(CommuteDirection direction, TransitRoute route, CommuteTarget? target = null, string? title = null)
    {
        var lines = new List<string> { Heading(direction, title) };
        if (target is { } wanted)
            lines.Add(wanted.IsArrival ? $"🎯 {(direction == CommuteDirection.ToWork ? "Op kantoor" : "Thuis")} om {Clock(wanted.Time)}" : $"🎯 Vertrek om {Clock(wanted.Time)}");
        if (route.Trips.Count == 0)
        {
            lines.Add("Geen reis gevonden.");
            return string.Join("\n", lines);
        }

        var next = route.Trips[0];
        lines.Add($"🕐 Eerstvolgende: vertrek {Clock(next.Departure)}, aankomst {Clock(next.Arrival)} ({Minutes(next.DurationMin)}" +
                  $"{(next.Transfers > 0 ? $", {next.Transfers} overstap{(next.Transfers == 1 ? "" : "pen")}" : ", zonder overstap")})");
        if (next.Legs.Count > 0) lines.Add($"{string.Join(" → ", next.Legs.Select(l => $"{ModeIcon(l.Mode)} {(l.Mode is "Bus" or "Tram" or "Metro" or "Ferry" ? l.Line : ModeName(l.Mode))}"))}");
        lines.Add(next.Cancelled ? "❌ Deze reis vervalt (een deel is geschrapt)"
            : next.DelayMin >= 1 ? $"⚠️ {Minutes(next.DelayMin)} vertraging" : "✅ Op tijd");

        var later = route.Trips.Skip(1).Take(3).ToList();
        if (later.Count > 0)
            lines.Add("Daarna: " + string.Join(" · ", later.Select(t =>
                $"{Clock(t.Departure)}{(t.Cancelled ? " ❌" : t.DelayMin >= 1 ? $" (+{Math.Round(t.DelayMin)})" : "")} → {Clock(t.Arrival)}")));
        return string.Join("\n", lines);
    }


    /// <summary>
    /// The WhatsApp message for a public transport commute with every step: when to leave, where to walk, which bus or train from which stop
    /// or platform, the number of stops on the way, where to change (and how long you have), and when you arrive.
    /// </summary>
    /// <param name="direction">Whether he goes to the office or home.</param>
    /// <param name="route">The next trips.</param>
    /// <param name="journey">The details of the first trip.</param>
    /// <param name="target">When he has to be at the office (to work) or leaves it (home), if known.</param>
    /// <param name="forwardTo">The name of the person the message can be forwarded to ("Stuur door"), if any.</param>
    /// <param name="title">The name of the route when it is neither to the office nor home; it replaces the heading.</param>
    public static string BuildJourney(CommuteDirection direction, TransitRoute route, JourneyDetail journey, CommuteTarget? target = null, string? forwardTo = null, string? title = null)
    {
        var lines = new List<string> { Heading(direction, title) };
        if (target is { } wanted)
            lines.Add(wanted.IsArrival ? $"🎯 {(direction == CommuteDirection.ToWork ? "Op kantoor" : "Thuis")} om {Clock(wanted.Time)}" : $"🎯 Vertrek om {Clock(wanted.Time)}");
        if (route.Trips.Count > 0 && route.Trips[0].Cancelled) lines.Add("❌ Let op: een deel van deze reis vervalt");
        lines.Add("");

        JourneyLeg? previousRide = null;
        foreach (var leg in journey.Legs)
        {
            var departure = TimeOf(leg.From);
            var arrival = TimeOf(leg.To);
            if (leg.Mode == "Walking")
            {
                var metres = leg.DistanceM is > 0 ? $" ({Math.Round(leg.DistanceM.Value / 10) * 10:0} m)" : "";
                lines.Add($"🚶 {Clock(departure)} Loop naar {leg.To?.Name}{Platform(leg.To, leg.Mode)}{metres}");
                continue;
            }

            if (previousRide is { To: not null })
            {
                var wait = departure - TimeOf(previousRide.To);
                var change = previousRide.To.Platform != null && leg.From?.Platform != null && previousRide.To.Platform != leg.From.Platform
                    ? $", van {PlatformName(previousRide.Mode)} {previousRide.To.Platform} naar {PlatformName(leg.Mode)} {leg.From.Platform}" : "";
                lines.Add($"🔁 Overstappen op {leg.From?.Name}: {Math.Max(0, (int)Math.Round(wait.TotalMinutes))} min{change}");
            }

            lines.Add($"{ModeIcon(leg.Mode ?? "")} {Clock(departure)}{Delay(leg.From)} *{LegName(leg.Mode, leg.Line)}*{(leg.Destination is { Length: > 0 } ? $" richting {leg.Destination}" : "")}");
            lines.Add($"   vanaf {leg.From?.Name}{Platform(leg.From, leg.Mode)}");
            // Not every stop on the way: one line saying how many there are
            var between = leg.Stops.Count(s => s.Name != leg.From?.Name && s.Name != leg.To?.Name);
            if (between > 0) lines.Add($"   … {between} {(between == 1 ? "halte" : "haltes")}");
            lines.Add($"   ➜ {Clock(arrival)}{Delay(leg.To)} {leg.To?.Name}{Platform(leg.To, leg.Mode)}");
            if (leg.Cancelled) lines.Add("   ❌ Deze rit vervalt");
            lines.AddRange(leg.Disruptions.Take(2).Select(message => $"   ⚠️ {message}"));
            previousRide = leg;
        }

        var last = journey.Legs.LastOrDefault();
        if (last?.To != null) lines.Add($"🏁 Aankomst {Clock(TimeOf(last.To))} {last.To.Name}");

        var later = route.Trips.Skip(1).Take(3).ToList();
        if (later.Count > 0)
            lines.Add("Daarna: " + string.Join(" · ", later.Select(t => $"{Clock(t.Departure)}{(t.Cancelled ? " ❌" : t.DelayMin >= 1 ? $" (+{Math.Round(t.DelayMin)})" : "")} → {Clock(t.Arrival)}")));
        if (forwardTo != null) lines.Add($"↪️ Antwoord *Stuur door* om dit naar {forwardTo} te sturen");
        return string.Join("\n", lines);
    }

    private static DateTimeOffset TimeOf(JourneyStop? stop) =>
        DateTimeOffset.TryParse(stop?.Real ?? stop?.Time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : default;

    /// <summary>" (+3)" when the real-time time is later than planned.</summary>
    private static string Delay(JourneyStop? stop)
    {
        if (stop == null || !DateTimeOffset.TryParse(stop.Time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var planned)
            || !DateTimeOffset.TryParse(stop.Real, CultureInfo.InvariantCulture, DateTimeStyles.None, out var real)) return "";
        var minutes = (int)Math.Round((real - planned).TotalMinutes);
        return minutes >= 1 ? $" (+{minutes})" : "";
    }

    private static string PlatformName(string? mode) => mode is "Bus" or "Tram" or "Metro" or "Ferry" ? "perron" : "spoor";

    private static string Platform(JourneyStop? stop, string? mode) =>
        stop?.Platform is { Length: > 0 } platform && mode != "Walking" ? $", {PlatformName(mode)} {platform}" : "";

    /// <summary>"Bus 505" for a bus, tram or metro; for a train the kind only ("Intercity"): its number is of the train set and means nothing to a traveller.</summary>
    public static string LegName(string? mode, string? line) =>
        mode is "Bus" or "Tram" or "Metro" or "Ferry" ? $"{ModeName(mode)} {line}".Trim() : ModeName(mode);

    private static string ModeName(string? mode) => mode switch
    {
        "FastTrain" => "Intercity",
        "SlowTrain" => "Sprinter",
        "Train" => "Trein",
        null => "Reis",
        _ => mode
    };

    private static string ModeIcon(string mode) => mode switch
    {
        "Bus" => "🚌",
        "Tram" => "🚋",
        "Metro" => "🚇",
        "Ferry" => "⛴️",
        _ => "🚆"
    };

    private static string Describe(TrafficIncident jam, DateTimeOffset now)
    {
        var text = $"{jam.Road} {jam.From} - {jam.To}";
        var details = new List<string>();
        if (jam.LengthKm is > 0) details.Add($"{jam.LengthKm.Value.ToString("0.#", Dutch)} km");
        if (jam.DelayMin is > 0) details.Add($"+{Minutes(jam.DelayMin.Value)}");
        if (jam.Start is { } start)
        {
            var age = now - start;
            details.Add(age.TotalMinutes >= 1
                ? $"al {(age.TotalMinutes >= 90 ? $"{Math.Round(age.TotalHours, 1).ToString("0.#", Dutch)} uur" : $"{Math.Round(age.TotalMinutes)} min")} (sinds {Clock(start)})"
                : $"sinds {Clock(start)}");
        }
        if (FirstSentence(jam.Reason) is { Length: > 0 } reason) details.Add(reason.TrimEnd('.').ToLowerInvariant());
        return details.Count == 0 ? text : $"{text}: {string.Join(", ", details)}";
    }

    private static string DescribeRadar(TrafficIncident radar)
    {
        var place = radar.From is { Length: > 0 } ? $"{radar.Road} bij {radar.From}" : radar.Road;
        var heading = radar.Direction?.Split(" - ").LastOrDefault();
        return heading is { Length: > 0 } ? $"{place}, richting {heading}" : place;
    }

    private static string? FirstSentence(string? text) => text?.Split('.', 2)[0].Trim();

    private static bool OnRoad(RouteSnapshot route, TrafficIncident incident) =>
        route.Via.Any(road => string.Equals(road, incident.Road, StringComparison.OrdinalIgnoreCase));

    private static bool InArea(RouteSnapshot route, GeoPoint point) =>
        point.Lat >= Math.Min(route.Origin.Lat, route.Destination.Lat) - Margin
        && point.Lat <= Math.Max(route.Origin.Lat, route.Destination.Lat) + Margin
        && point.Lon >= Math.Min(route.Origin.Lon, route.Destination.Lon) - Margin
        && point.Lon <= Math.Max(route.Origin.Lon, route.Destination.Lon) + Margin;

    /// <summary>A jam goes the same way as the route when its line points the same way as the line from start to end.</summary>
    private static bool SameDirection(RouteSnapshot route, TrafficIncident jam)
    {
        if (jam.Path.Count < 2) return true;
        var jamLat = jam.Path[^1].Lat - jam.Path[0].Lat;
        var jamLon = jam.Path[^1].Lon - jam.Path[0].Lon;
        var routeLat = route.Destination.Lat - route.Origin.Lat;
        var routeLon = route.Destination.Lon - route.Origin.Lon;
        return jamLat * routeLat + jamLon * routeLon > 0;
    }

    private static string Minutes(double minutes) => $"{Math.Round(minutes).ToString("0", Dutch)} min";

    private static string Clock(DateTimeOffset time) => Extensions.SchedulerExtensions.ToDutchTime(time).ToString("HH:mm", Dutch);
    private static System.Text.RegularExpressions.Regex? WorkRegexInstance;
    private static System.Text.RegularExpressions.Regex WorkRegex() => WorkRegexInstance ??= new(@"(?<![a-z])(werk|kantoor)(?![a-z])", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static System.Text.RegularExpressions.Regex? HomeRegexInstance;
    private static System.Text.RegularExpressions.Regex HomeRegex() => HomeRegexInstance ??= new(@"(?<![a-z])(thuis|huis)(?![a-z])", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
