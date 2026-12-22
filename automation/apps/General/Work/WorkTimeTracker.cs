using System.Globalization;
using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Models.Work;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Work;

/// <summary>
/// Keeps track of how long Vincent works, from the work laptop: every minute that the laptop is on within the working hours of a working
/// day (with the margin of <see cref="WorkLaptop"/>) is counted, at home, at the office (the zone Werk) or elsewhere. The time is kept per
/// day (<see cref="StorageKey"/>); the sensor <c>sensor.werktijd_vincent</c> has the figures for today, this week and this calendar month
/// and the days, weeks and months before, for the window on Vincent's page. The breaks are taken off per day, see
/// <see cref="WorkTimeReport"/>.
/// </summary>
[NetDaemonApp(Id = nameof(WorkTimeTracker))]
public class WorkTimeTracker : BaseApp
{
    public const string StorageKey = "WorkTime";
    public const string Sensor = "sensor.werktijd_vincent";

    /// <summary>The days kept in the storage.</summary>
    private const int KeepDays = 400;

    /// <summary>
    /// How long between two counts at most. A restart of NetDaemon (a deployment, an update) leaves a gap of a minute or two while the laptop
    /// stayed on: that time is counted, because the laptop was on before and after it. A longer gap (the evening, the laptop that was off)
    /// is not: the laptop going off or to sleep ends the stretch anyway (see <see cref="Tick"/>).
    /// </summary>
    private static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(15);

    /// <summary>When the laptop was counted last, kept over restarts (see <see cref="MaxGap"/>).</summary>
    private const string LastCountedKey = "WorkTimeLastCounted";

    private readonly IDataRepository _storage;
    private readonly IEntityManager _entityManager;
    private readonly Dictionary<string, WorkDay> _days;
    private DateTimeOffset? _lastCounted;
    private int _lastPublishedMinute = -1;

    public WorkTimeTracker(
        IHaContext ha,
        ILogger<WorkTimeTracker> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config,
        IDataRepository storage,
        IEntityManager entityManager)
        : base(ha, logger, notify, scheduler, config)
    {
        _storage = storage;
        _entityManager = entityManager;
        _days = storage.Get<Dictionary<string, WorkDay>>(StorageKey) ?? [];
        _lastCounted = DateTimeOffset.TryParse(storage.Get<string>(LastCountedKey), CultureInfo.InvariantCulture, DateTimeStyles.None, out var stored) ? stored : null;

        CreateSensorAsync().FireAndForget(Logger);
        new Entity(HaContext, AddButton).StateChanges().Where(x => DateTimeOffset.TryParse(x.New?.State, out _)).Subscribe(_ => AddByHand());
        Scheduler.SchedulePeriodic(TimeSpan.FromMinutes(1), Tick);
    }

    // The helpers of the form in the window Werktijd (they exist once HelperManager has created them, so no typed entities yet)
    public const string AddButton = "input_button.werktijd_extra_toevoegen";
    private const string AddMinutes = "input_number.werktijd_extra_minuten";
    private const string AddPlaceHelper = "input_select.werktijd_extra_plek";
    private const string AddDate = "input_datetime.werktijd_extra_datum";

    /// <summary>The furthest back a day can be added to by hand.</summary>
    private const int MaxDaysBack = 62;

    /// <summary>The most that can be added or taken off in one go, in minutes.</summary>
    public const int MaxManualMinutes = 720;

