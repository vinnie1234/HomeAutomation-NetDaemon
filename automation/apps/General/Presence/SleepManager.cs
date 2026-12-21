using System.Reactive.Concurrency;
using System.Text.Json;
using Automation.Configuration;
using Automation.Core;
using Automation.Helpers;
using Automation.Models.Ventilation;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Presence;

public static class TestExceptionCatcher { public static Exception? CaughtException; }

/// <summary>
/// Represents an application that manages sleep routines and related automations.
/// </summary>
[NetDaemonApp(Id = nameof(SleepManager))]
public class SleepManager : BaseApp
{
    /// <summary>
    /// Gets a value indicating whether light automations are disabled.
    /// </summary>
    private bool DisableLightAutomations => Entities.InputBoolean.Disablelightautomationgeneral.IsOn();
    
    /// <summary>The dehumidifier (it has no fixed room): the integration is xtend_tuya, so it is not in the generated entities.</summary>
    public const string Dehumidifier = "humidifier.luchtontvochtiger";

    /// <summary>The mode of the dehumidifier for the night (the modes are Continuities, Auto and Sleep).</summary>
    public const string DehumidifierSleepMode = "Sleep";

    /// <summary>The mode the dehumidifier goes back to when its previous mode is not known.</summary>
    public const string DehumidifierDefaultMode = "Auto";

    /// <summary>Where the mode and the target humidity the dehumidifier had before the night are kept (so they survive a restart).</summary>
    private const string DehumidifierModeBeforeSleepKey = "DehumidifierModeBeforeSleep";

