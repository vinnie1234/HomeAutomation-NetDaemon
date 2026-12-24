using System.Reactive.Concurrency;
using Automation.apps.General.Work;
using Automation.Configuration;
using Automation.Core;
using Automation.Models.Persons;
using Microsoft.Extensions.Options;

namespace Automation.apps;

public class BaseApp : IDisposable
{
    private const int FullBrightnessPct = 100;
    private static readonly TimeSpan DefaultLightOffDelay = TimeSpan.FromMinutes(5);

    internal readonly Entities Entities;
    internal readonly ILogger Logger;
    internal readonly INotify Notify;
    internal readonly IScheduler Scheduler;
    internal readonly IServices Services;
    internal readonly IHaContext HaContext;
    protected readonly AppConfig AppConfig;

    internal readonly VincentModel Vincent;
    internal readonly CarleenModel Carleen;
    internal readonly HouseSitterModel HouseSitter;

    /// <summary>The work schedules of Vincent and Carleen (office, home or off per weekday, days off, working hours).</summary>
    internal readonly WorkSchedule VincentSchedule;
    internal readonly WorkSchedule CarleenSchedule;

    /// <summary>
    /// True when the house should behave in night/quiet mode.
    /// This is when Vincent is sleeping, OR when Carleen is home and sleeping.
    /// Use this for rooms near the bedroom (hall, bathroom) where Carleen's sleep matters.
    /// </summary>
    protected bool IsSleepMode => Vincent.IsSleeping || (Carleen.IsSleeping && (Carleen.IsHome || Carleen.State == "home"));

    /// <summary>
    /// True only when Vincent himself is sleeping, regardless of Carleen.
    /// Use this for living spaces (e.g. the living room) that should stay active when Vincent is
    /// awake even if Carleen is still asleep in the bedroom.
    /// </summary>
    protected bool IsVincentSleepMode => Vincent.IsSleeping;

    /// <summary>
    /// True on the morning of an office day of Vincent or Carleen: from their office wake-up time (never earlier) until they
    /// leave (at the latest 12:00), while they are home and awake. They have to get ready, so the lights then work as usual,
    /// also when the other one still sleeps.
    /// </summary>
    protected bool IsOfficeMorning =>
        IsOfficeMorningOf(Vincent, VincentSchedule) || IsOfficeMorningOf(Carleen, CarleenSchedule);

    /// <summary>
    /// <see cref="IsSleepMode"/> for the lights: dimmed and off quickly while someone sleeps, except on an
    /// <see cref="IsOfficeMorning"/>.
    /// </summary>
    protected bool IsLightSleepMode
    {
        get
        {
            var sleep = IsSleepMode;
            var office = IsOfficeMorning;
            var homeWork = IsHomeWorkDaytime;
            var night = sleep && !office && !homeWork;
            // The activity log shows these as the conditions of the lights: why it is dim, or why it is not
            ActivityContext.Note(sleep
                ? $"Iemand slaapt ({(Vincent.IsSleeping ? "Vincent" : "Carleen")}), dus de nachtstand, tenzij: kantoorochtend {(office ? "ja" : "nee")}, thuiswerkdag overdag {(homeWork ? "ja" : "nee")} → {(night ? "nachtstand" : "dagstand")}"
                : "Niemand slaapt: dagstand");
            return night;
        }
    }

    /// <summary>
    /// A day Vincent works at home, from his wake-up time (<c>opstaan_thuiswerk</c>, 08:00 while it has no value) until 18:00, while he is
    /// home and awake: he is up and working, so the lights work as usual, also when Carleen still sleeps.
    /// </summary>
    protected bool IsHomeWorkDaytime
    {
        get
        {
            var now = Scheduler.NowNl();
            var from = Extensions.SchedulerExtensions.ParseTimeOfDay(VincentSchedule.WakeUpHomeWork.State) ?? new TimeSpan(8, 0, 0);
            return Vincent is { IsHome: true, IsSleeping: false } && VincentSchedule.IsHomeWorkDay(now.DayOfWeek)
                   && now.TimeOfDay >= from && now.TimeOfDay < new TimeSpan(18, 0, 0);
        }
    }

    private bool IsOfficeMorningOf(IPerson person, WorkSchedule schedule)
    {
        var now = Scheduler.NowNl();
        return person is { IsHome: true, IsSleeping: false } && schedule.IsOfficeDay(now.DayOfWeek)
               && now.TimeOfDay >= schedule.WakeUpOfficeTime && now.TimeOfDay < new TimeSpan(12, 0, 0);
    }