    /// <summary>
    /// Adds the minutes of the form to the day of the form, at the place of the form (or takes them off again when negative), and resets the form.
    /// </summary>
    private void AddByHand()
    {
        try
        {
            var minutes = double.TryParse(HaContext.GetState(AddMinutes)?.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ? Math.Round(m) : 0;
            var today = Scheduler.NowNl().Date;
            var day = DateTime.TryParse(HaContext.GetState(AddDate)?.State, CultureInfo.InvariantCulture, DateTimeStyles.None, out var chosen) ? chosen.Date : today;
            if (minutes == 0 || Math.Abs(minutes) > MaxManualMinutes || day > today || day < today.AddDays(-MaxDaysBack))
            {
                Logger.LogInformation("Work time by hand not added: {Minutes} minutes on {Day}", minutes, day);
                return;
            }

            var key = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!_days.TryGetValue(key, out var entry)) _days[key] = entry = new WorkDay();
            var seconds = minutes * 60;
            switch (HaContext.GetState(AddPlaceHelper)?.State)
            {
                case "Kantoor": entry.ManualOffice += seconds; break;
                case "Elders": entry.ManualOther += seconds; break;
                default: entry.ManualHome += seconds; break;
            }

            _storage.Save(StorageKey, _days);
            Core.ActivityContext.Note($"Handmatig {minutes:+0;-0} minuten op {key}");
            Logger.LogInformation("Work time by hand: {Minutes} minutes on {Day}", minutes, key);
            Publish();
            new InputNumberEntity(HaContext, AddMinutes).SetValue(0);
            new InputDatetimeEntity(HaContext, AddDate).SetDatetime(new InputDatetimeSetDatetimeParameters { Date = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not add work time by hand");
        }
    }

    private async Task CreateSensorAsync()
    {
        try
        {
            if (!_entityManager.EntityExists(Sensor))
                await _entityManager.CreateAsync(Sensor, new EntityCreationOptions { Name = "Werktijd Vincent", Icon = "mdi:timer-outline", UnitOfMeasurement = "h" });
            Publish();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not create {Sensor}", Sensor);
        }
    }

    /// <summary>Where Vincent is: home, at the office, or elsewhere.</summary>
    private string Place()
    {
        if (Vincent.IsHome) return "home";
        var atOffice = HaContext.GetState("zone.werk")?.AttributesJson is { ValueKind: JsonValueKind.Object } a
                       && a.TryGetProperty("persons", out var persons) && persons.ValueKind == JsonValueKind.Array
                       && persons.EnumerateArray().Any(x => x.GetString() == "person.vincent_maarschalkerweerd");
        return atOffice ? "office" : "other";
    }

    private void Tick()
    {
        try
        {
            var now = Scheduler.NowNl();
            var counting = !VincentSchedule.IsDayOff(now.DayOfWeek) && WorkLaptop.IsOnline(HaContext) && InsideHours(now.DateTime);
            if (!counting)
            {
                // The edge of the end of a stretch: the figures are published once more
                if (_lastCounted != null)
                {
                    Publish();
                    _storage.Save(LastCountedKey, "");
                }
                _lastCounted = null;
                return;
            }

            if (_lastCounted is { } last)
            {
                var gap = now - last;
                if (gap > TimeSpan.Zero && gap <= MaxGap) Add(now, gap.TotalSeconds);
                else if (gap > MaxGap) Add(now, 0);
            }
            else Add(now, 0);
            _lastCounted = now;
            _storage.Save(LastCountedKey, now.ToString("o", CultureInfo.InvariantCulture));

            // Every five minutes is enough for the dashboard; the history of Home Assistant would grow with every minute
            if (now.Minute % 5 == 0 || _lastPublishedMinute < 0) Publish();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not count the work time");
        }
    }

    /// <summary>
    /// Within the working hours of today, not further than the margin before the start or after the end, and not after half past six. A day
    /// off, a vacation and a day without work are not checked here: those never count (see <c>counting</c> in <see cref="Tick"/>).
    /// </summary>
    private bool InsideHours(DateTime now)
    {
        var (start, end) = Models.Persons.WorkHours.Today(HaContext, VincentSchedule, "vincent", now);
        // Never after half past six in the evening: then the laptop is private
        return now >= start - WorkLaptop.Margin && now <= end + WorkLaptop.Margin && now.TimeOfDay < Models.Persons.WorkHours.LatestEnd;
    }

    private void Add(DateTimeOffset now, double seconds)
    {
        var key = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!_days.TryGetValue(key, out var day)) _days[key] = day = new WorkDay();
        switch (Place())
        {
            case "home": day.Home += seconds; break;
            case "office": day.Office += seconds; break;
            default: day.Other += seconds; break;
        }
        var time = now.ToString("HH:mm", CultureInfo.InvariantCulture);
        day.First ??= time;
        day.Last = time;

        foreach (var old in _days.Keys.Where(k => string.CompareOrdinal(k, now.AddDays(-KeepDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) < 0).ToList())
            _days.Remove(old);
        _storage.Save(StorageKey, _days);
    }

    // d = days worked, dk = office days, dt = home days, nk and nt = the net minutes of those days (for the average per office and per home day)
    private static object Minutes(WorkTotals t) => new
    {
        b = t.Gross, p = t.WithBreak, n = t.Net, th = t.Home, ko = t.Office, ov = t.Other, m = t.Manual,
        d = t.Days, dk = t.OfficeDays, dt = t.HomeDays, nk = t.OfficeNet, nt = t.HomeNet
    };

    private static object Row(WorkPeriod p) => new
    {
        k = p.Key, van = p.From, tot = p.To, b = p.Totals.Gross, p = p.Totals.WithBreak, n = p.Totals.Net,
        th = p.Totals.Home, ko = p.Totals.Office, ov = p.Totals.Other, m = p.Totals.Manual, first = p.First, last = p.Last,
        d = p.Totals.Days, dk = p.Totals.OfficeDays, dt = p.Totals.HomeDays, nk = p.Totals.OfficeNet, nt = p.Totals.HomeNet
    };

    /// <summary>Writes the figures to the sensor: the state is the gross hours of today, the attributes have everything else.</summary>
    private void Publish()
    {
        var now = Scheduler.NowNl();
        var today = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var days = WorkTimeReport.Days(_days, 40);
        var weeks = WorkTimeReport.Weeks(_days, 14);
        var months = WorkTimeReport.Months(_days, 14);
        var years = WorkTimeReport.Years(_days, 3);
        var todayTotals = days.FirstOrDefault(d => d.Key == today)?.Totals ?? WorkTotals.Zero;
        var thisWeek = weeks.FirstOrDefault(w => string.CompareOrdinal(w.From, today) <= 0 && string.CompareOrdinal(w.To, today) >= 0)?.Totals ?? WorkTotals.Zero;
        var thisMonth = months.FirstOrDefault(m => m.Key == today[..7])?.Totals ?? WorkTotals.Zero;
        var thisYear = years.FirstOrDefault(y => y.Key == today[..4])?.Totals ?? WorkTotals.Zero;

        _lastPublishedMinute = now.Minute;
        _entityManager.SetState(Sensor, Math.Round(todayTotals.Gross / 60.0, 1).ToString(CultureInfo.InvariantCulture), new
        {
            bijgewerkt = now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            vandaag = Minutes(todayTotals),
            week = Minutes(thisWeek),
            maand = Minutes(thisMonth),
            jaar = Minutes(thisYear),
            dagen = days.Select(Row),
            weken = weeks.Select(Row),
            maanden = months.Select(Row),
            jaren = years.Select(Row)
        });
    }
}
