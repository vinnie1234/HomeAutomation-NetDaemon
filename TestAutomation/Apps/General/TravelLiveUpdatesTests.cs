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
    private void Start(string vincentAway = "off", string status = "on_train", string? workZonePersons = null, bool confirmed = true)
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
        SetState("zone.werk_carleen", "1", new { persons = workZonePersons is null ? Array.Empty<string>() : new[] { workZonePersons } });
        SetState("input_datetime.kantoor_vertrek_carleen", "2026-10-27 20:00:00");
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
        // A ride is shown once it has been there for a minute
        if (confirmed) _ctx.AdvanceTimeBy(TimeSpan.FromSeconds(65).Ticks);
    }

    [Fact]
    public void AnAppearingRideIsNotShownBeforeItHasLastedAMinute()
    {
        Start(confirmed: false);

        _notify.DidNotReceive().NotifyLiveUpdate(Arg.Any<PhoneOwner>(), Arg.Any<LiveUpdate>());
        _entities.DidNotReceive().SetState("sensor.reis_live_carleen", "trein", Arg.Any<object?>());
    }

    [Fact]
    public void ARideThatIsGoneForAMomentStaysOnTheDashboardAndOnThePhoneAlike()
    {
        Start();
        _entities.ClearReceivedCalls();
        SetState("sensor.ns_carleen_trein", "at_station");
        _ctx.AdvanceTimeBy(TimeSpan.FromSeconds(35).Ticks);

        _notify.DidNotReceive().ClearLiveUpdate(Arg.Any<PhoneOwner>(), Arg.Any<string>());
        _entities.DidNotReceive().SetState("sensor.reis_live_carleen", "geen", Arg.Any<object?>());

        _ctx.AdvanceTimeBy(TimeSpan.FromMinutes(3).Ticks);

        _notify.Received().ClearLiveUpdate(PhoneOwner.Carleen, Arg.Any<string>());
        _entities.Received().SetState("sensor.reis_live_carleen", "geen", Arg.Any<object?>());
    }

    [Fact]
    public void AtWorkUntilTheTimeToGoNobodyIsOnTheWay()
    {
        Start(status: "boarding", workZonePersons: "person.carleen");
        SetState("sensor.ns_carleen_trein", "on_train", new
        {
            train = new { name = "IC 3148", direction = "Ede-Wageningen", delay_min = 0 },
            exit = new { station = "Ede-Wageningen", arrival = "2026-10-27T16:30:00+01:00", track = "1", side = "right", expected_arrival = "2026-10-27T16:30:00+01:00", delay_min = 0, stops_left = 2, percent = 0 }
        });
        _ctx.AdvanceTimeBy(TimeSpan.FromMinutes(3).Ticks);

        _notify.DidNotReceive().NotifyLiveUpdate(Arg.Any<PhoneOwner>(), Arg.Any<LiveUpdate>());
        _notify.DidNotReceive().RequestLocationUpdate(Arg.Any<PhoneOwner>());
        _entities.DidNotReceive().SetState("sensor.reis_live_carleen", "trein", Arg.Any<object?>());
    }

    [Fact]
    public void AtWorkAfterTheTimeToGoARideIsOneToHome()
    {
        Start(workZonePersons: "person.carleen");
        SetState("input_datetime.kantoor_vertrek_carleen", "2026-10-27 16:10:00");
        _ctx.AdvanceTimeBy(TimeSpan.FromMinutes(3).Ticks);

        _notify.Received().NotifyLiveUpdate(PhoneOwner.Carleen, Arg.Any<LiveUpdate>());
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

    // ---- by car

    private string _carState = "not_home";

    private static readonly (double Lat, double Lng) HomePlace = (52.0281, 5.5277);

    /// <summary>Carleen drives from Nijmegen towards home: at 16:00 she is 31 km away, a minute later 30 km (60 km/h), and so on.</summary>
    private void StartCar(string engine = "on", string carState = "not_home", string appointment = "", string officeLeave = "", string carleenAway = "on")
    {
        _ctx.SetCurrentTime(new DateTime(2026, 12, 14, 15, 0, 0, DateTimeKind.Utc));
        _entities.EntityExists(Arg.Any<string>()).Returns(true);
        SetState("input_boolean.awayvincent", "off");
        SetState("input_boolean.awaycarleen", carleenAway);
        SetState("input_boolean.sleepingvincent", "off");
        SetState("input_boolean.sleepingcarleen", "off");
        SetState("zone.home", "0", new { latitude = HomePlace.Lat, longitude = HomePlace.Lng });
        SetState("sensor.ns_carleen_trein", "none");
        SetState("binary_sensor.buiten_peugeot_2008_motor", engine);
        _carState = carState;
        SetState("input_text.afspraak_carleen", appointment);
        SetState("input_datetime.kantoor_vertrek_carleen", officeLeave);
        SetState("sensor.anwb_route_carleen_vincent_carleen_afstand", "43.8");
        SetState("sensor.anwb_route_carleen_vincent_carleen_reistijd", "42.7");
        Drive(0);
        _ = new TravelLiveUpdates(_ctx.HaContext, _log, _notify, _ctx.Scheduler,
            Options.Create(new AppConfig()), _entities);
    }

    private readonly ILogger<TravelLiveUpdates> _log = Substitute.For<ILogger<TravelLiveUpdates>>();

    /// <summary>Puts Carleen on the line between Nijmegen and home, this many kilometers from Nijmegen (about 31.5 km in all).</summary>
    private void Drive(double km)
    {
        var share = km / 31.5;
        var place = new
        {
            latitude = 51.8343 + (HomePlace.Lat - 51.8343) * share,
            longitude = 5.8655 + (HomePlace.Lng - 5.8655) * share
        };
        SetState("person.carleen", "not_home", place);
        // The car drives along with her
        if (_carState != "home") SetState("device_tracker.buiten_peugeot_2008_voertuig", _carState, place);
    }

    /// <summary>The place changes, and the app looks at it at its next round (every half minute).</summary>
    private void DriveOn(double km, TimeSpan time)
    {
        Drive(km);
        _ctx.AdvanceTimeBy(time.Ticks);
        _ctx.HaContextMock.ProcessPendingOperations();
    }

    private void DriveForAWhile(int minutes)
    {
        for (var minute = 1; minute <= minutes; minute++) DriveOn(minute, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void ACarThatDrivesHomeShowsTheDistanceAndTimeOfNowAndNotOfTheRouteFromTheOffice()
    {
        StartCar();

        DriveForAWhile(3);

        _notify.Received().NotifyLiveUpdate(PhoneOwner.Vincent,
            Arg.Is<LiveUpdate>(u => u.Title.Contains("Carleen komt naar huis") && u.Message.Contains("Nog ongeveer 3") && !u.Message.Contains("Nog ongeveer 44")));
    }

    [Fact]
    public void WithoutARunningCarNobodyIsComingHome()
    {
        StartCar(engine: "off");

        DriveForAWhile(5);

        _notify.DidNotReceive().NotifyLiveUpdate(PhoneOwner.Vincent, Arg.Any<LiveUpdate>());
    }

    [Fact]
    public void WithTheCarAtHomeNobodyIsComingHome()
    {
        StartCar(carState: "home");

        DriveForAWhile(5);

        _notify.DidNotReceive().NotifyLiveUpdate(PhoneOwner.Vincent, Arg.Any<LiveUpdate>());
    }

    [Fact]
    public void AnAppointmentThatIsNotOverMeansNobodyIsComingHome()
    {
        StartCar(appointment: "2026-12-14 14:00|2026-12-14 18:00|Hockey");

        DriveForAWhile(5);

        _notify.DidNotReceive().NotifyLiveUpdate(PhoneOwner.Vincent, Arg.Any<LiveUpdate>());
    }

    [Fact]
    public void TheOfficeUntilTheTimeToLeaveMeansNobodyIsComingHome()
    {
        StartCar(officeLeave: "2026-12-14 17:30:00");

        DriveForAWhile(5);

        _notify.DidNotReceive().NotifyLiveUpdate(PhoneOwner.Vincent, Arg.Any<LiveUpdate>());
    }

    [Fact]
    public void WhenTheCarStopsTheTripIsOverAndTheNotificationGoes()
    {
        StartCar();
        DriveForAWhile(4);
        _notify.Received().NotifyLiveUpdate(PhoneOwner.Vincent, Arg.Any<LiveUpdate>());

        // She parks: the place does not change any more
        for (var minute = 0; minute < 16; minute++) DriveOn(4, TimeSpan.FromMinutes(1));

        _notify.Received().ClearLiveUpdate(PhoneOwner.Vincent, "reis-carleen");
    }

    [Fact]
    public void WhoDrivesHomeIsAskedForTheLocationNowAndThenButNotWhenNobodyTravels()
    {
        StartCar();
        DriveForAWhile(5);

        _notify.Received().RequestLocationUpdate(PhoneOwner.Carleen);
        Assert.InRange(_notify.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(INotify.RequestLocationUpdate)), 1, 4);
    }

    [Fact]
    public void ATrainThatIsNotOneOfTheirRoutesStillShowsOnTheirOwnPhone()
    {
        _ctx.SetCurrentTime(new DateTime(2026, 10, 27, 15, 0, 0, DateTimeKind.Utc));
        _entities.EntityExists(Arg.Any<string>()).Returns(true);
        SetState("input_boolean.awayvincent", "off");
        SetState("input_boolean.awaycarleen", "on");
        SetState("person.carleen", "not_home", new { latitude = 51.9, longitude = 5.7 });
        SetState("sensor.ns_carleen_trein", "on_train", new
        {
            train = new { name = "IC 3148", direction = "Den Haag Centraal", delay_min = 0 },
            last = new { name = "Den Haag Centraal", arrival = "2026-10-27T17:20:00+01:00", delay_min = 0 }
        });
        _ = new TravelLiveUpdates(_ctx.HaContext, Substitute.For<ILogger<TravelLiveUpdates>>(), _notify, _ctx.Scheduler,
            Options.Create(new AppConfig()), _entities);
        _ctx.AdvanceTimeBy(TimeSpan.FromSeconds(65).Ticks);

        _notify.Received(1).NotifyLiveUpdate(PhoneOwner.Carleen, Arg.Is<LiveUpdate>(u => u.Message.Contains("Eindstation: Den Haag Centraal")));
        _notify.DidNotReceive().NotifyLiveUpdate(PhoneOwner.Vincent, Arg.Any<LiveUpdate>());
    }
}
