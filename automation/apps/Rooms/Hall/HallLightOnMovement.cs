using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Helpers;
using Microsoft.Extensions.Options;

namespace Automation.apps.Rooms.Hall;

[NetDaemonApp(Id = nameof(HallLightOnMovement))]
public class HallLightOnMovement : BaseApp
{
    private const string HueSwitchHallId = "4339833970e35ff10c568a94b59e50dd";
    private const int FullBrightnessPct = 100;

    private bool DisableLightAutomations => Entities.InputBoolean.Disablelightautomationhall.IsOn();
    private readonly ICircadianLightingService _circadianLightingService;

    public HallLightOnMovement(
        IHaContext ha,
        ILogger<HallLightOnMovement> logger,
        INotify notify,
        IScheduler scheduler,
        ICircadianLightingService circadianLightingService,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        _circadianLightingService = circadianLightingService;
        InitializeLights();
        SubscribeHueInitialPress(HueSwitchHallId, HandleSwitchPress);
    }

    private void InitializeLights()
    {
        Entities.BinarySensor.GangMotion
            .StateChanges()
            .Where(x => x.New.IsOn() && !DisableLightAutomations && !IsHouseUnattended)
            .Subscribe(_ => ChangeLight(true, GetMotionBrightness(_circadianLightingService, FullBrightnessPct)));

        // The waiting time is determined each time the motion stops (night or day, current input_number value)
        Entities.BinarySensor.GangMotion
            .StateChanges()
            .WhenOffFor(GetLightOffDelay, Scheduler)
            .Where(_ => !DisableLightAutomations)
            .Subscribe(_ => ChangeLight(false));
    }

    private TimeSpan GetLightOffDelay() =>
        GetLightOffDelay(Entities.InputNumber.Halllightnighttime.State, Entities.InputNumber.Halllightdaytime.State);

    private void ChangeLight(bool on, int brightnessPct = 0)
    {
        switch (on)
        {
            case true:
                // A light that is on already is left as it is: the motion sensor keeps reporting motion while somebody is in the hall
                var colorTemp = _circadianLightingService.GetColorTemperature(Entities.Light.HalLamp);
                if (!Entities.Light.HalLamp.IsOn())
                    Entities.Light.HalLamp.TurnOn(brightnessPct: brightnessPct, transition: 2, colorTempKelvin: colorTemp);
                if (!IsLightSleepMode || (!Vincent.IsSleeping && !Carleen.IsSleeping && !Entities.InputBoolean.Away.IsOn()))
                {
                    if (!Entities.Light.HalStekker.IsOn())
                        Entities.Light.HalStekker.TurnOn(brightnessPct: FullBrightnessPct, transition: 2);

                    if (Entities.MediaPlayer.LivingRoomTv.IsOff() && !Entities.Light.GangSigaret.IsOn())
                        Entities.Light.GangSigaret.TurnOn(brightnessPct: FullBrightnessPct, transition: 2);
                }
                break;
            case false:
                Entities.Light.HalStekker.TurnOff();
                Entities.Light.HalLamp.TurnOff();
                Entities.Light.GangSigaret.TurnOff();
                break;
        }
    }

    private void HandleSwitchPress(EventModel eventModel)
    {
        switch (eventModel.Subtype)
        {
            case 1:
                if (Vincent.IsHome || Carleen.IsHome)
                {
                    Entities.InputBoolean.Awayvincent.TurnOn();
                    Entities.InputBoolean.Awaycarleen.TurnOn();
                }
                else
                {
                    Entities.InputBoolean.Awayvincent.TurnOff();
                    Entities.InputBoolean.Awaycarleen.TurnOff();
                }
                break;
            case 2:
                Entities.Light.HalLamp.TurnOn(brightnessStepPct: 10);
                break;
            case 3:
                Entities.Light.HalLamp.TurnOn(brightnessStepPct: -10);
                break;
            case 4:
                Entities.MediaPlayer.FriendsSpeakers.VolumeSet(0.5);
                Entities.Light.HalStekker.TurnOn();
                Entities.Light.HalLamp.TurnOff();
                Notify.SendMusicToHome(ResolveLocalMediaUrl("Friends.mp3"));
                break;
        }
    }
}