using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Helpers;
using Microsoft.Extensions.Options;

namespace Automation.apps.Rooms.LivingRoom;

[NetDaemonApp(Id = nameof(LivingRoomLights))]
public class LivingRoomLights : BaseApp
{
    private readonly AppConfiguration _config;
    /// <summary>
    /// Initializes a new instance of the <see cref="LivingRoomLights"/> class.
    /// </summary>
    /// <param name="ha">The Home Assistant context.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="notify">The notification service.</param>
    /// <param name="scheduler">The scheduler for cron jobs.</param>
    /// <param name="config">The application configuration.</param>
    /// <param name="livingRoomPresenceService">The service that tracks whether the living room is occupied.</param>
    /// <param name="appConfig">The application settings.</param>
    public LivingRoomLights(
        IHaContext ha,
        ILogger<LivingRoomLights> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfiguration> config,
        ILivingRoomPresenceService livingRoomPresenceService,
        IOptions<AppConfig> appConfig)
        : base(ha, logger, notify, scheduler, appConfig)
    {
        _config = config.Value;
        SubscribeHueInitialPress(_config.Lights.DeviceIds["HueWallLivingRoom"], _ => TogglePlafond());

        livingRoomPresenceService.OccupiedChanged.Subscribe(isOccupied =>
        {
            if (Entities.InputBoolean.Datenight.IsOn()) return;
            if (Entities.Light.Woonkamer.IsOn() && !isOccupied)
            {
                if (IsVincentSleepMode) Entities.Light.Woonkamer.TurnOff();
            }else if (Entities.Light.Woonkamer.IsOff() && isOccupied)
            {
                if (!IsVincentSleepMode && !IsHouseUnattended)
                    LightExtension.SetLightSceneWoonkamer(Entities);
            }
        });

        Entities.InputSelect.Housemodeselect
            .StateChanges()
            .Where(_ => Entities.Light.PlafondWoonkamerLinks.IsOn() && Entities.InputBoolean.Datenight.IsOff())
            .Subscribe(_ =>
            {
                LightExtension.SetLightSceneWoonkamer(Entities);
            });

        FixLightsDifferentColorWhenTurnOn();
    }

    private void TogglePlafond()
    {
        if (Entities.Light.PlafondWoonkamerLinks.IsOff())
            LightExtension.SetLightSceneWoonkamer(Entities);
        else
            Entities.Light.Woonkamer.TurnOff(transition: _config.Lights.DefaultTransitionSeconds);
    }

    /// <summary>
    /// Ensures lights converge to the scene color after initial power-on (some bulbs report old colors briefly).
    /// </summary>
    private void FixLightsDifferentColorWhenTurnOn()
    {
        Entities.Light.PlafondWoonkamerLinks.WhenTurnsOn(_ =>
        {
            Scheduler.Schedule(TimeSpan.FromSeconds(10), () =>
            {
                if (Entities.Light.PlafondWoonkamerLinks.IsOn() && Entities.InputBoolean.Datenight.IsOff())
                    LightExtension.SetLightSceneWoonkamer(Entities);
            });
        });
    }
}