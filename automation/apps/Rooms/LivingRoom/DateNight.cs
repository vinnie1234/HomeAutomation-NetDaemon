using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Enum;
using Automation.Helpers;
using Microsoft.Extensions.Options;
using static Automation.Globals;

namespace Automation.apps.Rooms.LivingRoom;

/// <summary>
/// Date night (the switch "Date night"): the living room lights turn romantic, a question on the dashboard whether the music should change to the date night playlist (living room and kitchen), the
/// vacuum does not run and the other automatic music, the announcements and the ordinary notifications stay quiet (see
/// <see cref="Helpers.SpotifyChoice.Autoplay"/>, the vacuum and <see cref="Notify"/>). The dashboard turns calm and romantic by itself.
/// Date night always ends when someone goes to sleep. When it ends, the music stops and the living room lights go back to the scene of the time of day.
/// </summary>
[NetDaemonApp(Id = nameof(DateNight))]
public class DateNight : BaseApp
{
    /// <summary>The answer Ja to the question on the dashboard about the music.</summary>
    public const string MusicButton = "input_button.datenight_muziek";

    public const string PlaylistUrl = "https://open.spotify.com/playlist/1HLh1SsPFrBOQLta0y2FFl";

    private readonly ISpotcast _spotcast;
    private readonly AppConfig _config;

    public DateNight(
        IHaContext ha,
        ILogger<DateNight> logger,
        INotify notify,
        IScheduler scheduler,
        ISpotcast spotcast,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        _spotcast = spotcast;
        _config = config.Value;

        // An input_button's state is the time of the last press; creating it at startup gives "unknown", which is not a press
        new Entity(HaContext, MusicButton).StateChanges()
            .Where(x => DateTimeOffset.TryParse(x.New?.State, out _))
            .Subscribe(_ => { if (Entities.InputBoolean.Datenight.IsOn()) PlayMusic(); });

        Entities.InputBoolean.Datenight.WhenTurnsOn(_ => Start());
        Entities.InputBoolean.Datenight.WhenTurnsOff(_ => End());

        // Going to sleep always ends date night
        Entities.InputBoolean.Sleepingvincent.WhenTurnsOn(_ => EndBecauseOfSleep());
        Entities.InputBoolean.Sleepingcarleen.WhenTurnsOn(_ => EndBecauseOfSleep());
    }

    private void EndBecauseOfSleep()
    {
        if (Entities.InputBoolean.Datenight.IsOff()) return;
        Logger.LogInformation("Someone goes to sleep: date night ends");
        Entities.InputBoolean.Datenight.TurnOff();
    }

    private void Start()
    {
        Logger.LogInformation("Date night starts");
        RomanticLights();

        // The vacuum has to be docked; it does not start by itself during date night (see Vacuum)
        if (Entities.Vacuum.Jaap.State == "cleaning")
        {
            Logger.LogInformation("The vacuum goes back to its dock for date night");
            Entities.Vacuum.Jaap.ReturnToBase();
        }

        // The music is only changed when someone says so: the dashboard asks (Ja / Nee, gone after 30 seconds, see www/stijl.js) and the
        // answer Ja presses this button
    }

    /// <summary>The date night playlist, on the speakers of the living room and the kitchen.</summary>
    private void PlayMusic()
    {
        var (_, account) = SpotifyChoice.Resolve(HaContext, _config, SpotifyRoom.Keuken, Vincent.IsHome, Carleen.IsHome);
        _spotcast.PlaySpotify(Entities.MediaPlayer.Woonkamer, PlaylistUrl, account);
        _spotcast.PlaySpotify(Entities.MediaPlayer.KeukenSpeakerCast, PlaylistUrl, account);
        Logger.LogInformation("Date night playlist started in the living room and the kitchen");
    }

    /// <summary>Warm: the pendant lamp at 80 percent (games are played at date night too), the bench and the Hue Play lights in a deep rose, the rest of the room out.</summary>
    private void RomanticLights()
    {
        Entities.Light.PlafondWoonkamerRechts.TurnOn(brightnessPct: 80, colorTempKelvin: 2200);
        Entities.Light.PlafondWoonkamerMidden.TurnOn(brightnessPct: 80, colorTempKelvin: 2200);
        Entities.Light.PlafondWoonkamerLinks.TurnOn(brightnessPct: 80, colorTempKelvin: 2200);
        foreach (var play in new[] { Entities.Light.HuePlayLinks, Entities.Light.HuePlayMidden, Entities.Light.HuePlayRechts })
            play.TurnOn(brightnessPct: 30, rgbColor: [255, 40, 90]);
        Entities.Light.TvKast.TurnOn(brightnessPct: 25, rgbColor: [255, 40, 90]);
        Entities.Light.LampenKeuken.TurnOff();
    }

    private void End()
    {
        Logger.LogInformation("Date night ends");
        if (Entities.MediaPlayer.Woonkamer.State == "playing") Entities.MediaPlayer.Woonkamer.MediaPause();
        if (Entities.MediaPlayer.KeukenSpeakerCast.State == "playing") Entities.MediaPlayer.KeukenSpeakerCast.MediaPause();

        // Asleep or away: the lights are the business of the sleep and leaving routines
        if (IsSleepMode || Entities.InputBoolean.Away.IsOn() || Entities.InputBoolean.Disablelightautomationlivingroom.IsOn()) return;

        switch (GetHouseState(Entities))
        {
            case HouseState.Morning: Entities.Scene.Woonkamermorning.TurnOn(); break;
            case HouseState.Evening: Entities.Scene.Woonkamerevening.TurnOn(); break;
            case HouseState.Night: Entities.Scene.Woonkamernight.TurnOn(); break;
            default: Entities.Scene.Woonkamerday.TurnOn(); break;
        }
    }
}
