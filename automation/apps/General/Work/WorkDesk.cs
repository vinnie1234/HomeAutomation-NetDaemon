using System.Reactive.Concurrency;
using Automation.Configuration;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Work;

/// <summary>
/// The power of Vincent's desk (<c>light.stekker_bureau</c>, the plug of the desk) follows his work laptop (<see cref="WorkLaptop"/>):
/// <list type="bullet">
/// <item>The laptop starts: the desk goes on when it is off.</item>
/// <item>While he works and the laptop is on, a desk that is on never stays off: when something turns it off it is turned on again.</item>
/// <item>The laptop goes off while he works at home: the desk goes off after <see cref="OffDelay"/>, unless the laptop is on again by then.</item>
/// </list>
/// "Works at home" is: it is a home work day, and he is home and awake. Awake, because <see cref="Presence.SleepManager"/> reads the desk going on as
/// getting up: turning it on while he sleeps (a laptop that wakes up at night, or the lights going out at bedtime) would end his night.
/// </summary>
[NetDaemonApp(Id = nameof(WorkDesk))]
public class WorkDesk : BaseApp
{
    /// <summary>How long the desk stays on after the laptop went off.</summary>
    public static readonly TimeSpan OffDelay = TimeSpan.FromMinutes(5);

    private IDisposable? _pendingOff;

    public WorkDesk(
        IHaContext ha,
        ILogger<WorkDesk> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        Entities.Sensor.WerkLaptopUptime.StateChanges()
            .Where(x => WorkLaptop.IsAvailable(x.Old?.State) != WorkLaptop.IsAvailable(x.New?.State))
            .Subscribe(x =>
            {
                if (WorkLaptop.IsAvailable(x.New?.State)) LaptopStarted();
                else LaptopStopped();
            });

        // Only a desk that was on and goes off: a plug that comes back from unavailable is not a switch-off
        Entities.Light.StekkerBureau.StateChanges()
            .Where(x => x.Old.IsOn() && x.New.IsOff())
            .Subscribe(_ => DeskWentOff());
    }

    /// <summary>Whether he works at home right now: a home work day, and he is home and awake.</summary>
    private bool WorksAtHome() =>
        Vincent is { IsHome: true, IsSleeping: false } && VincentSchedule.IsHomeWorkDay(Scheduler.NowNl().DayOfWeek);

    private void LaptopStarted()
    {
        // Back on in time: the desk does not have to go off
        _pendingOff?.Dispose();
        _pendingOff = null;

        if (!Vincent.IsHome || Vincent.IsSleeping || Entities.Light.StekkerBureau.IsOn()) return;
        Logger.LogInformation("The work laptop started: the desk goes on");
        Entities.Light.StekkerBureau.TurnOn();
    }

    private void LaptopStopped()
    {
        if (!WorksAtHome()) return;

        Logger.LogDebug("The work laptop went off while Vincent works at home: the desk goes off in {Delay}", OffDelay);
        _pendingOff?.Dispose();
        _pendingOff = Scheduler.Schedule(OffDelay, SwitchOff);
    }

    private void SwitchOff()
    {
        _pendingOff = null;
        if (WorkLaptop.IsOnline(HaContext) || !Entities.Light.StekkerBureau.IsOn()) return;

        Logger.LogInformation("The work laptop has been off for {Delay}: the desk goes off", OffDelay);
        Entities.Light.StekkerBureau.TurnOff();
    }

    /// <summary>Whether he works right now with the laptop online and is awake: a home work day at home, or working mode on.</summary>
    private bool KeepsDeskOn() =>
        !Vincent.IsSleeping && WorkLaptop.IsOnline(HaContext) && (WorksAtHome() || VincentSchedule.Working.IsOn());

    private void DeskWentOff()
    {
        if (!KeepsDeskOn()) return;

        Logger.LogInformation("The desk went off while Vincent works and the laptop is on: the desk goes on again");
        Entities.Light.StekkerBureau.TurnOn();
    }
}
