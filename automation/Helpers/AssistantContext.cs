using System.Globalization;
using Automation.apps.General.Work;
using Automation.Enum;
using Automation.Interfaces;
using Automation.Models.Persons;

namespace Automation.Helpers;

/// <summary>
/// What the assistant needs to know to answer a message of one of the two people: who they are (a WhatsApp number belongs to a person, so "ik"
/// and "mijn" mean that person), what day and time it is, where each of them is, and when each of them works today and tomorrow. It is put in
/// front of the message for the conversation agent, so "Hoe laat moet ik morgen werken?" can be answered.
/// </summary>
/// <param name="haContext">The Home Assistant context the places and work days are read from.</param>
/// <param name="storage">The data repository with the work days taken from the calendar.</param>
public sealed class AssistantContext(IHaContext haContext, IDataRepository storage)
{
    private static readonly CultureInfo Dutch = new("nl-NL");

    /// <summary>
    /// Builds the background for a message of a person.
    /// </summary>
    /// <param name="asker">Who sent the message.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The background as lines of text.</returns>
    public string Build(AssistantPerson asker, DateTimeOffset now)
    {
        var local = Extensions.SchedulerExtensions.ToDutchTime(now).DateTime;
        var other = AssistantPeople.Other(asker);
        var store = storage.Get<WorkCalendarStore>(WorkFromCalendar.StoreKey);

        return string.Join('\n',
        [
            "Achtergrond over de situatie (gebruik die alleen als het bericht erover gaat, en noem hem niet ongevraagd):",
            $"- Je praat via WhatsApp met {asker.Name}, het telefoonnummer is bekend. \"Ik\", \"mij\" en \"mijn\" in het bericht gaan over {asker.Name}. " +
            $"{other.Name} is de partner van {asker.Name}.",
            $"- Het is nu {WorkSchedule.DayNames[local.DayOfWeek]} {local.ToString("d MMMM yyyy", Dutch)}, {local.ToString("HH:mm", Dutch)} uur.",
            Describe(asker, local, store),
            Describe(other, local, store)
        ]);
    }

    private string Describe(AssistantPerson person, DateTime local, WorkCalendarStore? store)
    {
        var schedule = new WorkSchedule(haContext, person.Id);
        var lines = new List<string> { $"- {person.Name}: {Place(person)}." };
        if (schedule.IsOnLeave) lines.Add($"{person.Name} heeft nu vrij of vakantie.");
        lines.Add(DayLine(person, schedule, store, local.Date, "Vandaag"));
        lines.Add(DayLine(person, schedule, store, local.Date.AddDays(1), "Morgen"));
        lines.Add($"De vaste week: {Week(schedule)}.");
        return string.Join(' ', lines);
    }

    /// <summary>Where the person is now, as the person entity says it: "thuis", "bij Werk" (the name of a zone), or on the way.</summary>
    private string Place(AssistantPerson person) => haContext.GetState(person.EntityId)?.State switch
    {
        "home" => "nu thuis",
        "not_home" => "nu niet thuis (onderweg of ergens anders)",
        null or "" or "unknown" or "unavailable" => "de plek is nu niet bekend",
        var zone => $"nu bij {zone}"
    };

    /// <summary>One day: whether the person works, where, and from when to when (the calendar event of that day, otherwise their own hours).</summary>
    private string DayLine(AssistantPerson person, WorkSchedule schedule, WorkCalendarStore? store, DateTime date, string label)
    {
        var day = WorkSchedule.DayNames[date.DayOfWeek];
        var kind = schedule.GetWorkDay(date.DayOfWeek);
        if (kind == WorkDay.Off) return $"{label} ({day}) is {person.Name} vrij.";

        var fromCalendar = haContext.GetState($"input_boolean.werk_uit_agenda_{person.Id}")?.State == "on";
        var dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var entry = fromCalendar ? store?.Entries.FirstOrDefault(e => e.Person == person.Id && e.Date == dateText) : null;
        var (start, end) = schedule.HoursOf(entry);
        return $"{label} ({day}) werkt {person.Name} {(kind == WorkDay.Office ? "op kantoor" : "thuis")} van {Clock(start)} tot {Clock(end)}.";
    }

    /// <summary>The setting of every weekday, as "ma kantoor, di thuis, wo vrij".</summary>
    private static string Week(WorkSchedule schedule) =>
        string.Join(", ", WorkSchedule.DayNames.Select(day =>
            $"{day.Value[..2]} {schedule.WorkDaySetting(day.Key).State?.ToLowerInvariant() switch { "kantoor" => "kantoor", "thuis" => "thuis", _ => "vrij" }}"));

    private static string Clock(TimeSpan time) => $"{time.Hours:00}:{time.Minutes:00}";
}
