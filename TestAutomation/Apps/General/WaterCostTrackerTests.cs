using System.Text.Json;
using Automation.apps.General.Household;
using Automation.Configuration;
using Automation.Interfaces;
using Automation.Models.Energy;
using Automation.Repository;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class WaterCostTrackerTests : IDisposable
{
    private const string WaterMeter = "sensor.watermeter_total_water_usage";
    private const string StorageKey = "WaterCostState";

    private readonly AppTestContext _ctx = AppTestContext.New();
    private readonly IEntityManager _entityManager = Substitute.For<IEntityManager>();
    private readonly string _storagePath = Path.Combine(Path.GetTempPath(), $"WaterCostTrackerTests_{Guid.NewGuid():N}");
    private readonly IDataRepository _storage;

    public WaterCostTrackerTests()
    {
        Directory.CreateDirectory(_storagePath);
        _storage = new DataRepository(_storagePath, Substitute.For<ILogger>());
        _entityManager.EntityExists(WaterCostTracker.SensorId).Returns(true);
    }

    public void Dispose()
    {
        _ctx.Dispose();
        if (Directory.Exists(_storagePath))
            Directory.Delete(_storagePath, recursive: true);
    }

    private void SetMeterState(string state) =>
        _ctx.HaContext.GetState(WaterMeter).Returns(new EntityState { EntityId = WaterMeter, State = state });

    private WaterCostTracker CreateApp() =>
        _ctx.InitApp<WaterCostTracker>(
            Options.Create(new AppConfig()),
            Options.Create(_ctx.Config),
            _storage,
            _entityManager);

    private WaterCostState SavedState() => _storage.Get<WaterCostState>(StorageKey)!;

    private (double State, JsonElement Attributes) LastPublished()
    {
        var call = _entityManager.ReceivedCalls().Last(c => c.GetMethodInfo().Name == nameof(IEntityManager.SetState));
        var state = Convert.ToDouble(call.GetArguments()[1]);
        var attributes = JsonSerializer.SerializeToElement(call.GetArguments()[2]);
        return (state, attributes);
    }

    [Fact]
    public void Initializes_BaselineWithoutChargingHistoricalUsage_AndCreatesMonetaryTotalIncreasingSensor()
    {
        _entityManager.EntityExists(WaterCostTracker.SensorId).Returns(false);
        _ctx.SetCurrentTime(new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc));
        SetMeterState("261.264");

        using var _ = CreateApp();

        _entityManager.Received(1).CreateAsync(
            WaterCostTracker.SensorId,
            Arg.Is<EntityCreationOptions>(o =>
                o.Name == "Water totale kosten" &&
                o.DeviceClass == "monetary" &&
                o.StateClass == "total_increasing" &&
                o.UnitOfMeasurement == "EUR"));

        var saved = SavedState();
        saved.LastMeterM3.Should().Be(261.264);
        saved.UsageM3.Should().Be(0);
        saved.UsageCost.Should().Be(0);
        saved.FixedFeeCost.Should().BeApproximately(56.68 / 365.0, 0.00001);

        var (state, attrs) = LastPublished();
        state.Should().BeApproximately(Math.Round(56.68 / 365.0, 4), 0.0001);
        attrs.GetProperty("tarief_jaar").GetInt32().Should().Be(2026);
        attrs.GetProperty("prijs_per_m3").GetDouble().Should().Be(1.817);
    }

    [Fact]
    public void WaterUsageIn2026_Uses2026DrinkwaterPlusBolRate()
    {
        _ctx.SetCurrentTime(new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc));
        SetMeterState("261.264");
        using var _ = CreateApp();

        _ctx.ChangeStateFor(WaterMeter).FromState("261.264").ToState("262.764");

        var saved = SavedState();
        saved.UsageM3.Should().BeApproximately(1.5, 0.0001);
        saved.UsageCost.Should().BeApproximately(1.5 * 1.817, 0.0001);

        var expectedTotal = Math.Round(1.5 * 1.817 + 56.68 / 365.0, 4);
        LastPublished().State.Should().BeApproximately(expectedTotal, 0.0001);
    }

    [Fact]
    public void NewYearRollover_2026To2027_SwitchesFixedFeeAndUsageRateAutomatically()
    {
        // 2026-12-31 23:55 Dutch time = 22:55 UTC
        _ctx.SetCurrentTime(new DateTime(2026, 12, 31, 22, 55, 0, DateTimeKind.Utc));
        SetMeterState("261.000");
        using var _ = CreateApp();

        // Advance past Dutch midnight (2027-01-01 00:05 Dutch time)
        _ctx.AdvanceTimeBy(TimeSpan.FromMinutes(10).Ticks);

        var afterMidnight = SavedState();
        var expectedFixed = 56.68 / 365.0 + 58.53 / 365.0;
        afterMidnight.FixedFeeCost.Should().BeApproximately(expectedFixed, 0.00001);
        afterMidnight.LastFixedFeeDate.Should().Be("2027-01-01");

        _ctx.ChangeStateFor(WaterMeter).FromState("261.000").ToState("263.000");

        var afterUsage = SavedState();
        afterUsage.UsageCost.Should().BeApproximately(2.0 * 1.981, 0.0001);

        var (state, attrs) = LastPublished();
        state.Should().BeApproximately(Math.Round(expectedFixed + 2.0 * 1.981, 4), 0.0001);
        attrs.GetProperty("tarief_jaar").GetInt32().Should().Be(2027);
        attrs.GetProperty("prijs_per_m3").GetDouble().Should().Be(1.981);
        attrs.GetProperty("drinkwater_per_m3").GetDouble().Should().Be(1.38);
        attrs.GetProperty("bol_per_m3").GetDouble().Should().Be(0.601);
        attrs.GetProperty("tarief_fallback").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void Restart_CatchesUpMissedFixedFeeDaysAcrossYearBoundary_AndMissedMeterUsage()
    {
        _storage.Save(StorageKey, new WaterCostState
        {
            LastMeterM3 = 100.0,
            LastFixedFeeDate = "2026-12-30",
            UsageM3 = 10.0,
            UsageCost = 18.17,
            FixedFeeCost = 1.0
        });

        _ctx.SetCurrentTime(new DateTime(2027, 1, 2, 9, 0, 0, DateTimeKind.Utc));
        SetMeterState("102.0");

        using var _ = CreateApp();

        var saved = SavedState();
        // Missed days: 2026-12-31 (2026 rate) + 2027-01-01 (2027 rate) + 2027-01-02 (2027 rate)
        var expectedFixed = 1.0 + 56.68 / 365.0 + 2 * (58.53 / 365.0);
        saved.FixedFeeCost.Should().BeApproximately(expectedFixed, 0.00001);
        saved.UsageCost.Should().BeApproximately(18.17 + 2.0 * 1.981, 0.0001);
        saved.LastFixedFeeDate.Should().Be("2027-01-02");
        saved.LastMeterM3.Should().Be(102.0);
    }

    [Fact]
    public void MeterResetOrUnavailable_NeverDecreasesTotalCost()
    {
        _ctx.SetCurrentTime(new DateTime(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc));
        SetMeterState("261.000");
        using var _ = CreateApp();

        _ctx.ChangeStateFor(WaterMeter).FromState("261.000").ToState("262.000");
        var costBeforeReset = SavedState().TotalCost;

        _ctx.ChangeStateFor(WaterMeter).FromState("262.000").ToState("unavailable");
        SavedState().TotalCost.Should().BeApproximately(costBeforeReset, 0.00001);

        _ctx.ChangeStateFor(WaterMeter).FromState("unavailable").ToState("0.500");
        var afterReset = SavedState();
        afterReset.TotalCost.Should().BeApproximately(costBeforeReset, 0.00001);
        afterReset.LastMeterM3.Should().Be(0.5);

        _ctx.ChangeStateFor(WaterMeter).FromState("0.500").ToState("1.000");
        SavedState().UsageCost.Should().BeApproximately(1.5 * 1.817, 0.0001);
    }

    [Fact]
    public void UnconfiguredFutureYear_FallsBackToLatestTariff_UsesLeapYearDays_AndWarnsOnce()
    {
        // 2028 is a leap year (366 days) and is not configured yet
        _ctx.SetCurrentTime(new DateTime(2028, 1, 1, 9, 0, 0, DateTimeKind.Utc));
        SetMeterState("300.000");
        using var _ = CreateApp();

        _ctx.ChangeStateFor(WaterMeter).FromState("300.000").ToState("301.000");
        _ctx.ChangeStateFor(WaterMeter).FromState("301.000").ToState("302.000");

        var saved = SavedState();
        saved.FixedFeeCost.Should().BeApproximately(58.53 / 366.0, 0.00001);
        saved.UsageCost.Should().BeApproximately(2.0 * 1.981, 0.0001);
        saved.LastWarnedFallbackYear.Should().Be(2028);

        var (_, attrs) = LastPublished();
        attrs.GetProperty("tarief_jaar").GetInt32().Should().Be(2027);
        attrs.GetProperty("tarief_fallback").GetBoolean().Should().BeTrue();
        attrs.GetProperty("vastrecht_per_dag").GetDouble().Should().BeApproximately(Math.Round(58.53 / 366.0, 4), 0.0001);
    }
}
