namespace Automation.Models.Advent;

/// <summary>
/// An advent calendar with a door to open every day (mostly one on the internet), as it is kept in storage.
/// </summary>
/// <param name="Id">A short id the dashboard uses to point at the calendar.</param>
/// <param name="Name">What the list shows.</param>
/// <param name="Url">The link to the calendar (http or https), or null for a calendar without one (a paper one, or a reminder).</param>
/// <param name="OpenedOn">The day the calendar was last ticked off. It counts as opened when that is today, so the list starts empty again every day without anything having to reset it.</param>
public sealed record AdventCalendar(string Id, string Name, string? Url, DateOnly? OpenedOn = null)
{
    /// <summary>Whether the calendar was ticked off on this day.</summary>
    public bool IsOpenedOn(DateOnly day) => OpenedOn == day;
}
