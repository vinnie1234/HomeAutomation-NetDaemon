using Automation.Helpers;
using Automation.Models.Messages;
using FluentAssertions;
using Xunit;

namespace TestAutomation.Helpers;

public class DashboardMessagePlannerTests
{
    private static readonly DateTimeOffset SampleNow = new(2026, 12, 21, 14, 30, 0, TimeSpan.FromHours(1));

    [Theory]
    [InlineData(null, DashboardMessageRecipients.General)]
    [InlineData("", DashboardMessageRecipients.General)]
    [InlineData("algemeen", DashboardMessageRecipients.General)]
    [InlineData("iedereen", DashboardMessageRecipients.General)]
    [InlineData("vincent", DashboardMessageRecipients.Vincent)]
    [InlineData("Vincent", DashboardMessageRecipients.Vincent)]
    [InlineData("carleen", DashboardMessageRecipients.Carleen)]
    public void NormalizeRecipient_MapsExpectedValues(string? raw, string expected)
    {
        DashboardMessagePlanner.NormalizeRecipient(raw).Should().Be(expected);
    }

    [Theory]
    [InlineData(null, "Hele huis", "media_player.hele_huis")]
    [InlineData("", "Hele huis", "media_player.hele_huis")]
    [InlineData("hele_huis", "Hele huis", "media_player.hele_huis")]
    [InlineData("woonkamer", "Woonkamer", "media_player.woonkamer")]
    [InlineData("Keuken", "Keuken", "media_player.keuken_speaker_cast")]
    [InlineData("badkamer", "Badkamer", "media_player.badkamer_speaker_cast")]
    [InlineData("gang", "Gang", "media_player.friends_speakers")]
    [InlineData("slaapkamer", "Slaapkamer", "media_player.hub_vincent")]
    public void ResolveRoom_DefaultsToWholeHouseAndMapsRooms(string? raw, string expectedName, string expectedEntity)
    {
        var room = DashboardMessagePlanner.ResolveRoom(raw);

        room.Name.Should().Be(expectedName);
        room.EntityId.Should().Be(expectedEntity);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Tot middernacht")]
    [InlineData("middernacht")]
    public void ComputeExpiresAt_WithoutDuration_ExpiresAtUpcomingMidnight(string? duration)
    {
        var expires = DashboardMessagePlanner.ComputeExpiresAt(duration, SampleNow);

        expires.Year.Should().Be(2026);
        expires.Month.Should().Be(12);
        expires.Day.Should().Be(22);
        expires.Hour.Should().Be(0);
        expires.Minute.Should().Be(0);
    }

    [Fact]
    public void ComputeExpiresAt_WithRelativeDurations_AddsExpectedSpan()
    {
        DashboardMessagePlanner.ComputeExpiresAt("30 minuten", SampleNow).Should().Be(SampleNow.AddMinutes(30));
        DashboardMessagePlanner.ComputeExpiresAt("2 uur", SampleNow).Should().Be(SampleNow.AddHours(2));
        DashboardMessagePlanner.ComputeExpiresAt("2 dagen", SampleNow).Should().Be(SampleNow.AddDays(2));
        DashboardMessagePlanner.ComputeExpiresAt("1 week", SampleNow).Should().Be(SampleNow.AddDays(7));
    }

    [Fact]
    public void ComputeExpiresAt_WithClockTimeLaterToday_UsesSameDay()
    {
        var expires = DashboardMessagePlanner.ComputeExpiresAt("tot 19:45", SampleNow);

        expires.Date.Should().Be(SampleNow.Date);
        expires.Hour.Should().Be(19);
        expires.Minute.Should().Be(45);
    }

    [Fact]
    public void ResolveUserName_MapsKnownUserIdsAndFallsBackCleanly()
    {
        DashboardMessagePlanner.ResolveUserName(DashboardMessagePlanner.VincentUserId).Should().Be("Vincent");
        DashboardMessagePlanner.ResolveUserName(DashboardMessagePlanner.CarleenUserId).Should().Be("Carleen");
        DashboardMessagePlanner.ResolveUserName(null, "Carleen").Should().Be("Carleen");
        DashboardMessagePlanner.ResolveUserName(null, "unknown").Should().Be("Onbekend");
    }

    [Fact]
    public void BuildSpokenText_PrefixesSenderUnlessAlreadyPresent()
    {
        DashboardMessagePlanner.BuildSpokenText("Vincent", "Eten is klaar").Should().Be("Vincent zegt: Eten is klaar");
        DashboardMessagePlanner.BuildSpokenText("Vincent", "Vincent: Eten is klaar").Should().Be("Vincent: Eten is klaar");
        DashboardMessagePlanner.BuildSpokenText("Onbekend", "Eten is klaar").Should().Be("Eten is klaar");
    }
}