    /// <summary>Everyone who is home sleeps (and someone is home).</summary>
    protected bool AllAsleep =>
        (Vincent.IsHome || Carleen.IsHome) &&
        (!Vincent.IsHome || Vincent.IsSleeping) &&
        (!Carleen.IsHome || Carleen.IsSleeping);

    /// <summary>
    /// True when we're on vacation, nobody is home and the house sitter isn't there either.
    /// Motion is then not caused by a resident, so automations must not turn on lights.
    /// </summary>
    protected bool IsHouseUnattended =>
        Entities.InputBoolean.Onvacation.IsOn() &&
        Entities.InputBoolean.Away.IsOn() &&
        !HouseSitter.IsHome;

    /// <param name="config">The app configuration, from which <see cref="Vincent"/> and <see cref="Carleen"/> get their WhatsApp IDs.</param>
    protected BaseApp(
        IHaContext haContext,
        ILogger logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config)
    {
        AppConfig = config.Value;

        // Everything the app does in Home Assistant goes through this wrapper, which also writes it to the activity log
        var people = new Dictionary<string, string>();
        if (AppConfig.Whatsapp.Vincent is { Length: > 0 } vincentJid) people[vincentJid] = "vincent";
        if (AppConfig.Whatsapp.Carleen is { Length: > 0 } carleenJid) people[carleenJid] = "carleen";
        haContext = new ActivityHaContext(haContext, GetType().Name, people, ActivityLog.RoomOfApp(GetType()));

        HaContext = haContext;
        Logger = logger;
        Notify = notify;
        // What runs at a planned time knows it was the time that made it run (see ActivityTrigger)
        Scheduler = new ActivityScheduler(scheduler);
        Entities = new Entities(haContext);
        Services = new Services(haContext);

        Vincent = new VincentModel(Entities, config);
        Carleen = new CarleenModel(Entities, config);
        HouseSitter = new HouseSitterModel(Entities);
        VincentSchedule = new WorkSchedule(haContext, "vincent");
        CarleenSchedule = new WorkSchedule(haContext, "carleen");
    }
    
    protected int GetMotionBrightness(Helpers.ICircadianLightingService circadian, int fullBrightnessPct = FullBrightnessPct)
    {
        var night = IsLightSleepMode;
        var brightness = night ? circadian.GetBrightness(true) : fullBrightnessPct;
        ActivityContext.Note($"Helderheid {brightness}% ({(night ? "nachtstand" : "dagstand: vol aan")})");
        return brightness;
    }

    protected TimeSpan GetLightOffDelay(double? nightMinutes, double? dayMinutes, TimeSpan? fallback = null)
    {
        var minutes = IsLightSleepMode ? nightMinutes : dayMinutes;
        return minutes is > 0 ? TimeSpan.FromMinutes(minutes.Value) : fallback ?? DefaultLightOffDelay;
    }

    protected IDisposable SubscribeHueInitialPress(string deviceId, Action<EventModel> onPress) =>
        HaContext.Events
            .Where(x => x.EventType == "hue_event")
            .Select(x => x.DataElement?.ToObject<EventModel>())
            .Where(e => e is { Type: "initial_press" } && e.DeviceId == deviceId)
            .Subscribe(e => onPress(e!));

    protected string ResolveLocalMediaUrl(string fileName)
    {
        var cleanFile = fileName.TrimStart('/');
        var baseUrl = AppConfig.BaseUrlHomeAssistant.TrimEnd('/');
        return string.IsNullOrEmpty(baseUrl)
            ? $"/local/{cleanFile}"
            : $"{baseUrl}/local/{cleanFile}";
    }

    /// <summary>
    /// Turns off the bedroom lights unless the bedroom is in use for work: Vincent is home with the work laptop online
    /// while working, or Vincent and Carleen are both home with the work laptop online.
    /// </summary>
    protected void TurnOffBedroomLightsUnlessWorking()
    {
        if (Vincent.IsHome && WorkLaptop.IsOnline(HaContext) && (Entities.InputBoolean.Working.IsOn() || Carleen.IsHome))
            return;

        Entities.Light.PlafondSlaapkamer.TurnOff();
        Entities.Light.Nachtkastje.TurnOff();
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing) return;
        Vincent.Dispose();
        Carleen.Dispose();
        HouseSitter.Dispose();
    }
}