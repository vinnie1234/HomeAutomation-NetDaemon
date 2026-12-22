using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using Automation.Helpers;
using Automation.Configuration;
using Microsoft.Extensions.Options;
using static Automation.Extensions.SchedulerExtensions;

namespace Automation.apps.Rooms.BathRoom;

[NetDaemonApp(Id = nameof(BathRoomLights))]
public class BathRoomLights : BaseApp
{
    private const string HueSwitchBathroomId = "3dcab87acc97379282b359fdf3557a52";

    /// <summary>The "showering for an hour" check of the current shower, cancelled when showering stops.</summary>
    private readonly SerialDisposable _douchingTooLongCheck = new();

    private readonly ISpotcast _spotcast;
    private readonly ICircadianLightingService _circadianLightingService;

    private bool DisableLightAutomations => Entities.InputBoolean.Disablelightautomationbathroom.IsOn();
    private bool IsDouching => Entities.InputBoolean.Douchen.IsOn();

    public BathRoomLights(
        IHaContext ha,
        ILogger<BathRoomLights> logger,
        INotify notify,
        IScheduler scheduler,
        ISpotcast spotcast,
        IOptions<AppConfig> config,
        ICircadianLightingService circadianLightingService)
        : base(ha, logger, notify, scheduler, config)
    {
        _spotcast = spotcast;
        _circadianLightingService = circadianLightingService;

        SubscribeHueInitialPress(HueSwitchBathroomId, HandleSwitchPress);
        InitializeLights();
        ToothbrushHandler();
        ScheduleResetShowerAlertMute();
    }

    private void InitializeLights()
    {
        // While showering the lights stay at full strength: moving under the shower must not dim them to the
        // circadian (or, while someone else still sleeps, night) brightness
        Entities.BinarySensor.BadkamerMotion
            .StateChanges()
            .Where(x => x.Old.IsOff() && x.New.IsOn() && !DisableLightAutomations && !IsHouseUnattended && !IsDouching)
            .Subscribe(_ => ChangeLight(true, GetMotionBrightness(_circadianLightingService)));

        // Lights off once there was no motion for a while: shorter while someone sleeps. The waiting time is
        // read each time the motion stops, so changing the input_numbers in Home Assistant applies right away.
        Entities.BinarySensor.BadkamerMotion
            .StateChanges()
            .WhenOffFor(GetLightOffDelay, Scheduler)
            .Where(x => x.Old.IsOn() && !DisableLightAutomations && !IsDouching)
            .Subscribe(_ => ChangeLight(false));

        Entities.InputBoolean.Douchen
            .StateChanges()
            .Subscribe(x => DouchingAutomation(x.New.IsOn()));
    }

    /// <summary>Resets the daily mute of the dashboard shower alert at midnight.</summary>
    private void ScheduleResetShowerAlertMute()
    {
        Scheduler.ScheduleCronNl("0 0 * * *", () =>
        {
            if (Entities.InputBoolean.DouchenMeldingVandaagUit.IsOn())
                Entities.InputBoolean.DouchenMeldingVandaagUit.TurnOff();
        });
    }

    /// <summary>Starts the shower playlist (or the radio) of whoever is home, on the account that person chose; NPO Radio 2 while the Top 2000 is on.</summary>
    private void PlayShowerMusic()
    {
        var room = Carleen.IsHome ? SpotifyRoom.Douche : SpotifyRoom.Radio;
        if (!SpotifyChoice.Autoplay(HaContext, room, Vincent.IsHome, Carleen.IsHome))
        {
            Logger.LogInformation("Shower music is off for this person ({Room}), nothing starts", room);
            return;
        }
        var (url, account) = SpotifyChoice.Resolve(HaContext, AppConfig, room, Vincent.IsHome, Carleen.IsHome);
        _spotcast.PlayRoomMusic(Entities.MediaPlayer.BadkamerSpeakerCast, url, account);
    }

