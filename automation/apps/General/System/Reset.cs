using System.Reactive.Concurrency;
using Automation.Configuration;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.System;

[NetDaemonApp(Id = nameof(Reset))]
public class Reset : BaseApp
{
    private readonly IDataRepository _storage;
    private List<LightStateModel>? LightEntitiesStates { get; set; }

    public Reset(
        IHaContext ha,
        ILogger<Reset> logger,
        INotify notify,
        IScheduler scheduler,
        IDataRepository storage,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        _storage = storage;
        LightEntitiesStates = [];

        if (Entities.InputBoolean.Disablereset.IsOff())
            ResetLights();
    }

    private void ResetLights()
    {
        LightEntitiesStates = _storage.Get<List<LightStateModel>>("LightState");

        Logger.LogDebug("Get {Count} light states", LightEntitiesStates?.Count);

        var properties = Entities.Light.GetType().GetProperties();

        foreach (var property in properties)
        {
            var lightObject = property.GetValue(Entities.Light, null);
            if (lightObject is not LightEntity light) continue;

            var oldStateLight = LightEntitiesStates?
                .Find(lightStateModel => lightStateModel.EntityId == light.EntityId);

            ActualResetLight(oldStateLight, light);
        }
    }

    private static void ActualResetLight(LightStateModel? oldStateLight, LightEntity light)
    {
        if (oldStateLight != null)
            switch (oldStateLight.IsOn)
            {
                case false:
                    light.TurnOff();
                    break;
                case true:
                    TurnOnReset(oldStateLight, light);
                    break;
            }
    }

    private static void TurnOnReset(LightStateModel oldStateLight, LightEntity light)
    {
        if ((light.Attributes?.SupportedColorModes ?? []).Any(x => x == "xy"))
        {
            if (oldStateLight.RgbColors != null)
            {
                // Translate the value from IReadOnlyList<double> to IReadOnlyCollection<int>
                IReadOnlyCollection<int> lightColorInInt =
                [
                    (int)oldStateLight.RgbColors[0], (int)oldStateLight.RgbColors[1], (int)oldStateLight.RgbColors[2]
                ];
                light.TurnOn(
                    rgbColor: lightColorInInt,
                    brightnessPct: ToBrightnessPct(oldStateLight.Brightness)
                );
            }
        }
        else
        {
            if (light.Attributes == null ||
                (light.Attributes?.SupportedColorModes ??
                 [])
                .Any(x => x == "onoff"))
                light.TurnOn();
            else
                light.TurnOn(
                    colorTempKelvin: oldStateLight.ColorTempKelvin,
                    brightnessPct: ToBrightnessPct(oldStateLight.Brightness)
                );
        }
    }

    /// <summary>
    /// Converts a stored Home Assistant <c>brightness</c> attribute (0-255) to the
    /// <c>brightness_pct</c> value (1-100) the light <c>turn_on</c> service expects.
    /// </summary>
    /// <param name="brightness">The stored brightness attribute, or <c>null</c> when unknown.</param>
    /// <returns>The brightness percentage, or <c>null</c> when no brightness was stored.</returns>
    private static long? ToBrightnessPct(double? brightness)
    {
        if (brightness is null) return null;

        var pct = (long)Math.Round(brightness.Value / 255d * 100d);
        return Math.Clamp(pct, 1, 100);
    }
}