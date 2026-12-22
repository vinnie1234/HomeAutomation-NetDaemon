using System.Reactive.Concurrency;
using Automation.Configuration;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.System;

/// <summary>
/// Represents an application that saves the state of lights and alarms, so <see cref="Reset"/> can restore
/// the lights after a restart.
/// </summary>
[NetDaemonApp(Id = nameof(SaveInState))]
public class SaveInState : BaseApp, IAsyncInitializable
{
    /// <summary>Saves once the lights have been unchanged for this long, instead of on every single change.</summary>
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(10);

    private readonly IDataRepository _storage;

    public SaveInState(
        IHaContext ha,
        ILogger<SaveInState> logger,
        INotify notify,
        IScheduler scheduler,
        IDataRepository storage,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        _storage = storage;
    }

    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        // Keep the snapshot up to date while running, so Reset restores the state from just before a restart.
        // Not at startup: that would overwrite the snapshot before Reset has used it.
        HaContext.StateChanges()
            .Where(change => change.Entity.EntityId.StartsWith("light.", StringComparison.Ordinal))
            .Throttle(SaveDelay, Scheduler)
            .Subscribe(_ => SaveStates());

        _storage.Save<List<AlarmStateModel?>>("AlarmState", []);

        return Task.CompletedTask;
    }

    private void SaveStates()
    {
        var lightStates = _storage.Get<List<LightStateModel>>("LightState") ?? [];

        foreach (var property in Entities.Light.GetType().GetProperties())
            if (property.GetValue(Entities.Light, null) is LightEntity light)
                SetLightEntityState(lightStates, light);

        _storage.Save("LightState", lightStates);

        Logger.LogDebug("Saved the light states");
    }

    /// <summary>
    /// Sets the state of a light entity in the list of light states.
    /// A light without a real state (unavailable/unknown, e.g. while Home Assistant restarts) keeps its
    /// previous entry, otherwise Reset would turn it off.
    /// </summary>
    /// <param name="lightStates">The light states to update.</param>
    /// <param name="entity">The light entity to set the state for.</param>
    private static void SetLightEntityState(List<LightStateModel> lightStates, LightEntity entity)
    {
        if (entity.State is not ("on" or "off")) return;

        lightStates.RemoveAll(lightStateModel => lightStateModel.EntityId == entity.EntityId);

        lightStates.Add(new LightStateModel(entityId: entity.EntityId, rgbColors: entity.Attributes?.RgbColor,
            brightness: entity.Attributes?.Brightness, colorTempKelvin: entity.Attributes?.ColorTempKelvin,
            isOn: entity.IsOn(), supportedColorModes: entity.Attributes?.SupportedColorModes));
    }
}