    private void DouchingAutomation(bool isOn)
    {
        if (isOn)
        {
            if (!IsSleepMode)
            {
                Entities.MediaPlayer.BadkamerSpeakerCast.VolumeSet(0.40);
                PlayShowerMusic();
            }
            Entities.Light.BadkamerSpiegel.TurnOn(brightnessPct: 100);
            Entities.Light.PlafondBadkamer.TurnOn(brightnessPct: 100);
            // Entities.Cover.Rollerblind0003.OpenCover(); // rollerblind not moved for now
            Notify.NotifyHouse("timeToDouche", "Tijd om te douchen", true);
            // Replaces the check of an earlier shower, so that one can't end this shower early
            _douchingTooLongCheck.Disposable = Scheduler.Schedule(TimeSpan.FromHours(1), () =>
            {
                if (IsDouching)
                {
                    Entities.MediaPlayer.BadkamerSpeakerCast.StopIfPlaying();
                    Entities.InputBoolean.Douchen.TurnOff();
                    Notify.NotifyHouse("toLongDouchen",
                        "Je bent of een uur aan het douchen, of weer is vergeten alles uit te zetten!", false, 60);
                }
            });
        }
        else
        {
            _douchingTooLongCheck.Disposable = Disposable.Empty;

            Scheduler.Schedule(TimeSpan.FromMinutes(3), () =>
            {
                if (!IsDouching)
                {
                    Entities.Light.BadkamerSpiegel.TurnOff();
                    Entities.Light.PlafondBadkamer.TurnOff();
                }
            });

            // Entities.Cover.Rollerblind0003.CloseCover(); // rollerblind not moved for now
            Entities.MediaPlayer.BadkamerSpeakerCast.PauseIfPlaying();
            Notify.NotifyHouse("readyDouche", "Klaar met douchen", true);
        }
    }

    private TimeSpan GetLightOffDelay() =>
        GetLightOffDelay(Entities.InputNumber.Bathroomlightnighttime.State, Entities.InputNumber.Bathroomlightdaytime.State);

    private void ChangeLight(bool on, int brightnessPct = 0)
    {
        switch (on)
        {
            case true:
                // A light that is on already is left as it is: the motion sensor keeps reporting motion while somebody is in the bathroom
                if (!Entities.Light.PlafondBadkamer.IsOn())
                    Entities.Light.PlafondBadkamer.TurnOn(
                        brightnessPct: brightnessPct,
                        transition: 2,
                        colorTempKelvin: _circadianLightingService.GetColorTemperature(Entities.Light.PlafondBadkamer));
                if (!Entities.Light.BadkamerSpiegel.IsOn())
                    Entities.Light.BadkamerSpiegel.TurnOn(
                        brightnessPct: brightnessPct,
                        transition: 2,
                        colorTempKelvin: _circadianLightingService.GetColorTemperature(Entities.Light.BadkamerSpiegel));
                break;
            case false:
                Entities.Light.PlafondBadkamer.TurnOff();
                Entities.Light.BadkamerSpiegel.TurnOff();
                break;
        }
    }

    private void HandleSwitchPress(EventModel eventModel)
    {
        switch (eventModel.Subtype)
        {
            case 1:
                Entities.Light.BadkamerSpiegel.TurnOff();
                Entities.Light.PlafondBadkamer.TurnOff();
                break;
            case 2:
                Entities.Light.BadkamerSpiegel.TurnOn(brightnessStepPct: 10);
                Entities.Light.PlafondBadkamer.TurnOn(brightnessStepPct: 10);
                break;
            case 3:
                Entities.Light.BadkamerSpiegel.TurnOn(brightnessStepPct: -10);
                Entities.Light.PlafondBadkamer.TurnOn(brightnessStepPct: -10);
                break;
            case 4:
                Entities.InputBoolean.Douchen.Toggle();
                break;
        }
    }

    /// <summary>
    /// It's Vincent's toothbrush, so these automations never run while Vincent isn't home.
    /// </summary>
    private void ToothbrushHandler()
    {
        Entities.Sensor.TandenborstelVincentToothbrushState
            .StateChanges()
            .Where(x => x.New?.State != "idle" && x.Old?.State == "idle" && Vincent.IsHome)
            .Subscribe(_ =>
            {
                if (!IsDouching && !IsSleepMode)
                {
                    Entities.MediaPlayer.BadkamerSpeakerCast.VolumeSet(0.25);
                    PlayShowerMusic();

                    Entities.MediaPlayer.BadkamerSpeakerCast.MediaPlay();
                }
            });

        Entities.Sensor.TandenborstelVincentToothbrushState
            .StateChanges()
            .WhenStateIsFor(x => x?.State == "idle" && Vincent.IsHome,
                TimeSpan.FromSeconds(30), Scheduler)
            .Subscribe(_ =>
            {
                if (!IsDouching && Vincent.IsHome)
                {
                    Entities.MediaPlayer.BadkamerSpeakerCast.StopIfPlaying();
                    if (!IsSleepMode)
                        Entities.Light.Slaapkamer.TurnOn();
                }
            });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _douchingTooLongCheck.Dispose();
        base.Dispose(disposing);
    }
}