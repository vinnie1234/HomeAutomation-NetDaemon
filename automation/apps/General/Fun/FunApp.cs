using System.Diagnostics;
using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Enum;
using Automation.Helpers;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Fun;

[NetDaemonApp(Id = nameof(FunApp))]
// ReSharper disable once UnusedType.Global
public class FunApp : BaseApp
{
    private readonly AppConfiguration _config;
    public FunApp(IHaContext ha, ILogger<FunApp> logger, INotify notify, IScheduler scheduler,
                  IOptions<AppConfiguration> config, IOptions<AppConfig> appConfig)
        : base(ha, logger, notify, scheduler, appConfig)
    {
        _config = config.Value;
        Friends();
        Parents();
        NewYear();
    }

    private void Friends()
    {
        Entities.InputButton.StartFriends.StateChanges()
            .Subscribe(_ =>
            {
                Notify.SendMusicToHome(ResolveLocalMediaUrl("Friends.mp3"));
                Entities.Light.HalStekker.TurnOn();
            });
    }

    private void Parents()
    {
        Entities.DeviceTracker.TelefoonEddy.StateChanges()
            .Where(x => x.Entity.State == "home")
            .Subscribe(_ => SendMessageParents());
        Entities.DeviceTracker.TelefoonJannette.StateChanges()
            .Where(x => x.Entity.State == "home")
            .Subscribe(_ => SendMessageParents());
    }

    private void SendMessageParents()
    {
        var houseState = Globals.GetHouseState(Entities);
        var message = houseState == HouseState.Morning ? "Goedemorgen Ed en Jannette, welkom bij Vincent!" : "Goedemiddag Ed en Jannette, Welkom bij Vincent";

        Notify.NotifyHouse("Parents", message, false, 300);
    }

    private void StartNewYearOnNewYear()
    {
        Scheduler.ScheduleCronNl("10 58 23 31 12 *", () =>
        {
            Notify.SendMusicToHome(ResolveLocalMediaUrl("HappyNewYear.mp3"), 0.4);
        }, true);

        Scheduler.ScheduleCronNl("59 58 23 31 12 *", () =>
        {
            Entities.MediaPlayer.HeleHuis.VolumeSet(0.9);
        }, true);

        Scheduler.ScheduleCronNl("00 00 01 01 *", ChristmasFirework);
    }

    private void NewYear()
    {
        StartNewYearOnNewYear();

        Entities.InputButton.Startnewyear.StateChanges().Subscribe(_ =>
        {
            Notify.SendMusicToHome(ResolveLocalMediaUrl("HappyNewYear.mp3"), 0.4);
            Thread.Sleep(_config.Timing.NewYearMusicDelay);
            Entities.MediaPlayer.HeleHuis.VolumeSet(0.9);
            ChristmasFirework();
        });
    }

    private void ChristmasFirework()
    {
        var rnd = new Random();
        var s = new Stopwatch();
        s.Start();

        do
        {
            var num = rnd.Next(1, 6);

            switch (num)
            {
                case 1:
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.Green);
                    Entities.Light.HuePlayMidden.TurnOn(rgbColor: LightColors.Green);
                    Entities.Light.HuePlayLinks.TurnOn(rgbColor: LightColors.Green);
                    Entities.Light.HuePlayRechts.TurnOn(rgbColor: LightColors.Green);
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.Red);
                    break;
                case 2:
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.Red);
                    Entities.Light.HuePlayMidden.TurnOn(rgbColor: LightColors.Red);
                    Entities.Light.HuePlayLinks.TurnOn(rgbColor: LightColors.Red);
                    Entities.Light.HuePlayRechts.TurnOn(rgbColor: LightColors.Red);
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.Green);
                    break;
                case 3:
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.Blue);
                    Entities.Light.HuePlayMidden.TurnOn(rgbColor: LightColors.Blue);
                    Entities.Light.HuePlayLinks.TurnOn(rgbColor: LightColors.Blue);
                    Entities.Light.HuePlayRechts.TurnOn(rgbColor: LightColors.Blue);
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.Yellow);
                    break;
                case 4:
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.White);
                    Entities.Light.HuePlayMidden.TurnOn(rgbColor: LightColors.White);
                    Entities.Light.HuePlayLinks.TurnOn(rgbColor: LightColors.White);
                    Entities.Light.HuePlayRechts.TurnOn(rgbColor: LightColors.White);
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.Blue);
                    break;
                case 5:
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.Yellow);
                    Entities.Light.HuePlayMidden.TurnOn(rgbColor: LightColors.Yellow);
                    Entities.Light.HuePlayLinks.TurnOn(rgbColor: LightColors.Yellow);
                    Entities.Light.HuePlayRechts.TurnOn(rgbColor: LightColors.Yellow);
                    Entities.Light.TvLight.TurnOn(rgbColor: LightColors.White);
                    break;
            }

            Thread.Sleep(_config.Timing.ShortDelay);
        } while (s.Elapsed < TimeSpan.FromMinutes(4));

        Entities.MediaPlayer.HeleHuis.VolumeSet(0.4);
        Entities.Light.TvLight.TurnOn(effect: "opal");
    }
}