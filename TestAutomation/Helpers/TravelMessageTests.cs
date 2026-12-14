using Automation.Helpers;
using Automation.Models;
using Automation.Models.Travel;
using Xunit;

namespace TestAutomation.Helpers;

public class TravelMessageTests
{
    // 27 October 2026 is winter time: the Dutch clock is one hour ahead of UTC
    private static readonly DateTimeOffset Now = new(2026, 10, 27, 15, 0, 0, TimeSpan.Zero);

    private static TrainRide Ride(int delay = 0, int? stopsLeft = 3, DateTimeOffset? arrival = null, string? side = "right") =>
        new("IC 3148", "Den Haag Centraal", new RideStop("Ede-Wageningen", Now.AddMinutes(8), 0), "Veenendaal-De Klomp",
            Now.AddMinutes(30), arrival ?? Now.AddMinutes(30 + delay), delay, "1", side, stopsLeft, 45);

    [Fact]
    public void TheTravelerSeesTheNextStopWhereToGetOffTheSideOfTheDoorsAndTheCountdown()
    {
        var update = TravelMessage.ForTraveler("carleen", Ride(), Now);

        Assert.Equal("reis-carleen", update.Tag);
        Assert.Equal("🚆 IC 3148 richting Den Haag Centraal", update.Title);
        Assert.Contains("Volgende halte: Ede-Wageningen 16:08", update.Message);
        Assert.Contains("Uitstappen: Veenendaal-De Klomp 16:30, spoor 1, deuren rechts", update.Message);
        Assert.Contains("Nog 3 haltes", update.Message);
        Assert.Contains("Op tijd", update.Message);
        Assert.Equal(45, update.Percent);
        Assert.Equal(Now.AddMinutes(30), update.CountdownTo);
        Assert.Equal("16:30", update.ShortText);
        Assert.Equal(LiveColors.Blue, update.Color);
        Assert.Equal(TravelMessage.LivePage, update.ClickAction);
    }

    [Fact]
    public void ADelayShowsInOrangeWithTheDelayedArrival()
    {
        var update = TravelMessage.ForTraveler("carleen", Ride(delay: 6), Now);

        Assert.Contains("Veenendaal-De Klomp 16:36 (+6)", update.Message);
        Assert.Contains("6 min vertraging", update.Message);
        Assert.Equal(LiveColors.Orange, update.Color);
    }

    [Fact]
    public void TheLastStopBeforeTheExitIsAWarningInGreen()
    {
        var update = TravelMessage.ForTraveler("carleen", Ride(stopsLeft: 1), Now);

        Assert.Contains("De volgende halte is om uit te stappen", update.Message);
        Assert.Equal(LiveColors.Green, update.Color);
    }

    [Fact]
    public void WithoutSideOrTrackOnlyTheStationAndTimeShow()
    {
        var ride = Ride(side: null) with { Track = null };

        var update = TravelMessage.ForTraveler("carleen", ride, Now);

        Assert.Contains("Uitstappen: Veenendaal-De Klomp 16:30\n", update.Message + "\n");
        Assert.DoesNotContain("spoor", update.Message);
        Assert.DoesNotContain("deuren", update.Message);
    }

    [Fact]
    public void ThePickUpCountsDownToTheTimeToLeaveWhichIsTheArrivalMinusTheDriveAndFiveMinutes()
    {
        var ride = Ride();
        var pickUp = PickUp.For(ride.Arrival!.Value, 13);

        var update = TravelMessage.ForPickUp("carleen", "Carleen", ride, pickUp, Now);

        Assert.Equal(Now.AddMinutes(30 - 13 - 5), pickUp.LeaveAt);
        Assert.Equal("🚆 Carleen komt thuis met de trein", update.Title);
        Assert.Contains("Aankomst Veenendaal-De Klomp: 16:30", update.Message);
        Assert.Contains("Vertrek om 16:12 (13 min rijden, 5 min marge)", update.Message);
        Assert.Equal(pickUp.LeaveAt, update.CountdownTo);
        Assert.Equal("16:12", update.ShortText);
        Assert.Equal(LiveColors.Blue, update.Color);
    }

    [Fact]
    public void WhenItIsTimeToLeaveThePickUpSaysSoInOrange()
    {
        var ride = Ride(arrival: Now.AddMinutes(18));
        var pickUp = PickUp.For(ride.Arrival!.Value, 13);

        var update = TravelMessage.ForPickUp("carleen", "Carleen", ride, pickUp, Now);

        Assert.Contains("Nu vertrekken!", update.Message);
        Assert.Equal(LiveColors.Orange, update.Color);
        Assert.Equal(ride.Arrival, update.CountdownTo);
    }

    [Fact]
    public void ADelayMovesTheTimeToLeave()
    {
        var onTime = PickUp.For(Ride().Arrival!.Value, 13);
        var late = PickUp.For(Ride(delay: 6).Arrival!.Value, 13);

        Assert.Equal(TimeSpan.FromMinutes(6), late.LeaveAt - onTime.LeaveAt);
    }

    [Fact]
    public void WithoutADriveTimeThePickUpOnlyShowsTheTrain()
    {
        var update = TravelMessage.ForPickUp("carleen", "Carleen", Ride(), null, Now);

        Assert.DoesNotContain("Vertrek", update.Message);
        Assert.Contains("Aankomst", update.Message);
        Assert.Equal("16:30", update.ShortText);
    }

    [Theory]
    [InlineData(23, LiveColors.Blue)]
    [InlineData(2, LiveColors.Green)]
    public void TheCarShowsHowFarAndWhenTheyAreHome(double km, string color)
    {
        var ride = new CarRide(km, Now.AddMinutes(31), 40);

        var update = TravelMessage.ForCar("carleen", "Carleen", ride, Now);

        Assert.Equal("🚗 Carleen komt naar huis", update.Title);
        Assert.Contains($"Nog ongeveer {km:0} km", update.Message);
        Assert.Contains("Thuis ongeveer om 16:31 (over 31 min)", update.Message);
        Assert.Equal("mdi:car", update.Icon);
        Assert.Equal(color, update.Color);
        Assert.Equal(40, update.Percent);
    }

    [Fact]
    public void ATrainThatIsNotOneOfTheirRoutesShowsOnlyTheEndOfTheLine()
    {
        var update = TravelMessage.ForTraveler("carleen", Ride() with { ExitKnown = false }, Now);

        Assert.Contains("Eindstation: Veenendaal-De Klomp 16:30", update.Message);
        Assert.DoesNotContain("Uitstappen", update.Message);
    }

    [Fact]
    public void TheCountdownOfTheCarDoesNotJumpAroundWithTheSeconds()
    {
        var update = TravelMessage.ForCar("carleen", "Carleen", new CarRide(23, Now.AddMinutes(31).AddSeconds(42), 40), Now);

        Assert.Equal(0, update.CountdownTo!.Value.Second);
    }
}
