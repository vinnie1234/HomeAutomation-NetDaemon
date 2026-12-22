using System.Reactive.Concurrency;
using Automation.Configuration;
using Microsoft.Extensions.Options;

namespace Automation.apps.Rooms.LivingRoom;

[NetDaemonApp(Id = nameof(Gaming))]
public class Gaming : BaseApp
{
    private bool DisableLightAutomations => Entities.InputBoolean.Disablelightautomationlivingroom.IsOn();

    public Gaming(
        IHaContext ha,
        ILogger<Gaming> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        // Trigger on the PS5 media player turning on/playing rather than the router LAN tracker,
        // which flaps between not_home and home while the console sits in rest mode or idle.
        Entities.MediaPlayer.Playstation5.StateChanges()
            .Where(x => x.Old?.State is "off" or "standby" && x.New?.State is "on" or "playing")
            .Subscribe(_ => GameSetUp());
    }

    private void GameSetUp()
    {
        Logger.LogDebug("Gaming lights");

        if (!DisableLightAutomations)
        {
            Entities.Light.PlafondWoonkamerRechts.TurnOff();
            Entities.Light.PlafondSlaapkamer.TurnOff();
            Entities.Light.Nachtkastje.TurnOff();
            Entities.Light.PlafondWoonkamerMidden.TurnOff();
            Entities.Light.PlafondWoonkamerLinks.TurnOff();
        }
    }
}