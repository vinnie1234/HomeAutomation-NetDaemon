using System.Text.Json;
using Automation.Helpers;
using Automation.Models.Traffic;
using FluentAssertions;
using Xunit;

namespace TestAutomation.Helpers;

public class AppointmentRoutePlannerTests
{
    private static JsonElement Event(string summary, string start, string end, string? location = null) =>
        JsonSerializer.SerializeToElement(new { summary, start, end, location });

    [Fact]
    public void ParseAppointments_DetectsCarAddress_AndIgnoresWorkOrOnlineEvents()
    {
        var events = new[]
        {
            Event("V: werk", "2026-12-21T09:00:00+01:00", "2026-12-21T17:00:00+01:00", "Kantoor Utrecht"),
            Event("C: Tandarts", "2026-12-21T14:00:00+01:00", "2026-12-21T15:00:00+01:00", "Teams"),
            Event("V: Fysio", "2026-12-21T16:00:00+01:00", "2026-12-21T17:00:00+01:00", "Hoofdstraat 10, Veenendaal"),
            Event("Etentje", "2026-12-21T19:00:00+01:00", "2026-12-21T21:00:00+01:00", "Domplein 1, Utrecht"),
            Event("Verjaardag", "2026-12-21", "2026-12-22", "ergens")
        };

        var plans = AppointmentRoutePlanner.ParseAppointments(events);

        plans.Should().HaveCount(2);
        plans[0].OwnerKey.Should().Be("vincent");
        plans[0].Transport.Should().Be(AppointmentTransport.Car);
        plans[0].OutboundRouteName.Should().Be("Thuis -> Fysio");
        plans[0].ReturnRouteName.Should().Be("Fysio -> Thuis");
        plans[1].OwnerKey.Should().Be("samen");
        plans[1].Transport.Should().Be(AppointmentTransport.Car);
        plans[1].OutboundRouteName.Should().Be("Thuis -> Etentje");
    }

    [Theory]
    [InlineData("V: Concert", "Ziggo Dome", "Ziggo Dome, Amsterdam")]
    [InlineData("AFAS Live show", "", "AFAS Live, Amsterdam")]
    [InlineData("Vitesse", "Geldredome Arnhem", "GelreDome, Arnhem")]
    [InlineData("Ajax", "Johan Cruijff Arena", "Johan Cruijff ArenA, Amsterdam")]
    [InlineData("Feyenoord", "De Kuip Rotterdam", "Stadion Feijenoord, Rotterdam")]
    public void ParseAppointments_DetectsAllFiveTrainVenues(string summary, string location, string expectedQuery)
    {
        var plans = AppointmentRoutePlanner.ParseAppointments([
            Event(summary, "2026-12-21T20:00:00+01:00", "2026-12-21T23:00:00+01:00", location)
        ]);

        var plan = plans.Should().ContainSingle().Subject;
        plan.Transport.Should().Be(AppointmentTransport.Train);
        plan.VenueQuery.Should().Be(expectedQuery);
    }

    [Fact]
    public void EvaluateAlert_ShowsOneHourBeforeCalculatedDeparture_With10MinMargin()
    {
        var start = new DateTimeOffset(2026, 12, 21, 20, 0, 0, TimeSpan.FromHours(1));
        var end = start.AddHours(3);
        var plan = AppointmentRoutePlanner.ParseAppointments([
            Event("V: Diner", start.ToString("o"), end.ToString("o"), "Utrecht")
        ]).Single();
        // 40 min drive + 10 min margin => leave at 19:10; alert starts at 18:10
        var estimate = new AppointmentTravelEstimate(40, 5, null, null, "sensor.anwb_route_diner_route");

        var tooEarly = AppointmentRoutePlanner.EvaluateAlert(plan, estimate, start.AddMinutes(-111), alreadyShown: false, isOnTheWay: false);
        tooEarly.ShouldShow.Should().BeFalse();

        var onTime = AppointmentRoutePlanner.EvaluateAlert(plan, estimate, start.AddMinutes(-110), alreadyShown: false, isOnTheWay: false);
        onTime.ShouldShow.Should().BeTrue();
        onTime.Title.Should().Be("Vertrek om 19:10 · Diner");
        onTime.Label.Should().Contain("Afspraak om 20:00 (10 min marge)").And.Contain("40 min (+5 min)");
    }

    [Fact]
    public void EvaluateAlert_StaysVisibleOnceShown_EvenWhenTrafficClears_UntilOnTheWayOrEnded()
    {
        var start = new DateTimeOffset(2026, 12, 21, 20, 0, 0, TimeSpan.FromHours(1));
        var end = start.AddHours(3);
        var plan = AppointmentRoutePlanner.ParseAppointments([
            Event("V: Diner", start.ToString("o"), end.ToString("o"), "Utrecht")
        ]).Single();

        // Traffic jam cleared: drive is now 25 min => departure moves to 19:25 (alert window 18:25)
        // At 18:15 (already shown from earlier jam), it MUST stay visible!
        var cleared = new AppointmentTravelEstimate(25, 0, null, null, "sensor.anwb_route_diner_route");
        var latched = AppointmentRoutePlanner.EvaluateAlert(plan, cleared, new DateTimeOffset(2026, 12, 21, 18, 15, 0, TimeSpan.FromHours(1)), alreadyShown: true, isOnTheWay: false);
        latched.ShouldShow.Should().BeTrue();
        latched.Title.Should().Be("Vertrek om 19:25 · Diner");

        // Once on the way: clears
        var leaving = AppointmentRoutePlanner.EvaluateAlert(plan, cleared, new DateTimeOffset(2026, 12, 21, 19, 25, 0, TimeSpan.FromHours(1)), alreadyShown: true, isOnTheWay: true);
        leaving.ShouldShow.Should().BeFalse();
        leaving.ClearLatch.Should().BeTrue();

        // Once appointment ended: clears
        var ended = AppointmentRoutePlanner.EvaluateAlert(plan, cleared, end, alreadyShown: true, isOnTheWay: false);
        ended.ShouldShow.Should().BeFalse();
        ended.ClearLatch.Should().BeTrue();
    }

    [Fact]
    public void ParsePdokPoint_ParsesWktLonLat()
    {
        var point = AppointmentRoutePlanner.ParsePdokPoint("POINT(5.1234 52.5678)");
        point.Should().Be((52.5678, 5.1234));
    }
}
