using System.Globalization;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using Automation.Configuration;
using Automation.Models.Energy;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Household;

/// <summary>
/// Tracks cumulative water costs (<c>sensor.water_totale_kosten</c>, in EUR with <c>state_class: total_increasing</c>)
/// for the Home Assistant Energy Dashboard. Each increase of <c>sensor.watermeter_total_water_usage</c> (m³) is priced
/// at the active year's drinking water + BoL rate, and the annual capacity fee (vastrecht) is added daily right after
/// Dutch midnight so year transitions (such as 2026 to 2027) apply automatically.
/// </summary>
[NetDaemonApp(Id = nameof(WaterCostTracker))]
public class WaterCostTracker : BaseApp
{
    public const string SensorId = "sensor.water_totale_kosten";
    private const string StorageKey = "WaterCostState";

    private readonly IDataRepository _storage;
    private readonly IEntityManager _entityManager;
    private readonly WaterTariffConfiguration _tariffs;
    private readonly Lock _lock = new();
    private readonly CompositeDisposable _subscriptions = [];
    private readonly WaterCostState _state;
    private bool _sensorReady;

    public WaterCostTracker(
        IHaContext ha,
        ILogger<WaterCostTracker> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config,
        IOptions<AppConfiguration> appConfiguration,
        IDataRepository storage,
        IEntityManager entityManager)
        : base(ha, logger, notify, scheduler, config)
    {
        _storage = storage;
        _entityManager = entityManager;
        _tariffs = appConfiguration.Value.WaterTariffs;
        _state = _storage.Get<WaterCostState>(StorageKey) ?? new WaterCostState();

        _subscriptions.Add(
            Entities.Sensor.WatermeterTotalWaterUsage.StateChanges()
                .Subscribe(change => OnMeterChanged(change.New?.State)));

        // Schedule 5 seconds after midnight (Dutch time) so a timer firing a few milliseconds early never runs on the old date
        _subscriptions.Add(
            Scheduler.RunDaily(new TimeSpan(0, 0, 5), OnNewDay));

        CreateSensorAsync().FireAndForget(Logger);
    }

    private async Task CreateSensorAsync()
    {
        try
        {
            if (!_entityManager.EntityExists(SensorId))
                await _entityManager.CreateAsync(SensorId, new EntityCreationOptions
                {
                    Name = "Water totale kosten",
                    DeviceClass = "monetary",
                    StateClass = "total_increasing",
                    UnitOfMeasurement = "EUR",
                    Icon = "mdi:water-check"
                });

            lock (_lock)
            {
                _sensorReady = true;
                var now = Scheduler.NowNl();
                var today = DateOnly.FromDateTime(now.Date);
                var changed = CatchUpFixedFeesLocked(today);
                if (ProcessMeterReadingLocked(Entities.Sensor.WatermeterTotalWaterUsage.State, now.Year))
                    changed = true;

                if (changed) _storage.Save(StorageKey, _state);
                PublishLocked(now);
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not create {SensorId}", SensorId);
        }
    }

    private void OnMeterChanged(double? reading)
    {
        if (reading is null) return;

        lock (_lock)
        {
            var now = Scheduler.NowNl();
            var today = DateOnly.FromDateTime(now.Date);
            var changed = CatchUpFixedFeesLocked(today);
            if (ProcessMeterReadingLocked(reading, now.Year))
                changed = true;

            if (!changed) return;
            _storage.Save(StorageKey, _state);
            if (_sensorReady) PublishLocked(now);
        }
    }

    private void OnNewDay()
    {
        lock (_lock)
        {
            var now = Scheduler.NowNl();
            var today = DateOnly.FromDateTime(now.Date);
            if (CatchUpFixedFeesLocked(today))
                _storage.Save(StorageKey, _state);

            if (_sensorReady) PublishLocked(now);
        }
    }

    private bool CatchUpFixedFeesLocked(DateOnly today)
    {
        if (!DateOnly.TryParseExact(_state.LastFixedFeeDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var lastDate))
        {
            AddFixedFeeForDateLocked(today);
            _state.LastFixedFeeDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return true;
        }

        if (lastDate >= today) return false;

        for (var date = lastDate.AddDays(1); date <= today; date = date.AddDays(1))
            AddFixedFeeForDateLocked(date);

        _state.LastFixedFeeDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return true;
    }

    private void AddFixedFeeForDateLocked(DateOnly date)
    {
        var (tariff, isFallback) = _tariffs.ResolveTariff(date.Year);
        CheckFallbackWarningLocked(date.Year, tariff, isFallback);
        _state.FixedFeeCost += tariff.DailyFixedFee(date.Year);
    }

    private bool ProcessMeterReadingLocked(double? reading, int year)
    {
        if (reading is not { } current || double.IsNaN(current) || double.IsInfinity(current) || current < 0)
            return false;

        if (_state.LastMeterM3 is not { } previous)
        {
            _state.LastMeterM3 = current;
            return true;
        }

        if (current == previous) return false;

        if (current < previous)
        {
            Logger.LogWarning("Watermeterstand daalde van {Previous} m³ naar {Current} m³; nieuwe stand overgenomen zonder kosten te verlagen",
                previous, current);
            _state.LastMeterM3 = current;
            return true;
        }

        var deltaM3 = current - previous;
        var (tariff, isFallback) = _tariffs.ResolveTariff(year);
        CheckFallbackWarningLocked(year, tariff, isFallback);

        _state.UsageM3 += deltaM3;
        _state.UsageCost += deltaM3 * tariff.TotalPerM3;
        _state.LastMeterM3 = current;
        return true;
    }

    private void CheckFallbackWarningLocked(int year, WaterYearTariff tariff, bool isFallback)
    {
        if (!isFallback || _state.LastWarnedFallbackYear == year) return;

        _state.LastWarnedFallbackYear = year;
        Logger.LogWarning("Geen watertarief geconfigureerd voor {Year}; valt terug op tarief van {FallbackYear}", year, tariff.Year);
        Notify.NotifyPhoneVincent(
            $"Watertarief {year} ontbreekt",
            $"Er is nog geen Vitens-watertarief voor {year} ingesteld. Het tarief van {tariff.Year} (€ {tariff.TotalPerM3.ToString("0.000", CultureInfo.InvariantCulture)}/m³) wordt tijdelijk gebruikt.",
            false,
            TimeSpan.FromDays(1).TotalMinutes);
    }

    private void PublishLocked(DateTimeOffset now)
    {
        var (tariff, isFallback) = _tariffs.ResolveTariff(now.Year);
        _entityManager.SetState(SensorId, Math.Round(_state.TotalCost, 4), new
        {
            tarief_jaar = tariff.Year,
            tarief_fallback = isFallback,
            prijs_per_m3 = Math.Round(tariff.TotalPerM3, 4),
            drinkwater_per_m3 = Math.Round(tariff.DrinkingWaterPerM3, 4),
            bol_per_m3 = Math.Round(tariff.WaterTaxPerM3, 4),
            vastrecht_per_jaar = Math.Round(tariff.AnnualFixedFee, 2),
            vastrecht_per_dag = Math.Round(tariff.DailyFixedFee(now.Year), 4),
            verbruik_m3 = Math.Round(_state.UsageM3, 3),
            verbruik_kosten = Math.Round(_state.UsageCost, 2),
            vastrecht_kosten = Math.Round(_state.FixedFeeCost, 2),
            laatste_meterstand_m3 = _state.LastMeterM3,
            laatste_vastrecht_datum = _state.LastFixedFeeDate,
            bijgewerkt = now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _subscriptions.Dispose();
        base.Dispose(disposing);
    }
}
