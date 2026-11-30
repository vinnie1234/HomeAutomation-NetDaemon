using Automation.Models.Persons;
using Automation.Models.Traffic;

namespace Automation.Helpers;

/// <summary>
/// Turns what the AI understood of a message (<see cref="TrafficQuestion"/>) into a question the commute app can answer.
/// </summary>
public static class TrafficRequests
{
    /// <summary>
    /// Makes the question.
    /// </summary>
    /// <param name="question">What the AI understood.</param>
    /// <param name="asker">Who sent the message.</param>
    /// <returns>The question.</returns>
    public static TrafficRequest From(TrafficQuestion question, AssistantPerson asker) => new(
        asker,
        AssistantPeople.ById(question.Who) ?? asker,
        question.Direction switch { "naar_kantoor" => CommuteDirection.ToWork, "naar_huis" => CommuteDirection.ToHome, _ => null },
        question.Mode switch { "auto" => TrafficMode.Car, "ov" => TrafficMode.Transit, "beide" => TrafficMode.Both, _ => TrafficMode.Default },
        RouteNamed(question.Route),
        question.ShowRoutes);

    /// <summary>
    /// "Naar Vincent" is not the name of a route: it is the way to where that person is, which the choice of route already looks at, so it is left out.
    /// </summary>
    private static string? RouteNamed(string? route)
    {
        var name = route?.Trim();
        if (name?.StartsWith("naar ", StringComparison.OrdinalIgnoreCase) == true) name = name["naar ".Length..].Trim();
        return string.IsNullOrEmpty(name) || AssistantPeople.ById(name) is not null ? null : route;
    }
}
