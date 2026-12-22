using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Models.Advent;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Fun;

/// <summary>
/// The list of advent calendars that have a door to open every day (1 to 24 December), most with a link to the site,
/// the tick that tells it was opened today, and an alert on the dashboard from 21:00 until midnight while one is still not opened.
/// <para>
/// The list is kept here and published as <c>sensor.advent_kalenders</c> (state: <c>uit</c>, <c>leeg</c>, <c>voorbij</c>, <c>klaar</c>, <c>open</c> or
/// <c>melding</c>, see <see cref="AdventPlan"/>), with the calendars in the attribute <c>kalenders</c>. A calendar counts as opened when it was ticked
/// off today, so nothing has to be reset at midnight: the sensor is published again just after it.
/// </para>
/// <para>
/// The dashboard (<c>www/advent.js</c>) cannot send an event, so it uses helpers, like the other forms. To add a calendar it sets
/// <c>input_text.advent_url</c> (and <c>input_text.advent_naam</c>; one of the two is needed, a calendar without a link is fine) and presses <c>input_button.advent_toevoegen</c>. For the rest it writes
/// <c>verb|id|nonce</c> to <c>input_text.advent_opdracht</c>: <c>afvinken</c>, <c>uitvinken</c> or <c>verwijderen</c> (the nonce makes the same command
/// twice a change of state). When a link cannot be used the reason is published in the attribute <c>fout</c>.
/// </para>
/// </summary>
[NetDaemonApp(Id = nameof(AdventCalendars))]
public class AdventCalendars : BaseApp
{
    public const string SensorId = "sensor.advent_kalenders";
    public const string UrlHelper = "input_text.advent_url";
    public const string NameHelper = "input_text.advent_naam";
    public const string CommandHelper = "input_text.advent_opdracht";
    public const string AddButton = "input_button.advent_toevoegen";

    public const string TickCommand = "afvinken";
    public const string UntickCommand = "uitvinken";
    public const string RemoveCommand = "verwijderen";

    private const string StorageKey = "AdventCalendars";

    /// <summary>The sensor is published this long after midnight and after the alert time: a timer can fire a few milliseconds early, and then the day would still be the old one.</summary>
    private static readonly TimeSpan SafetyMargin = TimeSpan.FromSeconds(30);

    private readonly IDataRepository _storage;
    private readonly IEntityManager _entityManager;
    private readonly Lock _lock = new();
    private IReadOnlyList<AdventCalendar> _calendars;
    private (DateTimeOffset At, string Text)? _error;

    public AdventCalendars(
        IHaContext ha,
        ILogger<AdventCalendars> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config,
        IDataRepository storage,
        IEntityManager entityManager)
        : base(ha, logger, notify, scheduler, config)
    {
        _storage = storage;
        _entityManager = entityManager;
        _calendars = _storage.Get<List<AdventCalendar>>(StorageKey) ?? [];

        new Entity(HaContext, AddButton).StateChanges()
            .Where(x => x.Old?.State is not (null or "unavailable") && x.New?.State is not (null or "unknown" or "unavailable"))
            .Subscribe(_ => Add());
        new Entity(HaContext, CommandHelper).StateChanges()
            .Where(x => !string.IsNullOrEmpty(x.New?.State) && x.New!.State is not ("unknown" or "unavailable"))
            .Subscribe(x => Handle(x.New!.State!));

        Scheduler.RunDaily(SafetyMargin, Publish);
        Scheduler.RunDaily(AdventPlan.AlertFrom + SafetyMargin, Publish);

        CreateSensorAsync().FireAndForget(Logger);
    }

