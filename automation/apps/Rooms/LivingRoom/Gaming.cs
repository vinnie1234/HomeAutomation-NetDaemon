using System.Reactive.Concurrency;
using Automation.Configuration;
using Microsoft.Extensions.Options;

namespace Automation.apps.Rooms.LivingRoom;

[NetDaemonApp(Id = nameof(Gaming))]
public class Gaming : BaseApp
{
    /// <summary>The Samsung TV input name for the Google TV Streamer.</summary>
    public const string GoogleTvSource = "Google";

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

        Entities.MediaPlayer.Playstation5.StateChanges()
            .Where(x => x.Old?.State is "on" or "playing" && x.New?.State is "off" or "standby")
            .Subscribe(_ => SwitchTvToGoogleTv());
    }

    private void GameSetUp()
    {
        Logger.LogDebug("Gaming lights");

        if (!DisableLightAutomations)
        {
            Entities.Light.PlafondWoonkamerRechts.TurnOff();
            Entities.Light.PlafondWoonkamerMidden.TurnOff();
            Entities.Light.PlafondWoonkamerLinks.TurnOff();
            TurnOffBedroomLightsUnlessWorking();
        }
    }

    /// <summary>
    /// Switches the living room TV back to the Google TV HDMI input when the PS5 turns off while the TV is still on.
    /// </summary>
    private void SwitchTvToGoogleTv()
    {
        if (DisableLightAutomations) return;
        if (!Tv.IsTvOnState(Entities.MediaPlayer.LivingRoomTv.State)) return;
        if (string.Equals(Entities.MediaPlayer.LivingRoomTv.Attributes?.Source, GoogleTvSource, StringComparison.OrdinalIgnoreCase)) return;

        Logger.LogInformation("PS5 turned off, switching living room TV to {Source}", GoogleTvSource);
        Entities.MediaPlayer.LivingRoomTv.SelectSource(GoogleTvSource);
    }
}