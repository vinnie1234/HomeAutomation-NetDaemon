using Automation.apps.General.System;
using Automation.Enum;

namespace Automation.Models.Persons;

/// <summary>
/// The work schedule of one person, from their own helpers (created by <see cref="HelperManager"/>):
/// <list type="bullet">
/// <item><c>input_select.werkdag_{person}_{dag}</c>: per day of the week (weekend included) Vrij, Thuis or Kantoor</item>
/// <item><c>input_boolean.vrij_{person}</c>: a day off now and then (holiday at home)</item>
/// <item><c>input_datetime.opstaan_kantoor_{person}</c> / <c>opstaan_thuiswerk_{person}</c>: when the house wakes up</item>
/// <item><c>input_datetime.werk_start_{person}</c> / <c>werk_eind_{person}</c>: the working hours</item>
/// <item><c>input_boolean.working{person}</c>: whether the person is working right now</item>
/// </list>
/// A day off, being on vacation yourself (<c>input_boolean.vakantie_{person}</c>) and the vacation of the whole house (<c>input_boolean.onvacation</c>,
/// shared) are always days off.
/// </summary>
public class WorkSchedule
{
    /// <summary>The day names the helpers use.</summary>
    public static readonly IReadOnlyDictionary<DayOfWeek, string> DayNames = new Dictionary<DayOfWeek, string>
    {
        [DayOfWeek.Monday] = "maandag",
        [DayOfWeek.Tuesday] = "dinsdag",
        [DayOfWeek.Wednesday] = "woensdag",
        [DayOfWeek.Thursday] = "donderdag",
        [DayOfWeek.Friday] = "vrijdag",
        [DayOfWeek.Saturday] = "zaterdag",
        [DayOfWeek.Sunday] = "zondag"
    };

    public const string Off = "Vrij";
    public const string Home = "Thuis";
    public const string Office = "Kantoor";

    /// <summary>The ways to get to the office, as options of <c>input_select.vervoer_{person}_{dag}</c>.</summary>
    public const string Car = "Auto";
    public const string PublicTransport = "OV";

    /// <summary>The choice for today that follows the weekday settings: <c>input_select.vervoer_vandaag_{person}</c>.</summary>
    public const string FollowSchedule = "Volgens schema";

    /// <summary>
    /// How the person goes to the office today: what was chosen for today on the dashboard (the car instead of public transport, or the
    /// other way around) when that is set, otherwise the setting of this weekday.
    /// </summary>
    public string TransportToday(DayOfWeek today) =>
        new InputSelectEntity(_haContext, $"input_select.vervoer_vandaag_{_person}").State switch
        {
            Car => Car,
            PublicTransport => PublicTransport,
            _ => Transport(today)
        };

    /// <summary>How the person goes to the office on a day of the week; the car while nothing is set.</summary>
    public string Transport(DayOfWeek day) =>
        new InputSelectEntity(_haContext, $"input_select.vervoer_{_person}_{DayNames[day]}").State == PublicTransport ? PublicTransport : Car;

    /// <summary>The wake-up time on an office day while <see cref="WakeUpOffice"/> has no value.</summary>
    public static readonly TimeSpan DefaultWakeUpOffice = new(7, 15, 0);

    /// <summary>The start of the working day while <see cref="WorkStart"/> has no value.</summary>
    public static readonly TimeSpan DefaultWorkStart = new(8, 30, 0);

    /// <summary>The end of the working day while <see cref="WorkEnd"/> has no value.</summary>
    public static readonly TimeSpan DefaultWorkEnd = new(17, 0, 0);

    private readonly IHaContext _haContext;
    private readonly string _person;

    /// <param name="haContext">The Home Assistant context.</param>
    /// <param name="person">The person as used in the helper ids: <c>vincent</c> or <c>carleen</c>.</param>
    public WorkSchedule(IHaContext haContext, string person)
    {
        _haContext = haContext;
        _person = person;
    }

    public InputBooleanEntity Working => new(_haContext, $"input_boolean.working{_person}");
    public InputBooleanEntity DayOff => new(_haContext, $"input_boolean.vrij_{_person}");

    /// <summary>The person is on vacation (their own switch; both on means the whole house is on vacation, see <c>VacationManager</c>).</summary>
    public InputBooleanEntity Vacation => new(_haContext, $"input_boolean.vakantie_{_person}");
    public InputDatetimeEntity WakeUpOffice => new(_haContext, $"input_datetime.opstaan_kantoor_{_person}");
    public InputDatetimeEntity WakeUpHomeWork => new(_haContext, $"input_datetime.opstaan_thuiswerk_{_person}");

    /// <summary>The wake-up time on an office day, or <see cref="DefaultWakeUpOffice"/> while the helper has no value.</summary>
    public TimeSpan WakeUpOfficeTime => Extensions.SchedulerExtensions.ParseTimeOfDay(WakeUpOffice.State) ?? DefaultWakeUpOffice;
    public InputDatetimeEntity WorkStart => new(_haContext, $"input_datetime.werk_start_{_person}");
    public InputDatetimeEntity WorkEnd => new(_haContext, $"input_datetime.werk_eind_{_person}");

    /// <summary>
    /// The working hours of a day: those of the calendar event of that day when there is one with times, otherwise the person's own
    /// (<see cref="WorkStart"/> and <see cref="WorkEnd"/>), otherwise the defaults.
    /// </summary>
    /// <param name="entry">The calendar entry of that day, or null.</param>
    /// <returns>When the working day starts and ends.</returns>
    public (TimeSpan Start, TimeSpan End) HoursOf(WorkCalendarEntry? entry) =>
        (Extensions.SchedulerExtensions.ParseTimeOfDay(entry?.Start) ?? Extensions.SchedulerExtensions.ParseTimeOfDay(WorkStart.State) ?? DefaultWorkStart,
            Extensions.SchedulerExtensions.ParseTimeOfDay(entry?.End) ?? Extensions.SchedulerExtensions.ParseTimeOfDay(WorkEnd.State) ?? DefaultWorkEnd);

    /// <summary>The setting of a day of the week.</summary>
    public InputSelectEntity WorkDaySetting(DayOfWeek day) => new(_haContext, $"input_select.werkdag_{_person}_{DayNames[day]}");

    /// <summary>Whether the person has a day off or is on vacation, regardless of the weekday.</summary>
    public bool IsOnLeave => DayOff.IsOn() || Vacation.IsOn() || new InputBooleanEntity(_haContext, "input_boolean.onvacation").IsOn();

    /// <summary>What kind of day the given weekday is. Unknown settings count as a day off, so nothing starts by mistake.</summary>
    public WorkDay GetWorkDay(DayOfWeek day)
    {
        if (IsOnLeave) return WorkDay.Off;

        return WorkDaySetting(day).State switch
        {
            Office => WorkDay.Office,
            Home => WorkDay.Home,
            _ => WorkDay.Off
        };
    }

    public bool IsOfficeDay(DayOfWeek day) => GetWorkDay(day) == WorkDay.Office;
    public bool IsHomeWorkDay(DayOfWeek day) => GetWorkDay(day) == WorkDay.Home;
    public bool IsDayOff(DayOfWeek day) => GetWorkDay(day) == WorkDay.Off;
}
