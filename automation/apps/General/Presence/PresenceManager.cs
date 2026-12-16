using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Enum;
using Automation.Models.Persons;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Presence;

/// <summary>
/// Manages per-person presence for Vincent and Carleen and derives the house-wide
/// <c>input_boolean.away</c> state from it.
///
/// Responsibilities:
/// <list type="bullet">
/// <item>Sets <c>input_boolean.awayvincent</c> / <c>input_boolean.awaycarleen</c> based on
/// <c>person.*</c> state and Vincent's phone distance (auto-away).</item>
/// <item>Derives <c>input_boolean.away</c> = awayvincent AND awaycarleen (both away).</item>
/// <item>Executes per-scenario actions (see <see cref="PresenceScenario"/>).</item>
/// </list>
///
/// The welcome-home sequence remains in <see cref="AwayManager"/>, driven off the derived
/// <c>away</c> boolean.
/// </summary>
[NetDaemonApp(Id = nameof(PresenceManager))]
public class PresenceManager : BaseApp
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PresenceManager"/> class.
    /// </summary>
    /// <param name="ha">The Home Assistant context.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="notify">The notification service.</param>
    /// <param name="scheduler">The scheduler for cron jobs.</param>
    /// <param name="config">The application settings.</param>
    public PresenceManager(
        IHaContext ha,
        ILogger<PresenceManager> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        TrackPersonPresence();
        AutoAway();
        DeriveHouseAway();
        HandlePerPersonTransitions();
    }

    /// <summary>
    /// Turns the per-person away booleans off when a person arrives home and on when they leave.
    /// </summary>
    private void TrackPersonPresence()
    {
        Entities.Person.VincentMaarschalkerweerd
            .StateChanges()
            .Where(x => x.New?.State?.ToLower() == "home" && Entities.InputBoolean.Awayvincent.IsOn())
            .Subscribe(_ => Entities.InputBoolean.Awayvincent.TurnOff());

        Entities.Person.Carleen
            .StateChanges()
            .Where(x => x.New?.State?.ToLower() == "home" && Entities.InputBoolean.Awaycarleen.IsOn())
            .Subscribe(_ => Entities.InputBoolean.Awaycarleen.TurnOff());

        // Like the auto-away rule below: going for groceries ("boodschappen") is not being away
        Entities.Person.Carleen
            .StateChanges()
            .Where(x => x.Old?.State?.ToLower() == "home" &&
                        x.New?.State?.ToLower() is not ("home" or "boodschappen") &&
                        Entities.InputBoolean.Awaycarleen.IsOff())
            .Subscribe(_ => Entities.InputBoolean.Awaycarleen.TurnOn());
    }

    /// <summary>Home, or on the way to the shop: not away.</summary>
    private static bool IsHomeState(string? state) => state?.ToLower() is "home" or "boodschappen";

    /// <summary>
    /// Automatically marks Vincent as away based on his phone distance and direction of travel.
    /// </summary>
    private void AutoAway()
    {
        Entities.Person.VincentMaarschalkerweerd.StateChanges()
            .WhenStateIsFor(x => 
                x?.State?.ToLower() != "home" 
                && x?.State?.ToLower() != "boodschappen"
                && Entities.InputBoolean.Awayvincent.IsOff(), TimeSpan.FromMinutes(5), Scheduler)
            .Subscribe(_ =>
            {
                // Back home within those minutes (the phone flaps between home and not_home): still home
                if (IsHomeState(Entities.Person.VincentMaarschalkerweerd.State)) return;
                Entities.InputBoolean.Awayvincent.TurnOn();
            });
        
        Entities.Person.Carleen.StateChanges()
            .WhenStateIsFor(x => 
                x?.State?.ToLower() != "home" 
                && x?.State?.ToLower() != "boodschappen"
                && Entities.InputBoolean.Awaycarleen.IsOff(), TimeSpan.FromMinutes(5), Scheduler)
            .Subscribe(_ =>
            {
                if (IsHomeState(Entities.Person.Carleen.State)) return;
                Entities.InputBoolean.Awaycarleen.TurnOn();
            });
    }

    /// <summary>
    /// Derives the house-wide <c>away</c> boolean: on when both people are away, off otherwise.
    /// </summary>
    private void DeriveHouseAway()
    {
        Entities.InputBoolean.Awayvincent.StateChanges().Subscribe(_ => UpdateHouseAway());
        Entities.InputBoolean.Awaycarleen.StateChanges().Subscribe(_ => UpdateHouseAway());
    }

    /// <summary>
    /// Recomputes <c>input_boolean.away</c> from the two per-person booleans.
    /// </summary>
    private void UpdateHouseAway()
    {
        var bothAway = Entities.InputBoolean.Awayvincent.IsOn() && Entities.InputBoolean.Awaycarleen.IsOn();

        switch (bothAway)
        {
            case true when Entities.InputBoolean.Away.IsOff():
                Entities.InputBoolean.Away.TurnOn();
                break;
            case false when Entities.InputBoolean.Away.IsOn():
                Entities.InputBoolean.Away.TurnOff();
                break;
        }
    }

    /// <summary>
    /// Wires up per-person away transitions to their scenario actions.
    /// </summary>
    private void HandlePerPersonTransitions()
    {
        // Vincent leaving: notify him and (if Carleen is home sleeping) schedule her wake-up.
        Entities.InputBoolean.Awayvincent.WhenTurnsOn(_ => OnVincentLeaves());

        // Someone leaves while the other one is still asleep at home (e.g. off to the office): the lights they used go off
        Entities.InputBoolean.Awayvincent.WhenTurnsOn(_ => LightsOffIfAsleep(Carleen));
        Entities.InputBoolean.Awaycarleen.WhenTurnsOn(_ => LightsOffIfAsleep(Vincent));

        // Both away: turn everything off. The departure notification was already sent above.
        Entities.InputBoolean.Away.WhenTurnsOn(_ => OnBothAway());

        // House sitter leaves while we're away: nobody is home anymore, so turn everything off.
        HouseSitter.Leaves.Subscribe(_ => OnHouseSitterLeaves());
    }

    /// <summary>
    /// Actions when Vincent leaves home. Sends a context-aware notification and, when Carleen is
    /// home and sleeping, schedules her wake-up at 09:00.
    /// </summary>
    private void OnVincentLeaves()
    {
        Logger.LogInformation("Presence: Vincent left ({Scenario})", GetScenario());

        var now = Scheduler.NowNl();
        if (VincentSchedule.IsOfficeDay(now.DayOfWeek)
            && now.Hour < 9)
            Notify.NotifyPhoneVincent("Werkse Vincent", "Succes op kantoor :)", false, 5);
        else
            Notify.NotifyPhoneVincent("Tot ziens", "Je laat je huis weer alleen :(", false, 5);
    }

    /// <summary>
    /// When the one who stays home is still asleep, turns off all lights: the one who left had them on to get ready.
    /// When the one at home is awake, nothing happens.
    /// </summary>
    private void LightsOffIfAsleep(IPerson stayingHome)
    {
        if (!stayingHome.IsHome || !stayingHome.IsSleeping) return;

        Logger.LogInformation("Presence: left while the other one still sleeps — turning the lights off");
        Entities.Light.TurnAllOff(null, LightsThatStayOn());
    }

    /// <summary>
    /// Actions when both people are away: turn off all lights and entertainment.
    /// </summary>
    private void OnBothAway()
    {
        Logger.LogInformation("Presence: both away — turning everything off");
        TurnEverythingOff();
    }

    /// <summary>
    /// Actions when the house sitter leaves: if Vincent and Carleen are away the house is empty now,
    /// so turn off all lights and entertainment the house sitter may have left on.
    /// </summary>
    private void OnHouseSitterLeaves()
    {
        if (!Entities.InputBoolean.Away.IsOn()) return;

        Logger.LogInformation("Presence: house sitter left an empty house — turning everything off");
        TurnEverythingOff();
    }

    /// <summary>Vincent works at home today: his desk stays on, also when everybody leaves for a while.</summary>
    private string[] LightsThatStayOn() => VincentSchedule.IsHomeWorkDay(Scheduler.NowNl().DayOfWeek) ? ["light.bureau"] : [];

    /// <summary>
    /// Turns off all lights (the desk of Vincent stays on on a day he works at home), the TV and soundbar, and stops music on the speakers.
    /// </summary>
    private void TurnEverythingOff()
    {
        Entities.Light.TurnAllOff(null, LightsThatStayOn());
        Entities.MediaPlayer.LivingRoomTv.TurnOff();
        Entities.MediaPlayer.AvSoundbar.TurnOff();
        Entities.MediaPlayer.HeleHuis.StopIfPlaying();
        Entities.MediaPlayer.Nestmini9818.StopIfPlaying();
        Entities.MediaPlayer.Googlehome0351.StopIfPlaying();
    }

    

    /// <summary>
    /// Determines the current presence scenario from the per-person away booleans.
    /// </summary>
    /// <returns>The current <see cref="PresenceScenario"/>.</returns>
    private PresenceScenario GetScenario()
    {
        var vincentAway = Entities.InputBoolean.Awayvincent.IsOn();
        var carleenAway = Entities.InputBoolean.Awaycarleen.IsOn();

        return (vincentAway, carleenAway) switch
        {
            (false, false) => PresenceScenario.BothHome,
            (true, false) => PresenceScenario.VincentAwayOnly,
            (false, true) => PresenceScenario.CarleenAwayOnly,
            (true, true) => PresenceScenario.BothAway
        };
    }
}
