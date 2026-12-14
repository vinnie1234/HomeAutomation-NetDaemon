using Automation.Helpers;
using Xunit;

namespace TestAutomation.Helpers;

public class TripPlausibilityTests
{
    // 14 December 2026 is winter time: 15:00 UTC is 16:00 Dutch time
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("2026-12-14 14:00|2026-12-14 18:00|Hockey", true)] // an appointment that is on and ends in two hours
    [InlineData("2026-12-14 14:00|2026-12-14 16:10|Hockey", false)] // ends in ten minutes: she may be on her way
    [InlineData("2026-12-14 14:00|2026-12-14 16:20|Hockey", true)] // ends in twenty minutes: still too early
    [InlineData("2026-12-14 17:00|2026-12-14 19:00|Etentje", false)] // not started yet
    [InlineData("2026-12-14 10:00|2026-12-14 12:00|Tandarts", false)] // over
    [InlineData("", false)]
    [InlineData("unknown", false)]
    public void AnAppointmentThatIsOnMeansTheyAreNotOnTheirWayHome(string appointment, bool expectedAway) =>
        Assert.Equal(expectedAway, TripPlausibility.IsExpectedAway(appointment, null, Now));

    [Theory]
    [InlineData("2026-12-14 17:30:00", true)] // at the office until half past five
    [InlineData("2026-12-14 16:20:00", true)]
    [InlineData("2026-12-14 16:10:00", false)] // within the margin
    [InlineData("2026-12-14 12:00:00", false)] // already over
    [InlineData("2026-12-15 17:30:00", false)] // the next office day: today is free
    [InlineData("unknown", false)]
    public void TheOfficeUntilTheTimeToLeaveMeansTheyAreNotOnTheirWayHome(string officeLeave, bool expectedAway) =>
        Assert.Equal(expectedAway, TripPlausibility.IsExpectedAway(null, officeLeave, Now));
}
