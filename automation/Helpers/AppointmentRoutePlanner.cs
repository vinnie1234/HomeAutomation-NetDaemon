using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Automation.apps.General.Work;
using Automation.Models.Traffic;

namespace Automation.Helpers;

/// <summary>
/// Pure planning rules for calendar appointments with an address or a train venue:
/// turns calendar events into route plans (car via ANWB or train via 9292), calculates
/// the departure time with a 10-minute margin, and latches the 1-hour-before dashboard alert.
/// </summary>
public static partial class AppointmentRoutePlanner
{
    public const string RouteIdPrefix = "agenda_";
    public static readonly TimeSpan ArrivalMargin = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan AlertLeadTime = TimeSpan.FromHours(1);
    public static readonly TimeSpan RouteLookAhead = TimeSpan.FromHours(6);

    private static readonly (Regex Pattern, string SearchQuery, string DisplayName)[] TrainVenues =
    [
        (new Regex(@"ziggo\s*dome", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Ziggo Dome, Amsterdam", "Ziggo Dome"),
        (new Regex(@"\bafas(\s+live)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "AFAS Live, Amsterdam", "AFAS Live"),
        (new Regex(@"gelre\s*dome|geldre\s*dome", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "GelreDome, Arnhem", "GelreDome"),
        (new Regex(@"\b(johan\s+cruijff\s+|amsterdam\s+)?aren[aä]\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Johan Cruijff ArenA, Amsterdam", "Johan Cruijff ArenA"),
        (new Regex(@"\b(de\s+)?kuip\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "Stadion Feijenoord, Rotterdam", "De Kuip")
    ];

    private static readonly Regex NonAddressPattern = new(
        @"^(online|teams|microsoft\s+teams|zoom|google\s+meet|skype|discord|telefonisch|bellen|telefoon|thuis|huis)$|^https?://",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex OwnerPrefixPattern = new(
        @"^\s*(?<letter>[vc])\s*:\s*(?<rest>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex PdOkPointPattern = new(
        @"POINT\(\s*(?<lon>-?\d+(?:\.\d+)?)\s+(?<lat>-?\d+(?:\.\d+)?)\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Parses timed calendar events that have a physical address or match one of the train venues.</summary>
    public static List<AppointmentPlan> ParseAppointments(IEnumerable<JsonElement> events)
    {
        var plans = new List<AppointmentPlan>();
        foreach (var item in events)
        {
            var summary = Text(item, "summary")?.Trim();
            var startText = Text(item, "start");
            var endText = Text(item, "end");
            if (string.IsNullOrWhiteSpace(summary) || string.IsNullOrEmpty(startText) || string.IsNullOrEmpty(endText)) continue;
            if (!startText.Contains('T') || !endText.Contains('T')) continue;
            if (!DateTimeOffset.TryParse(startText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                || !DateTimeOffset.TryParse(endText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
                continue;
            if (end <= start) continue;

            var (ownerKey, personEntity, title) = ParseOwner(summary);
            if (ownerKey is "vincent" or "carleen")
            {
                var letter = ownerKey[0];
                if (WorkFromCalendar.IsWorkEvent(summary, letter) || WorkFromCalendar.IsDayOffEvent(summary, letter)
                    || WorkFromCalendar.NotAPlace.Any(word => summary.Contains(word, StringComparison.OrdinalIgnoreCase)))
                    continue;
            }
            else if (WorkFromCalendar.NotAPlace.Any(word => summary.Contains(word, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var location = Text(item, "location")?.Trim();
            var venue = MatchTrainVenue(summary, location);
            if (venue is { } matchedVenue)
            {
                var destinationLabel = string.IsNullOrWhiteSpace(location) ? matchedVenue.DisplayName : location;
                var key = ShortHash($"{ownerKey}|{start:O}|{title}|{destinationLabel}|train");
                plans.Add(new AppointmentPlan(key, ownerKey, personEntity, CleanRouteTitle(title), destinationLabel,
                    string.IsNullOrWhiteSpace(location) ? null : location, matchedVenue.SearchQuery, AppointmentTransport.Train, start, end));
                continue;
            }

            if (!HasUsableAddress(location)) continue;

            var carKey = ShortHash($"{ownerKey}|{start:O}|{title}|{location}|car");
            plans.Add(new AppointmentPlan(carKey, ownerKey, personEntity, CleanRouteTitle(title), location!,
                location, null, AppointmentTransport.Car, start, end));
        }
        return plans;
    }

    /// <summary>Picks at most one upcoming/current appointment per owner key within <see cref="RouteLookAhead"/>.</summary>
    public static List<AppointmentPlan> SelectActiveAppointments(IEnumerable<AppointmentPlan> all, DateTimeOffset now) =>
    [
        .. all
            .Where(a => a.End > now && a.Start - now <= RouteLookAhead)
            .GroupBy(a => a.OwnerKey)
            .Select(g => g.OrderBy(a => a.Start).First())
            .OrderBy(a => a.Start)
    ];

    /// <summary>
    /// Evaluates whether the dashboard departure alert should be visible right now.
    /// Shows from 1 hour before calculated departure time, latches once shown (even if traffic eases),
    /// and clears once the traveler is on their way or the appointment is over.
    /// </summary>
    public static AppointmentAlertDecision EvaluateAlert(
        AppointmentPlan appointment,
        AppointmentTravelEstimate? estimate,
        DateTimeOffset now,
        bool alreadyShown,
        bool isOnTheWay)
    {
        if (isOnTheWay || now >= appointment.End)
            return new AppointmentAlertDecision(false, null, "", "", "mdi:car-clock", "122, 162, 255", false, ClearLatch: true);

        var targetArrival = appointment.Start - ArrivalMargin;
        DateTimeOffset? departure = null;
        if (estimate is not null)
        {
            departure = appointment.Transport == AppointmentTransport.Train
                ? estimate.Departure ?? targetArrival - TimeSpan.FromMinutes(estimate.DurationMin)
                : targetArrival - TimeSpan.FromMinutes(estimate.DurationMin);
        }

        // Fallback trigger when route data hasn't arrived yet close to the appointment
        var showFrom = departure is { } dep
            ? dep - AlertLeadTime
            : targetArrival - AlertLeadTime;

        var shouldShow = alreadyShown || now >= showFrom;
        if (!shouldShow)
            return new AppointmentAlertDecision(false, departure, "", "", "mdi:car-clock", "122, 162, 255", false, ClearLatch: false);

        var startClock = Clock(appointment.Start);
        var isTrain = appointment.Transport == AppointmentTransport.Train;
        var icon = isTrain ? "mdi:train" : "mdi:car-clock";
        var modeIcon = isTrain ? "🚆" : "🚗";

        if (departure is not { } departAt)
        {
            return new AppointmentAlertDecision(
                true,
                null,
                $"Straks vertrekken · {appointment.Title}",
                $"Afspraak om {startClock} (10 min marge) · {modeIcon} reistijd ophalen… · {appointment.DestinationLabel}",
                icon,
                "255, 176, 96",
                Pulse: false,
                ClearLatch: false);
        }

        var leaveNow = departAt <= now;
        var untilDeparture = departAt - now;
        var title = leaveNow
            ? $"Nu vertrekken! · {appointment.Title}"
            : $"Vertrek om {Clock(departAt)} · {appointment.Title}";

        var durationRounded = (int)Math.Round(estimate!.DurationMin);
        var delayRounded = (int)Math.Round(estimate.DelayMin);
        var delayPart = delayRounded >= 1 ? $" (+{delayRounded} min)" : "";
        var linePart = isTrain && !string.IsNullOrWhiteSpace(estimate.LineSummary) ? $" ({estimate.LineSummary})" : "";
        var travelPart = $"{modeIcon} {FormatDuration(durationRounded)}{delayPart}{linePart}";
        var label = $"Afspraak om {startClock} (10 min marge) · {travelPart} · {appointment.DestinationLabel}";

        var color = leaveNow || untilDeparture <= TimeSpan.FromMinutes(5)
            ? "255, 107, 107"
            : untilDeparture <= TimeSpan.FromMinutes(15) || delayRounded >= 5
                ? "255, 176, 96"
                : "122, 162, 255";

        return new AppointmentAlertDecision(
            true,
            departAt,
            title,
            label,
            icon,
            color,
            Pulse: leaveNow,
            ClearLatch: false);
    }

    public static (string SearchQuery, string DisplayName)? MatchTrainVenue(string? summary, string? location)
    {
        var combined = $"{summary} {location}";
        foreach (var venue in TrainVenues)
        {
            if (venue.Pattern.IsMatch(combined))
                return (venue.SearchQuery, venue.DisplayName);
        }
        return null;
    }

    public static bool HasUsableAddress(string? location)
    {
        if (string.IsNullOrWhiteSpace(location)) return false;
        var trimmed = location.Trim();
        return trimmed.Length >= 3 && !NonAddressPattern.IsMatch(trimmed);
    }

    public static (double Lat, double Lon)? ParsePdokPoint(string? wkt)
    {
        if (string.IsNullOrWhiteSpace(wkt)) return null;
        var m = PdOkPointPattern.Match(wkt);
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups["lat"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
            || !double.TryParse(m.Groups["lon"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            return null;
        return (lat, lon);
    }

    private static (string OwnerKey, string PersonEntity, string Title) ParseOwner(string summary)
    {
        var match = OwnerPrefixPattern.Match(summary);
        if (match.Success)
        {
            var letter = char.ToLowerInvariant(match.Groups["letter"].Value[0]);
            var rest = match.Groups["rest"].Value.Trim();
            return letter == 'c'
                ? ("carleen", "person.carleen", rest)
                : ("vincent", "person.vincent_maarschalkerweerd", rest);
        }
        return ("samen", "person.vincent_maarschalkerweerd", summary.Trim());
    }

    /// <summary>Keeps route names clean and free of arrow separators that would confuse route direction parsing.</summary>
    private static string CleanRouteTitle(string title)
    {
        var cleaned = title.Replace("->", " ", StringComparison.Ordinal).Replace("=>", " ", StringComparison.Ordinal).Trim();
        return cleaned.Length > 45 ? cleaned[..45].TrimEnd() : cleaned;
    }

    private static string ShortHash(string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(hash)[..8];
    }

    private static string Clock(DateTimeOffset time) =>
        Extensions.SchedulerExtensions.ToDutchTime(time).ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string FormatDuration(int minutes)
    {
        if (minutes < 60) return $"{minutes} min";
        var h = minutes / 60;
        var m = minutes % 60;
        return m == 0 ? $"{h} u" : $"{h} u {m} min";
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
