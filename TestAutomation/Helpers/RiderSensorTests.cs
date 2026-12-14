using System.Text.Json;
using Automation.Helpers;
using Xunit;

namespace TestAutomation.Helpers;

public class RiderSensorTests
{
    private static JsonElement Attributes(object value) => JsonSerializer.SerializeToElement(value);

    private static readonly object OnTheTrain = new
    {
        train = new { name = "IC 3148", direction = "Den Haag Centraal", delay_min = 2 },
        next = new { name = "Ede-Wageningen", arrival = "2026-10-27T16:08:00+01:00", delay_min = 2 },
        exit = new
        {
            station = "Veenendaal-De Klomp", arrival = "2026-10-27T16:30:00+01:00", track = "1", side = "right",
            expected_arrival = "2026-10-27T16:32:00+01:00", delay_min = 2, stops_left = 2, percent = 60
        }
    };

    [Fact]
    public void ARideInATrainOfTheRoutesIsRead()
    {
        var ride = RiderSensor.Read("on_train", Attributes(OnTheTrain));

        Assert.NotNull(ride);
        Assert.Equal("IC 3148", ride.Name);
        Assert.Equal("Veenendaal-De Klomp", ride.ExitStation);
        Assert.Equal("Ede-Wageningen", ride.Next?.Name);
        Assert.Equal(new DateTimeOffset(2026, 10, 27, 15, 32, 0, TimeSpan.Zero), ride.Arrival);
        Assert.Equal(2, ride.DelayMin);
        Assert.Equal(2, ride.StopsLeft);
        Assert.Equal(60, ride.Percent);
        Assert.Equal("right", ride.Side);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("boarding")]
    [InlineData("at_station")]
    [InlineData("unavailable")]
    [InlineData(null)]
    public void OnlyAPersonInATrainIsARide(string? state) =>
        Assert.Null(RiderSensor.Read(state, Attributes(OnTheTrain)));

    [Fact]
    public void AnUnknownExitShowsTheEndOfTheLine()
    {
        var ride = RiderSensor.Read("on_train", Attributes(new
        {
            train = new { name = "IC 3148", direction = "Den Haag Centraal", delay_min = 1 },
            next = new { name = "Ede-Wageningen", arrival = "2026-10-27T16:08:00+01:00", delay_min = 1 },
            last = new { name = "Den Haag Centraal", arrival = "2026-10-27T17:20:00+01:00", planned_arrival = "2026-10-27T17:19:00+01:00", delay_min = 1 },
            exit = (object?)null
        }));

        Assert.NotNull(ride);
        Assert.False(ride.ExitKnown);
        Assert.Equal("Den Haag Centraal", ride.ExitStation);
        Assert.Equal(1, ride.DelayMin);
    }

    [Fact]
    public void WithoutAnyStationThereIsNoRide() =>
        Assert.Null(RiderSensor.Read("on_train", Attributes(new { train = new { name = "IC 3148" }, exit = (object?)null })));

    [Fact]
    public void AnOlderIntegrationWithoutTheProgressStillGivesTheRide()
    {
        var ride = RiderSensor.Read("on_train", Attributes(new
        {
            train = new { name = "IC 3148", delay_min = 4 },
            exit = new { station = "Veenendaal-De Klomp", arrival = "2026-10-27T16:30:00+01:00" }
        }));

        Assert.NotNull(ride);
        Assert.Equal(4, ride.DelayMin);
        Assert.Null(ride.Percent);
        Assert.Null(ride.StopsLeft);
    }
}
