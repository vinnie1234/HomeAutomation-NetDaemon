using Automation.Helpers;
using Xunit;

namespace TestAutomation.Helpers;

public class CarApproachTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 27, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ComingCloserAtCarSpeedIsACar()
    {
        var approach = new CarApproach();
        approach.Add(Start, 20_000);
        approach.Add(Start.AddMinutes(1), 19_000); // 1 km in a minute: 60 km/h

        Assert.Equal(60, approach.ClosingKmh(Start.AddMinutes(1))!.Value, 1);
        Assert.True(CarApproach.IsCarSpeed(approach.ClosingKmh(Start.AddMinutes(1))));
    }

    [Fact]
    public void AWalkOrABikeIsNotACar()
    {
        var approach = new CarApproach();
        approach.Add(Start, 20_000);
        approach.Add(Start.AddMinutes(1), 19_800); // 12 km/h

        Assert.False(CarApproach.IsCarSpeed(approach.ClosingKmh(Start.AddMinutes(1))));
    }

    [Fact]
    public void GoingAwayIsNotComingHome()
    {
        var approach = new CarApproach();
        approach.Add(Start, 5_000);
        approach.Add(Start.AddMinutes(1), 6_000);

        Assert.True(approach.ClosingKmh(Start.AddMinutes(1)) < 0);
        Assert.False(CarApproach.IsCarSpeed(approach.ClosingKmh(Start.AddMinutes(1))));
    }

    [Fact]
    public void AJumpOfTheLocationIsNotACar()
    {
        var approach = new CarApproach();
        approach.Add(Start, 40_000);
        approach.Add(Start.AddSeconds(50), 5_000);

        Assert.False(CarApproach.IsCarSpeed(approach.ClosingKmh(Start.AddSeconds(50))));
    }

    [Fact]
    public void TooLittleTimeBetweenTheMeasurementsGivesNoSpeed()
    {
        var approach = new CarApproach();
        approach.Add(Start, 20_000);
        approach.Add(Start.AddSeconds(10), 19_800);

        Assert.Null(approach.ClosingKmh(Start.AddSeconds(10)));
    }

    [Fact]
    public void TheProgressIsTheShareOfTheFarthestDistanceThatIsDone()
    {
        var approach = new CarApproach();
        approach.Add(Start, 40_000);
        approach.Add(Start.AddMinutes(10), 10_000);

        Assert.Equal(75, approach.PercentOf(10_000));
    }

    [Fact]
    public void TheEstimateFollowsTheRoadAtAnAverageSpeed()
    {
        var approach = new CarApproach();
        approach.Add(Start, 30_000);

        var ride = approach.Estimate(Start, 30_000);

        Assert.True(ride.Estimated);
        Assert.Equal(39, ride.RemainingKm, 1); // 30 km as the crow flies, 30% longer by road
        Assert.Equal(Start.AddMinutes(39), ride.Arrival);
    }

    [Fact]
    public void TheDistanceBetweenTwoPointsIsInMeters() =>
        Assert.InRange(CarApproach.DistanceM(51.8343, 5.8655, 52.0281, 5.5277), 31_200, 32_000);
}