    private async Task CreateSensorAsync()
    {
        try
        {
            if (!_entityManager.EntityExists(SensorId))
                await _entityManager.CreateAsync(SensorId, new EntityCreationOptions { Name = "Advent kalenders", Icon = "mdi:calendar-star" });
            Publish();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "De sensor voor de adventskalenders kon niet worden aangemaakt");
        }
    }

    /// <summary>Adds the calendar of the form on the dashboard, and empties the form.</summary>
    private void Add()
    {
        var typedUrl = HaContext.GetState(UrlHelper)?.State;
        var typedName = HaContext.GetState(NameHelper)?.State;
        ClearHelper(UrlHelper);
        ClearHelper(NameHelper);

        // The link is optional: a calendar can be a paper one, or a reminder. Without a link it needs a name.
        var url = AdventPlan.ParseUrl(typedUrl);
        if (!string.IsNullOrWhiteSpace(typedUrl) && url is null)
        {
            Fail("Dat is geen geldige link. Plak het webadres van de kalender, of laat het veld leeg als er geen link is.");
            return;
        }

        if (url is null && string.IsNullOrWhiteSpace(typedName))
        {
            Fail("Vul een naam in of plak een link.");
            return;
        }

        lock (_lock)
        {
            var name = AdventPlan.NameOf(typedName, url);
            if (AdventPlan.IsAlreadyThere(_calendars, name, url))
            {
                Fail("Die kalender staat er al in.");
                return;
            }

            var calendar = new AdventCalendar(Guid.NewGuid().ToString("N")[..8], name, url?.AbsoluteUri);
            Save([.. _calendars, calendar]);
            Logger.LogInformation("Adventskalender {Name} toegevoegd ({Url})", calendar.Name, calendar.Url);
        }
    }

    /// <summary>Does a command of the dashboard: <c>verb|id|nonce</c>.</summary>
    private void Handle(string command)
    {
        ClearHelper(CommandHelper);
        var parts = command.Split('|');
        if (parts.Length < 2)
        {
            Logger.LogWarning("Onbekende opdracht voor de adventskalenders: {Command}", command);
            return;
        }

        var today = DateOnly.FromDateTime(Scheduler.NowNl().DateTime);
        var verb = parts[0];
        var id = parts[1];
        lock (_lock)
        {
            if (_calendars.All(calendar => calendar.Id != id))
            {
                Logger.LogWarning("Adventskalender {Id} bestaat niet (meer), opdracht {Verb} genegeerd", id, verb);
                return;
            }

            IEnumerable<AdventCalendar>? changed = verb switch
            {
                TickCommand => _calendars.Select(calendar => calendar.Id == id ? calendar with { OpenedOn = today } : calendar),
                UntickCommand => _calendars.Select(calendar => calendar.Id == id ? calendar with { OpenedOn = null } : calendar),
                RemoveCommand => _calendars.Where(calendar => calendar.Id != id),
                _ => null
            };
            if (changed is null)
            {
                Logger.LogWarning("Onbekende opdracht voor de adventskalenders: {Verb}", verb);
                return;
            }

            Save([.. changed]);
        }
    }

    private void ClearHelper(string entityId) =>
        HaContext.CallService("input_text", "set_value", ServiceTarget.FromEntity(entityId), new { value = "" });

    private void Fail(string text)
    {
        lock (_lock)
        {
            _error = (Scheduler.NowNl(), text);
            Publish();
        }
    }

    private void Save(IReadOnlyList<AdventCalendar> calendars)
    {
        _calendars = calendars;
        _error = null;
        _storage.Save(StorageKey, calendars);
        Publish();
    }

    private void Publish()
    {
        lock (_lock)
        {
            var now = Scheduler.NowNl();
            var today = DateOnly.FromDateTime(now.DateTime);
            var opened = _calendars.Count(calendar => calendar.IsOpenedOn(today));

            _entityManager.SetState(SensorId, AdventPlan.StateOf(AdventPlan.StatusOf(_calendars, now.DateTime)), new
            {
                kalenders = _calendars.Select(calendar => new { id = calendar.Id, naam = calendar.Name, link = calendar.Url, geopend = calendar.IsOpenedOn(today) }),
                totaal = _calendars.Count,
                geopend = opened,
                open = _calendars.Count - opened,
                vandaag = today.ToString("yyyy-MM-dd"),
                dag = AdventPlan.IsAdvent(today) ? today.Day : (int?)null,
                dagen = AdventPlan.LastDay,
                melding_vanaf = AdventPlan.AlertFrom.ToString(@"hh\:mm"),
                fout = _error is { } error ? new { tijd = error.At.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"), tekst = error.Text } : null
            });
        }
    }
}
