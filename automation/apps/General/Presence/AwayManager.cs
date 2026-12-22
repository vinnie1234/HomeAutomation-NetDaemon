using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using Automation.Configuration;
using Automation.Enum;
using Microsoft.Extensions.Options;
using static Automation.Globals;

namespace Automation.apps.General.Presence;

/// <summary>
/// Manages the welcome-home sequence using a state machine pattern, driven off the house-wide
/// <c>input_boolean.away</c> boolean (which is derived by <see cref="PresenceManager"/>).
///
/// Per-person presence and the "both away" actions (lights/TV off, departure notification) live
/// in <see cref="PresenceManager"/>; this app only handles the transition back home.
/// </summary>
[NetDaemonApp(Id = nameof(AwayManager))]
public class AwayManager : BaseApp
{
    private readonly AppConfiguration _config;
    private HomePresenceState _currentState;
    private readonly Lock _stateLock = new();

    /// <summary>How long to wait for motion in the hall after returning home before giving up on the welcome.</summary>
    private static readonly TimeSpan ReturningTimeout = TimeSpan.FromMinutes(15);

    /// <summary>The pending timeout of the Returning state.</summary>
    private readonly SerialDisposable _returningTimeout = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="AwayManager"/> class.
    /// </summary>
    /// <param name="ha">The Home Assistant context.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="notify">The notification service.</param>
    /// <param name="scheduler">The scheduler for cron jobs.</param>
    /// <param name="config">The application configuration.</param>
    /// <param name="appConfig">The application settings.</param>
    public AwayManager(
        IHaContext ha,
        ILogger<AwayManager> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfiguration> config,
        IOptions<AppConfig> appConfig)
        : base(ha, logger, notify, scheduler, appConfig)
    {
        _config = config.Value;

        // Start in the state that matches reality, e.g. after a restart while nobody is home
        _currentState = Entities.InputBoolean.Away.IsOn() ? HomePresenceState.Away : HomePresenceState.Home;

        TriggersHandler();
    }

    /// <summary>
    /// Sets up the triggers for handling away and home states using state machine pattern.
    /// </summary>
    private void TriggersHandler()
    {
        Entities.InputBoolean.Away.WhenTurnsOn(_ => TransitionToState(HomePresenceState.Away));
        Entities.InputBoolean.Away.WhenTurnsOff(_ => TransitionToState(HomePresenceState.Returning));
        Entities.InputBoolean.Awayvincent.WhenTurnsOff(_ => TransitionToState(HomePresenceState.Returning));
        Entities.InputBoolean.Awaycarleen.WhenTurnsOff(_ => TransitionToState(HomePresenceState.Returning));
        Entities.BinarySensor.GangMotion.WhenTurnsOn(_ => HandleMotionDetected());
    }

    /// <summary>
    /// Thread-safe state transition method with logging and validation.
    /// </summary>
    /// <param name="newState">The target state to transition to.</param>
    private void TransitionToState(HomePresenceState newState)
    {
        lock (_stateLock)
        {
            var oldState = _currentState;

            // Validate state transition
            if (!IsValidStateTransition(oldState, newState)) return;

            _currentState = newState;
            Logger.LogInformation("State transition: {OldState} → {NewState}", oldState, newState);

            // Execute state-specific actions
            ExecuteStateActions(newState);
        }
    }

    /// <summary>
    /// Validates if a state transition is allowed.
    /// </summary>
    /// <param name="from">Current state.</param>
    /// <param name="to">Target state.</param>
    /// <returns>True if transition is valid.</returns>
    private static bool IsValidStateTransition(HomePresenceState from, HomePresenceState to)
    {
        return (from, to) switch
        {
            // Same state is always valid (idempotent)
            _ when from == to => true,
            // Valid transitions
            (_, HomePresenceState.Away) => true, // Can always go away
            (HomePresenceState.Away, HomePresenceState.Returning) => true,
            (HomePresenceState.Returning, HomePresenceState.WelcomingHome) => true,
            (HomePresenceState.WelcomingHome, HomePresenceState.Home) => true,
            // All other transitions are invalid
            _ => false
        };
    }

