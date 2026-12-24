using System.Globalization;
using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Models.Persons;
using Automation.Models.Top2000;
using Automation.Models.WhatsApp;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Fun;

/// <summary>
/// The Top 2000 on the dashboard, around the days it is on the radio: the tracks Vincent and Carleen voted for (kept by the Top 2000
/// integration) become an alert on Home when one of them plays that hour, and a WhatsApp message to both of us at midnight with the
/// tracks of that day.
/// <para>
/// The dashboard shows nothing of the Top 2000 before <see cref="Top2000Plan.BeforeStart"/> before the first track
/// and after <see cref="Top2000Plan.DaysAfter"/> day after the last one, so the sensor <c>sensor.top2000_dashboard</c> says that: <c>uit</c> (show nothing),
/// <c>aan</c> or <c>melding</c> (one of our tracks plays now or this hour, with the text in <c>melding_titel</c> and <c>melding_label</c>).
/// The integration publishes the times of the edition in <see cref="Top2000Reader.EditionId"/>, so the days follow the list of the year.
/// </para>
/// </summary>
[NetDaemonApp(Id = nameof(Top2000Votes))]
public class Top2000Votes : BaseApp
{
    /// <summary>The sensor the dashboard looks at.</summary>
    public const string SensorId = "sensor.top2000_dashboard";

    /// <summary>When the message with the tracks of the day is sent.</summary>
    public static readonly TimeSpan DailyMessageAt = TimeSpan.Zero;

    /// <summary>How often the alert is checked: a track comes on at a minute of the hour.</summary>
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);

    private readonly IEntityManager _entityManager;
    private readonly Lock _lock = new();
    private string? _published;

    public Top2000Votes(
        IHaContext ha,
        ILogger<Top2000Votes> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config,
        IEntityManager entityManager)
        : base(ha, logger, notify, scheduler, config)
    {
        _entityManager = entityManager;

        foreach (var id in new[] { Top2000Reader.EditionId, Top2000Reader.VotesId, Top2000Reader.PlayerId })
            new Entity(HaContext, id).StateAllChanges().Subscribe(_ => Publish());

        Scheduler.SchedulePeriodic(CheckEvery, Publish);
        Scheduler.RunDaily(DailyMessageAt, SendDailyMessages);

        CreateSensorAsync().FireAndForget(Logger);
    }

    private async Task CreateSensorAsync()
    {
        try
        {
            if (!_entityManager.EntityExists(SensorId))
                await _entityManager.CreateAsync(SensorId, new EntityCreationOptions { Name = "Top 2000 dashboard", Icon = "mdi:radio" });
            Publish();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "De sensor voor de Top 2000 kon niet worden aangemaakt");
        }
    }

    /// <summary>Publishes what the dashboard should show, when that changed.</summary>
    private void Publish()
    {
        lock (_lock)
        {
            var now = Scheduler.NowNl();
            var (firstTrackAt, lastTrackAt) = Top2000Reader.ReadSpan(HaContext.GetState(Top2000Reader.EditionId));
            var window = Top2000Plan.WindowOf(firstTrackAt, lastTrackAt);
            var votes = Top2000Reader.ReadVotes(HaContext.GetState(Top2000Reader.VotesId));
            var playing = Top2000Reader.ReadPlaying(HaContext.GetState(Top2000Reader.PlayerId));

            var alert = Top2000Plan.AlertOf(playing, Top2000Plan.OnThisHour(votes, now));
            var status = Top2000Plan.StatusOf(window, now, alert is not null);

            var state = Top2000Plan.StateOf(status);
            var attributes = new
            {
                venster_van = window?.From.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
                venster_tot = window?.Until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                start = firstTrackAt?.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
                eind = lastTrackAt?.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
                melding_titel = status == Top2000Status.Alert ? alert?.Title : null,
                melding_label = status == Top2000Status.Alert ? alert?.Label : null
            };

            // The check runs every minute, and the entity is sent over MQTT: only a change is worth a message
            var published = $"{state}|{JsonSerializer.Serialize(attributes)}";
            if (published == _published) return;
            _published = published;
            _entityManager.SetState(SensorId, state, attributes);
        }
    }

    /// <summary>Sends each of us the tracks of this day, when there are any (own tracks first, then those of the other).</summary>
    private void SendDailyMessages()
    {
        try
        {
            // A timer that fires a moment early still has to read the day that starts: look a minute ahead
            var day = Top2000Plan.DayOf(Scheduler.Now.AddMinutes(1));
            var (firstTrackAt, lastTrackAt) = Top2000Reader.ReadSpan(HaContext.GetState(Top2000Reader.EditionId));
            if (Top2000Plan.WindowOf(firstTrackAt, lastTrackAt) is not { } window || !window.Contains(day))
            {
                Logger.LogDebug("Top 2000: {Day} is buiten de dagen dat de Top 2000 getoond wordt, geen bericht", day);
                return;
            }

            var votes = Top2000Reader.ReadVotes(HaContext.GetState(Top2000Reader.VotesId));
            Send(AssistantPeople.Vincent, Vincent.Whatsapp, votes, day);
            Send(AssistantPeople.Carleen, Carleen.Whatsapp, votes, day);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Het Top 2000-bericht van middernacht kon niet worden verstuurd");
        }
    }

    private void Send(AssistantPerson person, string whatsapp, List<Top2000Vote> votes, DateOnly day)
    {
        var text = Top2000Plan.DailyMessage(person, votes, day);
        if (text is null)
        {
            Logger.LogInformation("Top 2000: vandaag komt er geen nummer van {Person} of de ander", person.Name);
            return;
        }

        if (string.IsNullOrEmpty(whatsapp))
        {
            Logger.LogWarning("Top 2000: {Person} heeft nummers vandaag, maar er is geen WhatsApp-id ingesteld", person.Name);
            return;
        }

        Services.Whatsapp.SendMessage(clientId: "default", to: whatsapp, message: WhatsAppMessage.Text(text));
        Logger.LogInformation("Top 2000: de nummers van vandaag naar {Person} gestuurd", person.Name);
    }
}
