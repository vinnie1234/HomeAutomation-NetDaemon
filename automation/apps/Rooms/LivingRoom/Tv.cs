using System.Reactive.Concurrency;
using Automation.apps.General.Work;
using Automation.Configuration;
using Automation.Enum;
using Automation.Helpers;
using Microsoft.Extensions.Options;
using static Automation.Globals;

namespace Automation.apps.Rooms.LivingRoom;

[NetDaemonApp(Id = nameof(Tv))]
public class Tv : BaseApp
{
    /// <summary>
    /// Gets a value indicating whether the system is in working mode.
    /// </summary>
    private bool IsWorking => Entities.InputBoolean.Working.IsOn();

    /// <summary>
    /// Gets a value indicating whether Vincent works at home: he is home, the work switch is on and the work laptop is on (its entities are
    /// unavailable while it is off). The bedroom is his office then.
    /// </summary>
    private bool WorksAtHome => Vincent.IsHome && IsWorking && WorkLaptop.IsOnline(HaContext);

    /// <summary>
    /// Gets a value indicating whether Vincent and Carleen are both home while the work laptop is on.
    /// </summary>
    private bool BothHomeWithWorkLaptop => Vincent.IsHome && Carleen.IsHome && WorkLaptop.IsOnline(HaContext);

    /// <summary>
    /// Gets a value indicating whether light automations are disabled.
    /// </summary>
    private bool DisableLightAutomations => Entities.InputBoolean.Disablelightautomationlivingroom.IsOn();

    /// <summary>How long the TV must stay on before the movie scene starts.</summary>
    public static readonly TimeSpan TurnOnDelay = TimeSpan.FromSeconds(30);

    private bool _tvIsOn;
    private bool _turnOnPending;

    /// <summary>
    /// Whether a TV state means the TV is on.
    /// </summary>
    internal static bool IsTvOnState(string? state) => state is "on" or "playing" or "paused" or "idle";

    /// <summary>
    /// Initializes a new instance of the <see cref="Tv"/> class.
    /// </summary>
    /// <param name="ha">The Home Assistant context.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="notify">The notification service.</param>
    /// <param name="scheduler">The scheduler for cron jobs.</param>
    /// <param name="config">The application settings.</param>
    public Tv(
        IHaContext ha,
        ILogger<Tv> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        // The TV also reports playing/paused/idle while it is on, not only "on". It sometimes flashes "on" for a few seconds without
        // anyone switching it on (the lights then went out for no reason), so the movie scene only starts when it stays on.
        Entities.MediaPlayer.LivingRoomTv.StateChanges().Subscribe(x => _tvIsOn = IsTvOnState(x.New?.State));
        Entities.MediaPlayer.LivingRoomTv.StateChanges()
            .Where(x => x.Old?.State == "off" && IsTvOnState(x.New?.State))
            .Do(_ => _turnOnPending = true)
            .Select(_ => Observable.Timer(TurnOnDelay, Scheduler))
            .Switch()
            .Do(_ => _turnOnPending = false)
            .Where(_ => _tvIsOn)
            .Subscribe(_ => MovieTime());
        Entities.MediaPlayer.LivingRoomTv.StateChanges()
            .Where(x => IsTvOnState(x.Old?.State) && x.New?.State == "off")
            .Subscribe(_ =>
            {
                // It went off again before the movie scene started: the lights were never touched, so leave them
                if (_turnOnPending)
                {
                    _turnOnPending = false;
                    return;
                }
                LetThereBeLight();
            });

        // Green is broken, red is always good
        Entities.Light.TvKast
            .StateChanges()
            .Where(x => x.New.IsOn())
            .Subscribe(x =>
            {
                x.Entity.TurnOn(rgbColor: LightColors.Red);
            });
    }

    /// <summary>
    /// Handles the actions to be performed when the TV is turned off.
    /// </summary>
    private void LetThereBeLight()
    {
        Logger.LogDebug("TV Turned off");

        if (DisableLightAutomations) return;

        Entities.MediaPlayer.AvSoundbar.TurnOff();

        // The TV is also turned off when going to sleep or leaving: don't turn the living room lights back on then
        if (IsSleepMode || Entities.InputBoolean.Away.IsOn()) return;

        switch (GetHouseState(Entities))
        {
            case HouseState.Morning:
                Entities.Scene.Woonkamermorning.TurnOn();
                break;
            case HouseState.Day:
                Entities.Scene.Woonkamerday.TurnOn();
                break;
            case HouseState.Evening:
                Entities.Scene.Woonkamerevening.TurnOn();
                break;
            case HouseState.Night:
                Entities.Scene.Woonkamernight.TurnOn();
                break;
            default:
                Entities.Scene.Woonkamerday.TurnOn();
                break;
        }

        if (IsWorking) Entities.Light.PlafondSlaapkamer.TurnOn();
    }

    /// <summary>
    /// Handles the actions to be performed when the TV is turned on.
    /// </summary>
    private void MovieTime()
    {
        Logger.LogDebug("TV Turned on");

        if (!DisableLightAutomations)
        {
            // The soundbar is left to the Soundbar app: av_soundbar is the Google Cast side of it, and turning that on launches a cast
            // receiver, which switched the soundbar to its Wi-Fi input and, minutes later, back to the wrong HDMI input.
            Entities.Scene.WoonkamerMovie2.TurnOn();
            Entities.Light.PlafondWoonkamerRechts.TurnOff();
            Entities.Light.PlafondWoonkamerMidden.TurnOff();
            Entities.Light.PlafondWoonkamerLinks.TurnOff();
            Entities.Light.LampenKeuken.TurnOff();

            // Working at home or both home with the work laptop on: the bedroom lights stay as they are
            if (!WorksAtHome && !BothHomeWithWorkLaptop)
            {
                Entities.Light.PlafondSlaapkamer.TurnOff();
                Entities.Light.Nachtkastje.TurnOff();
            }

            Logger.LogDebug("Movie time started!");
        }
    }
}