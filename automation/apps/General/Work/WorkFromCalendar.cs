using System.Globalization;
using System.Reactive.Concurrency;
using System.Text.RegularExpressions;
using Automation.Configuration;
using Automation.Models.Persons;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Work;

/// <summary>
/// Puts work days in the work schedule from the calendar, for everyone who switched <c>werk_uit_agenda_{person}</c> on (Carleen from the
/// start). An event called "C: werk" (Carleen) or "V: werk" (Vincent) makes that day Kantoor, with the times of the event when it has any;
/// capitals and spaces do not matter. At 23:50 the events of tomorrow are read; the button <c>sync_agenda_{person}</c> reads today and the
/// next six days right away. At 00:05 a day that was set this way and is over goes back to Vrij. A weekday that was not set from the
/// calendar is left alone.
/// <para>
/// An event "V: vrij" or "V: vakantie" ("C: ..." for Carleen) makes the days it covers Vrij, whether the work comes from the calendar or not;
/// after the day the weekday gets its old setting back. Every other event starting with the letter ("C: Tandarts") is an appointment: the
/// next one of today that is not over yet is kept in <c>input_text.afspraak_{person}</c> ("start|end|title", both "yyyy-MM-dd HH:mm"), which the dashboard uses to show the
/// other routes of that person in time.
/// </para>
/// </summary>
[NetDaemonApp(Id = nameof(WorkFromCalendar))]
public class WorkFromCalendar : BaseApp
{
    public const string StoreKey = "WorkFromCalendar";
    public const string CarleenCalendar = "calendar.carleen_vincent";

    private readonly IDataRepository _storage;

    /// <summary>The people whose work can come from the calendar: the helper name, the letter in the title of the event and the schedule.</summary>
    private readonly (string Person, char Letter, WorkSchedule Schedule)[] _people;

    public WorkFromCalendar(
        IHaContext ha,
        ILogger<WorkFromCalendar> logger,
        INotify notify,
        IScheduler scheduler,
        IDataRepository storage,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        _storage = storage;
        _people = [("vincent", 'v', VincentSchedule), ("carleen", 'c', CarleenSchedule)];

        Scheduler.ScheduleCronNl("50 23 * * *", () => SyncAsync(1, 1).FireAndForget(Logger));
        Scheduler.ScheduleCronNl("05 0 * * *", ResetDaysThatAreOver);
        // The appointments of today come and go during the day; the days themselves are only set at night, on the button or at a restart
        Scheduler.SchedulePeriodic(TimeSpan.FromMinutes(30), () => SyncAsync(0, 0, applyDays: false).FireAndForget(Logger));
        foreach (var (person, _, _) in _people)
        {
            var name = person;
            // An input_button's state is the time of the last press; creating it at startup gives "unknown", which is not a press
            new Entity(HaContext, $"input_button.sync_agenda_{name}").StateChanges().Where(x => DateTimeOffset.TryParse(x.New?.State, out _))
                .Subscribe(_ => SyncAsync(0, 6, name).FireAndForget(Logger));
        }
        // After a restart the nightly steps may have been missed; both are safe to repeat
        ResetDaysThatAreOver();
        SyncAsync(1, 1).FireAndForget(Logger);
        SyncAsync(0, 0, applyDays: false).FireAndForget(Logger);
    }

    /// <summary>Whether the title of an event says "C: werk" (or the letter of somebody else), with any capitals and spaces.</summary>
    public static bool IsWorkEvent(string? summary, char letter = 'c') =>
        summary != null && Regex.IsMatch(summary, $@"^\s*{letter}\s*:\s*werk\b", RegexOptions.IgnoreCase);