    /// <summary>
    /// Executes actions specific to entering a new state.
    /// </summary>
    /// <param name="state">The state that was just entered.</param>
    private void ExecuteStateActions(HomePresenceState state)
    {
        switch (state)
        {
            case HomePresenceState.Away:
                Logger.LogInformation("House is away, away automation active");
                break;
            case HomePresenceState.Returning:
                Logger.LogInformation("Someone is returning home, waiting for motion detection");
                // Don't wait forever: e.g. "away" can also be cleared by going to sleep, without coming home
                _returningTimeout.Disposable = Scheduler.Schedule(ReturningTimeout, () =>
                {
                    lock (_stateLock)
                    {
                        if (_currentState != HomePresenceState.Returning) return;

                        Logger.LogInformation("No motion after returning home, back to Home without welcome");
                        _currentState = HomePresenceState.Home;
                    }
                });
                break;
            case HomePresenceState.WelcomingHome:
                Task.Run(ExecuteWelcomeHomeSequenceAsync).FireAndForget(Logger);
                break;
            case HomePresenceState.Home:
                Logger.LogInformation("Home, normal automation active");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, null);
        }
    }

    /// <summary>
    /// Handles motion detection based on current state.
    /// </summary>
    private void HandleMotionDetected()
    {
        lock (_stateLock)
        {
            switch (_currentState)
            {
                // No welcome (living room scene, announcement) while someone is sleeping, e.g. at night
                case HomePresenceState.Returning when IsSleepMode:
                    Logger.LogInformation("Motion detected while returning, but someone is sleeping: no welcome home");
                    _returningTimeout.Disposable = Disposable.Empty;
                    _currentState = HomePresenceState.Home;
                    return;
                // Only trigger welcome home if we're in Returning state
                case HomePresenceState.Returning:
                    _returningTimeout.Disposable = Disposable.Empty;
                    Logger.LogInformation("Motion detected while returning - starting welcome home sequence");
                    _currentState = HomePresenceState.WelcomingHome;
                    Task.Run(ExecuteWelcomeHomeSequenceAsync).FireAndForget(Logger);
                    break;
                case HomePresenceState.Away:
                case HomePresenceState.WelcomingHome:
                case HomePresenceState.Home:
                default:
                    Logger.LogDebug("Motion detected in state {CurrentState} - no action taken", _currentState);
                    break;
            }
        }
    }

    /// <summary>
    /// Executes the complete welcome home sequence asynchronously.
    /// </summary>
    private Task ExecuteWelcomeHomeSequenceAsync()
    {
        try
        {
            Logger.LogInformation("Starting welcome home sequence");

            var houseState = GetHouseState(Entities);

            // Immediate actions
            NotifyVincentPhone(houseState);
            LightExtension.SetLightSceneWoonkamer(Entities);

            Scheduler.Schedule(_config.Timing.WelcomeHomeDelay, () =>
            {
                var message = "";

                var vincentHome = Entities.Person.VincentMaarschalkerweerd.State == "home";
                var carleenHome = Entities.Person.Carleen.State == "home" ||
                                  Entities.DeviceTracker.CarleenMobiel.State == "home";

                if (vincentHome && carleenHome)
                    message += "Welkom thuis Vincent en Carleen!";
                else if (carleenHome)
                    message += "Welkom thuis Carleen!";
                else
                    message = "Welkom thuis Vincent!";

                if (Entities.Sensor.ZedarA600FoodStorageStatus.State != "full")
                    message += " Het eten van Pixel is bijna op!";

                Notify.NotifyHouse("welcomeHome", message, true);

                // Transition to final Home state
                TransitionToState(HomePresenceState.Home);

                Logger.LogInformation("Welcome home sequence completed");
            });

            return Task.CompletedTask;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error during welcome home sequence");

            // Reset to safe state on error
            lock (_stateLock)
            {
                _currentState = HomePresenceState.Home;
                Logger.LogWarning("Reset to Home state due to error");
            }
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Sends a context-aware notification to Vincent when he comes home.
    /// </summary>
    /// <param name="houseState">The current state of the house.</param>
    private void NotifyVincentPhone(HouseState houseState)
    {
        var greeting = houseState switch
        {
            HouseState.Morning => "Goedemorgen Vincent!",
            HouseState.Day => "Welkom thuis!",
            HouseState.Evening => "Goedenavond Vincent!",
            HouseState.Night => "Welkom thuis (stil aan, het is laat!)",
            _ => "Welkom thuis Vincent!"
        };

        Notify.NotifyPhoneVincent("Thuis", greeting, canAlwaysSendNotification: true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _returningTimeout.Dispose();
        base.Dispose(disposing);
    }
}
