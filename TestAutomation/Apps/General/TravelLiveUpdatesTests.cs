using System.Text.Json;
using Automation.apps.General.Vehicles;
using Automation.Configuration;
using Automation.Enum;
using Automation.Interfaces;
using Automation.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class TravelLiveUpdatesTests
{
    private readonly AppTestContext _ctx = AppTestContext.NewWithScheduler();
    private readonly INotify _notify = Substitute.For<INotify>();
    private readonly IEntityManager _entities = Substitute.For<IEntityManager>();

    private void SetState(string entityId, string state, object? attributes = null) =>
        _ctx.HaContext.GetState(entityId).Returns(new EntityState
        {
            EntityId = entityId,
            State = state,
            AttributesJson = attributes == null ? null : JsonSerializer.SerializeToElement(attributes)
        });

    /// <summary>Carleen is in the IC to Veenendaal-De Klomp at 16:00 Dutch time, which gets there at 16:30; Vincent is home.</summary>
    private void Start(string vincentAway = "off", string status = "on_train")
    {
        _ctx.SetCurrentTime(new DateTime(2026, 10, 27, 15, 0, 0, DateTimeKind.Utc));
        _entities.EntityExists(Arg.Any<string>()).Returns(true);
        SetState("input_boolean.awayvincent", vincentAway);
        SetState("input_boolean.awaycarleen", "on");
        SetState("input_boolean.sleepingvincent", "off");
        SetState("input_boolean.sleepingcarleen", "off");
        SetState("person.carleen", "not_home", new { latitude = 51.9, longitude = 5.7 });
        SetState("zone.home", "0", new { latitude = 52.0281, longitude = 5.5277 });
        SetState("sensor.anwb_route_huis_de_klomp_reistijd", "12.3");
        SetState("sensor.ns_carleen_trein", status, new
        {
            train = new { name = "IC 3148", direction = "Den Haag Centraal", delay_min = 0 },
            next = new { name = "Ede-Wageningen", arrival = "2026-10-27T16:08:00+01:00", delay_min = 0 },
            exit = new
            {
                station = "Veenendaal-De Klomp", arrival = "2026-10-27T16:30:00+01:00", track = "1", side = "right",
                expected_arrival = "2026-10-27T16:30:00+01:00", delay_min = 0, stops_left = 2, percent = 40
            }
        });
        _ = new TravelLiveUpdates(_ctx.HaContext, Substitute.For<ILogger<TravelLiveUpdates>>(), _notify, _ctx.Scheduler,
            Options.Create(new AppConfig()), _entities);
    }

    [Fact]
    public void WhoSitsInTheTrainGetsTheRideOnTheirPhone()
    {
        Start();

        _notify.Received(1).NotifyLiveUpdate(PhoneOwner.Carleen,
            Arg.Is<LiveUpdate>(u => u.Title.Contains("IC 3148") && u.Message.Contains("deuren rechts") && u.ClickAction == "/dashboard-huis/reis-live"));
    }

    [Fact]
    public void TheOneAtHomeGetsTheTrainWithTheTimeToLeave()
    {
        Start();

        // 16:30 arrival, 13 minutes of driving (12.3 rounded up) and 5 minutes of margin: leave at 16:12
        _notify.Received(1).NotifyLiveUpdate(PhoneOwner.Vincent,
            Arg.Is<LiveUpdate>(u => u.Title.Contains("Carleen komt thuis") && u.Message.Contains("Vertrek om 16:12")));
    }

    [Fact]
    public void TheOneWhoIsNotHomeGetsNothing()
    {
        Start(vincentAway: "on");

        _notify.DidNotReceive().NotifyLiveUpdate(PhoneOwner.Vincent, Arg.Any<LiveUpdate>());
        _notify.Received(1).NotifyLiveUpdate(PhoneOwner.Carleen, Arg.Any<LiveUpdate>());
    }

    [Fact]
    public void NobodyIsToldWhenTheyAreNotInATrain()
    {
        Start(status: "none");

        _notify.DidNotReceive().NotifyLiveUpdate(Arg.Any<PhoneOwner>(), Arg.Any<LiveUpdate>());
    }

    [Fact]
    public void TheDashboardGetsTheRideInTheSensor()
    {
        Start();

        _entities.Received().SetState("sensor.reis_live_carleen", "trein", Arg.Any<object?>());
        _entities.Received().SetState("sensor.reis_live_vincent", "geen", Arg.Any<object?>());
    }
}