    /// <summary>
    /// How long after a change of mode the target humidity is checked: the device sets its own target when its mode changes (the sleep mode
    /// goes to 60%), and reports that a few seconds later.
    /// </summary>
    private static readonly TimeSpan[] DehumidifierTargetChecks = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60)];

    private readonly IDataRepository _storage;

    /// <summary>
    /// Initializes a new instance of the <see cref="SleepManager"/> class.
    /// </summary>
    /// <param name="ha">The Home Assistant context.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="notify">The notification service.</param>
    /// <param name="scheduler">The scheduler for cron jobs.</param>
    /// <param name="storage">The data repository for storing and retrieving data.</param>
    /// <param name="config">The application settings.</param>
    public SleepManager(
        IHaContext ha,
        ILogger<SleepManager> logger,
        INotify notify,
        IScheduler scheduler,
        IDataRepository storage,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        _storage = storage;
        
        AwakeExtraChecks();
        ScheduleCarleenWakeUp();
        
        Entities.InputBoolean.Sleepingvincent.WhenTurnsOff(_ => WakeUp());
        Entities.InputBoolean.Sleepingvincent.WhenTurnsOn(_ => Sleeping());
        Entities.InputBoolean.Sleepingcarleen.WhenTurnsOff(_ => CarleenWokeUp());

        Scheduler.ScheduleCronNl("00 10 * * *", () =>
        {
            if (!VincentSchedule.IsDayOff(Scheduler.NowNl().DayOfWeek) && Entities.InputBoolean.Sleepingvincent.IsOn() && Entities.InputBoolean.Datenight.IsOff())
                Entities.InputBoolean.Sleepingvincent.TurnOff();
        });
    }

    /// <summary>
    /// Executes the wake-up routine for Vincent.
    /// Rollerblind is skipped if Carleen is still home and sleeping.
    /// </summary>
    private void WakeUp()
    {
        try {
            var carleenStillSleeping = Carleen is { IsHome: true, IsSleeping: true };

            if (!carleenStillSleeping)
                OpenRollerblind();

            // A day working at home: the desk light is on as soon as he is awake
            if (Vincent.IsHome && VincentSchedule.IsHomeWorkDay(Scheduler.NowNl().DayOfWeek))
                Entities.Light.Bureau.TurnOn();

            SendBatteryWarning();
            DehumidifierBackToNormalWhenEveryoneIsAwake();
        } catch (Exception ex) {
            Logger.LogError(ex, "Error in the wake-up routine");
            TestExceptionCatcher.CaughtException = ex;
        }
    }

    /// <summary>
    /// Opens the rollerblind at the appropriate position: fully on days off, partially on work days.
    /// </summary>
    private void OpenRollerblind()
    {
        if (IsSleepMode) return;

        // The rollerblind is not moved for now (commented out on purpose; only the bedroom light stays)
        if (VincentSchedule.IsDayOff(Scheduler.NowNl().DayOfWeek))
        {
            // Entities.Cover.Rollerblind0003.SetCoverPosition(100);
            Entities.Light.Slaapkamer.TurnOn(brightnessPct: 30);
        }
        // else if ((Entities.Cover.Rollerblind0003.Attributes?.CurrentPosition ?? 0) < 100)
        //     Entities.Cover.Rollerblind0003.SetCoverPosition(45);
    }

    /// <summary>
    /// Called when Carleen wakes up. Opens the rollerblind if Vincent is already awake.
    /// </summary>
    private void CarleenWokeUp()
    {
        try
        {
            DehumidifierBackToNormalWhenEveryoneIsAwake();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error putting the dehumidifier back to normal");
        }

        if (!Carleen.IsHome) return;
        if (!Vincent.IsSleeping)
            OpenRollerblind();
    }

    /// <summary>
    /// Executes the sleeping routine.
    /// </summary>
    private void Sleeping()
    {
        try {
            Logger.LogDebug("Sleep Routine started");

            if (Carleen.IsHome)
                Entities.InputBoolean.Sleepingcarleen.TurnOn();

            ChangeRelevantHouseState();
            TurnAllLightsOut();
            SendBatteryWarning();
            Entities.MediaPlayer.LivingRoomTv.TurnOff();
            DehumidifierToSleepMode();
            // Entities.Cover.Rollerblind0003.SetCoverPosition(0); // rollerblind not moved for now
            var now = Scheduler.NowNl();
            // Going to bed after midnight still belongs to the evening before: then "tomorrow" is the day after today, and the garbage of
            // that day is for the reminder of tonight (Alarm.GarbageCheck, 22:00). Only today's garbage can still be forgotten.
            var message = Entities.Sensor.AfvalMorgen.State;
            if (now.Hour < 07)
            {
                ActivityContext.Note("Na middernacht: alleen het afval van vandaag telt");
                message = Entities.Sensor.AfvalVandaag.State;
            }

            // Like Alarm's garbage check: no reminder when there's no garbage or the sensor has no value
            if (message is not (null or "" or "Geen" or "unknown" or "unavailable"))
                Notify.NotifyPeopleHome("Vergeet het afval niet",
                    $"Vergeet je niet op {message} buiten te zetten?", true);

            // The day of the PetSnowy starts at 06:00 (PetSnowyCleaning): after midnight it still counts as yesterday
            var cleanedToday = PetSnowyCleaning.IsCleanedToday(_storage, now);
            if (!cleanedToday)
                Notify.NotifyPeopleHome("PetSnowy is vandaag nog niet geschoond", "De PetSnowy heeft vandaag nog niet schoongemaakt", true);
        } catch (Exception ex) {
            Logger.LogError(ex, "Error in the sleep routine");
            TestExceptionCatcher.CaughtException = ex;
        }
    }

    /// <summary>
    /// Puts the dehumidifier on its sleep mode (quiet) when it is on and not on that mode yet, and remembers its mode and target humidity so
    /// both go back in the morning. The target humidity is kept as it was: the device sets its own on the sleep mode (60%). One that is off
    /// stays off: someone turned it off. One that is on sleep mode already was set so by someone: it is left alone, also in the morning.
    /// </summary>
    private void DehumidifierToSleepMode()
    {
        var state = HaContext.GetState(Dehumidifier);
        if (state?.State != "on") return;

        var mode = DehumidifierMode(state);
        if (mode == DehumidifierSleepMode)
        {
            _storage.Save(DehumidifierModeBeforeSleepKey, new DehumidifierBeforeSleep());
            return;
        }

        var target = DehumidifierTarget(state);
        _storage.Save(DehumidifierModeBeforeSleepKey, new DehumidifierBeforeSleep { Mode = mode ?? DehumidifierDefaultMode, Humidity = target });
        HaContext.CallService("humidifier", "set_mode", ServiceTarget.FromEntity(Dehumidifier), new { mode = DehumidifierSleepMode });
        KeepDehumidifierTarget(target);
    }

    /// <summary>
    /// Puts the dehumidifier back on the mode and the target humidity it had before the night, once Vincent and Carleen are both awake (the
    /// one who wakes up last does it). Only what the app changed is changed back: not a dehumidifier that is off, and not one someone put on
    /// another mode meanwhile.
    /// </summary>
    private void DehumidifierBackToNormalWhenEveryoneIsAwake()
    {
        if (Entities.InputBoolean.Sleepingvincent.IsOn() || Entities.InputBoolean.Sleepingcarleen.IsOn()) return;

        var before = _storage.Get<DehumidifierBeforeSleep>(DehumidifierModeBeforeSleepKey);
        if (string.IsNullOrEmpty(before?.Mode)) return;

        _storage.Save(DehumidifierModeBeforeSleepKey, new DehumidifierBeforeSleep());
        var state = HaContext.GetState(Dehumidifier);
        if (state?.State != "on" || DehumidifierMode(state) != DehumidifierSleepMode) return;

        HaContext.CallService("humidifier", "set_mode", ServiceTarget.FromEntity(Dehumidifier), new { mode = before.Mode });
        KeepDehumidifierTarget(before.Humidity);
    }

    /// <summary>
    /// Sets the target humidity back to the given value when the device changed it after a change of mode. Looked at a few times, because the
    /// device reports its own change late; a target that is right already is left alone.
    /// </summary>
    private void KeepDehumidifierTarget(double? target)
    {
        if (target is not { } wanted) return;

        foreach (var delay in DehumidifierTargetChecks)
        {
            Scheduler.Schedule(delay, () =>
            {
                try
                {
                    var state = HaContext.GetState(Dehumidifier);
                    if (state?.State != "on" || DehumidifierTarget(state) is not { } current || Math.Abs(current - wanted) < 0.5) return;

                    HaContext.CallService("humidifier", "set_humidity", ServiceTarget.FromEntity(Dehumidifier), new { humidity = wanted });
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Error setting the target humidity of the dehumidifier back");
                }
            });
        }
    }

    private static string? DehumidifierMode(EntityState state) =>
        state.AttributesJson is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;

    private static double? DehumidifierTarget(EntityState state) =>
        state.AttributesJson is { ValueKind: JsonValueKind.Object } a && a.TryGetProperty("humidity", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetDouble() : null;

    /// <summary>
    /// Changes relevant house states when sleeping.
    /// </summary>
    private void ChangeRelevantHouseState()
    {
        // Going to sleep means being home: clear Vincent's away so the derived "away" follows.
        // (Carleen's away is left alone: it only says whether she is home.)
        Entities.InputBoolean.Awayvincent.TurnOff();
        Entities.InputBoolean.Douchen.TurnOff();
    }

    /// <summary>
    /// Sends a battery warning if certain devices have low battery.
    /// </summary>
    private void SendBatteryWarning()
    {
        var message = "";

        // An unknown/unavailable battery level (null) is not "almost empty"
        if (Entities.Sensor.VincentPhoneBatteryLevel.State is < 30 &&
            Entities.BinarySensor.VincentPhoneIsCharging.IsOff())
            message = "Telefoon van Vincent is bijna leeg.";

        if (Entities.Sensor.CarleenMobielBatteryLevel.State is < 30 &&
            Entities.Sensor.CarleenMobielBatteryState.State is not ("charging" or "full"))
        {
            if(!string.IsNullOrEmpty(message))
                message += " En ";
            message += "Telefoon van Carleen is bijna leeg.";
        }

        // To the phones, not the speakers: this runs when going to sleep or waking up, and nothing is
        // announced through the speakers while someone is sleeping
        if (!string.IsNullOrEmpty(message))
            Notify.NotifyPeopleHome("Telefoon bijna leeg", message, true);

        if (Entities.Sensor.TabS6VanVincentBatterij.State is < 30 && Entities.BinarySensor.TabS6VanVincentOpVoedingAangesloten.IsOff())
            Notify.NotifyPhoneVincent("Tabled bijna leeg", "Je moet je tabled opladen", true);
    }

    /// <summary>
    /// Turns off all lights if light automations are not disabled.
    /// </summary>
    private void TurnAllLightsOut()
    {
        if (!DisableLightAutomations) 
            Entities.Light.TurnAllOff();
    }
    
    /// <summary>
    /// Performs extra checks when the system is awake.
    /// </summary>
    private void AwakeExtraChecks()
    {
        Entities.MediaPlayer.LivingRoomTv.WhenTurnsOn(_ =>
        {
            if (Entities.InputBoolean.Sleepingvincent.IsOn()) 
                Entities.InputBoolean.Sleepingvincent.TurnOff();
            
            if (Entities.InputBoolean.Sleepingcarleen.IsOn()) 
                Entities.InputBoolean.Sleepingcarleen.TurnOff();
        });

        Entities.Light.Bureau.WhenTurnsOn(_ =>
        {
            if (Entities.InputBoolean.Sleepingvincent.IsOn()) 
                Entities.InputBoolean.Sleepingvincent.TurnOff();            
        });

        // The bedroom ceiling light in the morning means getting up; in the evening it must not end the night
        Entities.Light.Plafondslaapkamer.WhenTurnsOn(_ =>
        {
            switch (Scheduler.NowNl().Hour)
            {
                case 9:
                {
                    if (!Vincent.IsHome)
                    {
                        Entities.InputBoolean.Sleepingcarleen.TurnOff();
                        Entities.InputBoolean.Sleepingvincent.TurnOff();
                    }

                    break;
                }
                case >= 10 and < 14:
                    Entities.InputBoolean.Sleepingcarleen.TurnOff();
                    Entities.InputBoolean.Sleepingvincent.TurnOff();
                    break;
            }
        });
    }
    
    /// <summary>
    /// Schedules Carleen's sleeping boolean to turn off at 09:00. Cancels any previous schedule.
    /// </summary>
    private void ScheduleCarleenWakeUp()
    {
        Scheduler.ScheduleCronNl("00 10 * * *", () =>
        {
            if (Carleen is { IsHome: true, IsSleeping: true })
            {
                Logger.LogInformation("Scheduled 10:00 wake-up: setting Carleen sleeping off");
                Entities.InputBoolean.Sleepingcarleen.TurnOff();
            }
        });
    }
}