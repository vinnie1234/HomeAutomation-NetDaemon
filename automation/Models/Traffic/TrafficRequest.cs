using Automation.Models.Persons;

namespace Automation.Models.Traffic;

/// <summary>By which means a question about the traffic wants the answer.</summary>
public enum TrafficMode
{
    /// <summary>Not said: the way of the day (see the transport settings of the weekdays).</summary>
    Default,

    /// <summary>By car.</summary>
    Car,

    /// <summary>By public transport.</summary>
    Transit,

    /// <summary>Both.</summary>
    Both
}

/// <summary>
/// A question about the traffic, as it comes from a WhatsApp message.
/// </summary>
/// <param name="Asker">Who asked.</param>
/// <param name="Subject">Whose trip it is (the asker or the other person).</param>
/// <param name="Direction">To the office or home, when the message said so; otherwise null and where the subject is decides.</param>
/// <param name="Mode">By which means.</param>
/// <param name="Route">The name of a place or route the message named, or null.</param>
/// <param name="ShowRoutes">Whether the asker wants to know which routes there are.</param>
public sealed record TrafficRequest(AssistantPerson Asker, AssistantPerson Subject, CommuteDirection? Direction, TrafficMode Mode, string? Route, bool ShowRoutes);
