using System.Text.RegularExpressions;
using Automation.Helpers;
using Automation.Models.Persons;
using Automation.Models.Traffic;

namespace Automation.apps.General.Work;

/// <summary>
/// Answers to questions about the traffic that come in over WhatsApp ("hoe is het verkeer?", "en met de trein?", "hoe komt Carleen thuis?"). The
/// assistant lets the AI understand the message (<see cref="TrafficRequest"/>); here the route is chosen from where the person is and what the
/// day looks like (<see cref="TrafficRouteChooser"/>), and the message is built like the planned messages are.
/// </summary>
public partial class CommuteReport
{
    /// <summary>What to add to an answer: another route can always be asked for, in any words.</summary>
    private const string OtherRouteHint = "💬 Een andere route? Zeg het gerust (\"met de trein\", \"naar huis\", \"welke routes zijn er?\").";

    /// <summary>The names in a route name that mark where it starts and ends: "Thuis -> Werk", "Huis => Werk", "Thuis - Kantoor".</summary>
    [GeneratedRegex(@"^(?<from>.+?)\s*(?:->|=>|\s-\s)\s*(?<to>.+)$")]
    private static partial Regex FromToRegex();

    private async Task<string?> AnswerAsync(TrafficRequest request)
    {
        try
        {
            if (_commuters.FirstOrDefault(c => c.Id == request.Subject.Id) is not { } commuter) return null;

            var choice = TrafficRouteChooser.Choose(RoutesOf(commuter), SituationOf(commuter), request);
            return choice.Question ?? await TellAboutAsync(request, commuter, choice);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not answer the question about the traffic of {Person}", request.Subject.Id);
            return null;
        }
    }

    /// <summary>The message about the chosen trip, with a line about whose trip it is when the asker asked about the other person.</summary>
    private async Task<string> TellAboutAsync(TrafficRequest request, Commuter commuter, RouteChoice choice)
    {
        var trip = choice.Routes[0];
        var car = choice.Routes.FirstOrDefault(route => !route.IsTransit);
        var transit = choice.Routes.FirstOrDefault(route => route.IsTransit);

        // A trip to or from the office goes by that name, and has the time to be there; any other trip is named as it is
        var direction = trip.Direction ?? CommuteDirection.ToWork;
        var title = trip.Direction == null ? trip.Title : null;
        var target = title == null ? TargetTime(commuter, direction) : null;
        var side = title == null ? Side(direction) : "other";

        var parts = await BuildPartsAsync(commuter, direction, car?.Prefix, transit?.Prefix, title, target, side, AssistantPeople.Other(request.Asker).Name);
        var lines = new List<string>();
        if (request.Subject != request.Asker) lines.Add($"👤 *Verkeer voor {request.Subject.Name}*");
        if (choice.Note is { } note) lines.Add($"ℹ️ {note}");
        lines.AddRange(parts);
        lines.Add(OtherRouteHint);
        return string.Join("\n\n", lines);
    }

    /// <summary>All routes of the person: the car routes (ANWB File) and the public transport routes (9292 OV), with what their names say.</summary>
    private List<TrafficRoute> RoutesOf(Commuter commuter)
    {
        var routes = new List<TrafficRoute>();
        foreach (var entity in HaContext.GetAllEntities())
        {
            var id = entity.EntityId;
            var isCar = id.StartsWith("sensor.anwb_route_", StringComparison.Ordinal) && id.EndsWith("_route", StringComparison.Ordinal);
            var isTransit = id.StartsWith("sensor.9292_", StringComparison.Ordinal) && id.EndsWith("_lijnen", StringComparison.Ordinal);
            if ((!isCar && !isTransit) || entity.EntityState?.AttributesJson is not { ValueKind: JsonValueKind.Object } a || Text(a, "person") != commuter.PersonId) continue;

            var title = RouteTitle(Text(a, "friendly_name") ?? id);
            var match = FromToRegex().Match(title);
            var from = match.Success ? match.Groups["from"].Value : title;
            var to = match.Success ? match.Groups["to"].Value : title;
            GeoPoint? origin = isCar && Point(a, "origin") is { } point && point != default ? point : null;
            routes.Add(new TrafficRoute(isCar ? id[..^"_route".Length] : id[..^"_lijnen".Length], isTransit, title, from, to,
                CommuteMessage.DirectionOfName(title), origin));
        }

        // A public transport route has no coordinates: the car route of the same trip says where it starts
        return [.. routes.Select(route => route.Origin != null ? route
            : route with { Origin = routes.FirstOrDefault(other => other.Title == route.Title && other.Origin != null)?.Origin })];
    }

    /// <summary>Where the person is, whether it is an office day, and how they go today.</summary>
    private TrafficSituation SituationOf(Commuter commuter)
    {
        var person = HaContext.GetState(commuter.PersonId);
        var other = _commuters.First(c => c.Id != commuter.Id);
        var day = Scheduler.NowNl().DayOfWeek;
        GeoPoint? position = person?.AttributesJson is { } a && Number(a, "latitude") is { } lat && Number(a, "longitude") is { } lon ? new GeoPoint(lat, lon) : null;

        return new TrafficSituation(position, person?.State == "home", IsAtOffice(commuter), commuter.Schedule.IsOfficeDay(day),
            commuter.Schedule.TransportToday(day) == WorkSchedule.PublicTransport, PlaceOf(other));
    }

    /// <summary>Where a person is as the answer needs it: "thuis", "werk" (the office), the name of another zone, or null when that is not known.</summary>
    private string? PlaceOf(Commuter commuter)
    {
        var state = HaContext.GetState(commuter.PersonId)?.State;
        if (state is null or "" or "unknown" or "unavailable" or "not_home") return null;
        return state == "home" ? "thuis" : IsAtOffice(commuter) ? "werk" : state;
    }
}