    /// <summary>Whether the title of an event says "V: vrij" or "V: vakantie" (or the letter of somebody else).</summary>
    public static bool IsDayOffEvent(string? summary, char letter = 'c') =>
        summary != null && Regex.IsMatch(summary, $@"^\s*{letter}\s*:\s*(vrij|vakantie)\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// Items in the calendar that are a reminder and not a place to be: they never bring the routes of the person on Home (no "has to go home" or
    /// travel advice). A word of the title is enough ("C: Beschikbaarheid invullen").
    /// </summary>
    public static readonly string[] NotAPlace = ["beschikbaarheid"];

    /// <summary>Whether the title of an event says "V: vakantie" (or the letter of somebody else): the person is on vacation, not only free.</summary>
    public static bool IsVacationEvent(string? summary, char letter = 'c') =>
        summary != null && Regex.IsMatch(summary, $@"^\s*{letter}\s*:\s*vakantie\b", RegexOptions.IgnoreCase);

    /// <summary>Whether the title is an appointment of the person: "C: something" that is neither work, a day off nor just a reminder.</summary>
    public static bool IsAppointment(string? summary, char letter = 'c') =>
        summary != null && Regex.IsMatch(summary, $@"^\s*{letter}\s*:\s*\S", RegexOptions.IgnoreCase)
        && !IsWorkEvent(summary, letter) && !IsDayOffEvent(summary, letter)
        && !NotAPlace.Any(word => summary.Contains(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the person's work comes from the calendar: switched on, or (for Carleen) not switched off.</summary>
    private bool FromCalendar(string person)
    {
        var state = HaContext.GetState($"input_boolean.werk_uit_agenda_{person}")?.State;
        return state == "on" || (state == null && person == "carleen");
    }

    /// <summary>Reads the events of the days <paramref name="fromDay"/> to <paramref name="toDay"/> from today and sets those days to Kantoor.</summary>
    private async Task SyncAsync(int fromDay, int toDay, string? onlyPerson = null, bool applyDays = true)
    {
        try
        {
            var today = Scheduler.NowNl().Date;
            var response = await HaContext.CallServiceWithResponseAsync("calendar", "get_events", ServiceTarget.FromEntity(CarleenCalendar),
                new Dictionary<string, object>
                {
                    ["start_date_time"] = today.AddDays(fromDay).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                    ["end_date_time"] = today.AddDays(toDay + 1).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)
                });
            if (response is not { } root || !root.TryGetProperty(CarleenCalendar, out var calendar) || !calendar.TryGetProperty("events", out var events)) return;
            var items = events.EnumerateArray().ToList();

            foreach (var (person, letter, schedule) in _people)
            {
                if (onlyPerson != null && onlyPerson != person) continue;
                if (applyDays)
                    for (var day = fromDay; day <= toDay; day++)
                        ApplyDay(person, letter, schedule, today.AddDays(day), items, FromCalendar(person));
                if (fromDay == 0) PublishAppointment(person, letter, items);
                if (fromDay == 0) ApplyVacation(person, letter, schedule, today, items);
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not read the work from the calendar");
        }
    }

    /// <summary>
    /// "V: vakantie" (or "C: vakantie") covering today puts the vacation switch of that person on; when the event is over the calendar puts it off again,
    /// but only when it was the calendar that put it on: a vacation that was switched on by hand stays.
    /// </summary>
    private void ApplyVacation(string person, char letter, WorkSchedule schedule, DateTime today, List<JsonElement> items)
    {
        var covered = items.Any(item => IsVacationEvent(SummaryOf(item), letter) && Covers(item, today));
        var store = _storage.Get<WorkCalendarStore>(StoreKey) ?? new WorkCalendarStore();
        var fromCalendar = store.VacationFromCalendar.Contains(person);

        if (covered && schedule.Vacation.IsOff())
        {
            Logger.LogInformation("{Person} is on vacation according to the calendar", person);
            schedule.Vacation.TurnOn();
            if (!fromCalendar) store.VacationFromCalendar.Add(person);
            _storage.Save(StoreKey, store);
        }
        else if (!covered && fromCalendar)
        {
            if (schedule.Vacation.IsOn())
            {
                Logger.LogInformation("The vacation of {Person} in the calendar is over", person);
                schedule.Vacation.TurnOff();
            }
            store.VacationFromCalendar.Remove(person);
            _storage.Save(StoreKey, store);
        }
    }

    private void ApplyDay(string person, char letter, WorkSchedule schedule, DateTime date, List<JsonElement> items, bool fromCalendar)
    {
        if (items.Any(item => IsDayOffEvent(SummaryOf(item), letter) && Covers(item, date)))
        {
            SetDayOff(person, schedule, date);
            return;
        }
        if (!fromCalendar) return;

        TimeSpan? start = null, end = null;
        var found = false;
        foreach (var item in items)
        {
            if (!IsWorkEvent(item.TryGetProperty("summary", out var s) ? s.GetString() : null, letter) || !StartsOn(item, date)) continue;
            found = true;
            if (TimeOf(item, "start") is { } begin && (start == null || begin < start)) start = begin;
            if (TimeOf(item, "end") is { } finish && (end == null || finish > end)) end = finish;
        }
        if (!found) return;

        var store = _storage.Get<WorkCalendarStore>(StoreKey) ?? new WorkCalendarStore();
        var dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        store.Entries.RemoveAll(e => e.Person == person && e.Date == dateText);
        store.Entries.Add(new WorkCalendarEntry { Person = person, Date = dateText, Start = Format(start), End = Format(end) });
        _storage.Save(StoreKey, store);

        var setting = schedule.WorkDaySetting(date.DayOfWeek);
        if (setting.State != WorkSchedule.Office)
        {
            new InputSelectEntity(HaContext, setting.EntityId).SelectOption(WorkSchedule.Office);
            Logger.LogInformation("{Person} works on {Date} according to the calendar: {Day} is Kantoor", person, dateText, WorkSchedule.DayNames[date.DayOfWeek]);
        }
    }

    private static string? SummaryOf(JsonElement item) => item.TryGetProperty("summary", out var s) ? s.GetString() : null;

    /// <summary>Makes the weekday of this date Vrij and remembers what it was, to give it back when the day is over.</summary>
    private void SetDayOff(string person, WorkSchedule schedule, DateTime date)
    {
        var setting = schedule.WorkDaySetting(date.DayOfWeek);
        if (setting.State == WorkSchedule.Off) return;

        var store = _storage.Get<WorkCalendarStore>(StoreKey) ?? new WorkCalendarStore();
        var dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        store.Entries.RemoveAll(e => e.Person == person && e.Date == dateText);
        store.Entries.Add(new WorkCalendarEntry { Person = person, Date = dateText, Kind = WorkCalendarEntry.DayOffKind, Previous = setting.State });
        _storage.Save(StoreKey, store);
        new InputSelectEntity(HaContext, setting.EntityId).SelectOption(WorkSchedule.Off);
        Logger.LogInformation("{Person} is off on {Date} according to the calendar: {Day} is Vrij", person, dateText, WorkSchedule.DayNames[date.DayOfWeek]);
    }

    /// <summary>Keeps the next appointment of today that has not started yet in the helper of the person, or empties it.</summary>
    private void PublishAppointment(string person, char letter, List<JsonElement> items)
    {
        var now = Scheduler.Now;
        // The first appointment that is not over yet (one that has started stays until it ends, the person may still be on the way)
        var next = items
            .Where(item => IsAppointment(SummaryOf(item), letter) && TimeText(item, "start") != null && TimeText(item, "end") != null)
            .Select(item => (Start: DateTimeOffset.Parse(TimeText(item, "start")!, CultureInfo.InvariantCulture),
                End: DateTimeOffset.Parse(TimeText(item, "end")!, CultureInfo.InvariantCulture), Title: SummaryOf(item)!))
            .Where(x => x.End >= now)
            .OrderBy(x => x.Start)
            .Cast<(DateTimeOffset Start, DateTimeOffset End, string Title)?>()
            .FirstOrDefault();
        var value = next is { } n
            ? $"{Extensions.SchedulerExtensions.ToDutchTime(n.Start):yyyy-MM-dd HH:mm}|{Extensions.SchedulerExtensions.ToDutchTime(n.End):yyyy-MM-dd HH:mm}|{Regex.Replace(n.Title, @"^\s*\w\s*:\s*", "").Trim()}"
            : "";
        var entityId = $"input_text.afspraak_{person}";
        if ((HaContext.GetState(entityId)?.State ?? "") == value) return;
        new InputTextEntity(HaContext, entityId).SetValue(value.Length > 100 ? value[..100] : value);
    }

    /// <summary>The start or end of an event with a time; null for an all-day event.</summary>
    private static string? TimeText(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.GetString() is { } text && text.Contains('T') ? text : null;

    /// <summary>Whether an event covers this date: an all-day event from its first date up to (not including) its end, an event with a time by its start.</summary>
    private static bool Covers(JsonElement item, DateTime date)
    {
        if (!item.TryGetProperty("start", out var value) || value.GetString() is not { } text) return false;
        if (text.Contains('T')) return StartsOn(item, date);
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var first)) return false;
        var last = item.TryGetProperty("end", out var e) && e.GetString() is { } endText && !endText.Contains('T')
                   && DateTime.TryParse(endText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var exclusive)
            ? exclusive.AddDays(-1)
            : first;
        return date >= first && date <= last;
    }

    /// <summary>Whether an event starts on this date: an all-day event by its date, an event with a time by its date in Dutch time.</summary>
    private static bool StartsOn(JsonElement item, DateTime date)
    {
        if (!item.TryGetProperty("start", out var value) || value.GetString() is not { } text) return false;
        if (!text.Contains('T')) return text == date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
               && Extensions.SchedulerExtensions.ToDutchTime(time).Date == date;
    }

    /// <summary>The time of day of the start or end of an event, in Dutch time; null for an all-day event (a date without a time).</summary>
    private static TimeSpan? TimeOf(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value) || value.GetString() is not { } text || !text.Contains('T')) return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? Extensions.SchedulerExtensions.ToDutchTime(time).TimeOfDay
            : null;
    }

    private static string? Format(TimeSpan? time) => time?.ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    private void ResetDaysThatAreOver()
    {
        try
        {
            var store = _storage.Get<WorkCalendarStore>(StoreKey);
            if (store == null) return;
            var today = Scheduler.NowNl().Date;
            var over = store.Entries.Where(e => DateTime.TryParse(e.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d < today).ToList();
            foreach (var entry in over)
            {
                var day = DateTime.Parse(entry.Date, CultureInfo.InvariantCulture).DayOfWeek;
                var schedule = entry.Person == "carleen" ? CarleenSchedule : VincentSchedule;
                var setting = schedule.WorkDaySetting(day);
                if (entry.Kind == WorkCalendarEntry.DayOffKind)
                {
                    if (setting.State == WorkSchedule.Off && entry.Previous is { Length: > 0 } previous)
                        new InputSelectEntity(HaContext, setting.EntityId).SelectOption(previous);
                }
                else if (setting.State == WorkSchedule.Office)
                    new InputSelectEntity(HaContext, setting.EntityId).SelectOption(WorkSchedule.Off);
                store.Entries.Remove(entry);
            }
            if (over.Count > 0) _storage.Save(StoreKey, store);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not set the work days from the calendar back to Vrij");
        }
    }
}
