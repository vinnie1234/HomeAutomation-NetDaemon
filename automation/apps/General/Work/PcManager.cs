using System.Reactive.Concurrency;
using Automation.Configuration;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Work;

/// <summary>
/// Represents an application that manages the PC and its related actions.
/// </summary>
[NetDaemonApp(Id = nameof(PcManager))]
public class PcManager : BaseApp
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PcManager"/> class.
    /// </summary>
    /// <param name="ha">The Home Assistant context.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="notify">The notification service.</param>
    /// <param name="scheduler">The scheduler for cron jobs.</param>
    /// <param name="config">The application settings.</param>
    public PcManager(
        IHaContext ha,
        ILogger<PcManager> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        Entities.InputButton.StartPc
            .StateChanges()
            .Subscribe(_ =>
            {
                Entities.Light.StekkerBureau.TurnOn();
                Entities.Light.Nachtkastje.TurnOff();
                if (!IsSleepMode)
                    Entities.Light.PlafondSlaapkamer.TurnOn();
                Entities.MediaPlayer.LivingRoomTv.TurnOff();
            });

    }
}