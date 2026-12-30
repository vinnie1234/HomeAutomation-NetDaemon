using System.Text.Json;
using Automation.apps.General.Work;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Integrations;
using Automation.Models.Traffic;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class AppointmentRoutesTests
{
    private readonly AppTestContext _ctx = AppTestContext.NewWithScheduler();
    private readonly IDataRepository _storage = Substitute.For<IDataRepository>();
    private readonly IEntityManager _entityManager = Substitute.For<IEntityManager>();
    private readonly IAppointmentRouteClient _client = Substitute.For<IAppointmentRouteClient>();
    private readonly List<Entity> _entities = [];
    private readonly Dictionary<string, (string State, object? Attrs)> _sensorOutputs = [];

    public AppointmentRoutesTests()
    {
        _entityManager.EntityExists(Arg.Any<string>()).Returns(true);
        _entityManager.When(x => x.SetState(Arg.Any<string>(), Arg.Any<object>(), Arg.Any<object?>()))
            .Do(call => _sensorOutputs[call.ArgAt<string>(0)] = (call.ArgAt<object>(1).ToString()!, call.ArgAt<object?>(2)));

        _ctx.HaContext.GetAllEntities().Returns(_entities);
        _client.ListAnwbRoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<AnwbSavedRoute>>([]));
        _client.List9292RoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TransitSavedRoute>>([]));

        SetState("zone.home", "zoning", new { latitude = 52.028, longitude = 5.528 });
        SetState("input_boolean.awayvincent", "off");
        SetState("input_boolean.awaycarleen", "off");
        SetState("input_boolean.away", "off");
        SetState("person.vincent_maarschalkerweerd", "home");
        SetState("person.carleen", "home");
    }

    private void SetState(string entityId, string state, object? attrs = null)
    {
        var entityState = new EntityState
        {
            EntityId = entityId,
            State = state,
            AttributesJson = attrs is null ? null : JsonSerializer.SerializeToElement(attrs)
        };
        _ctx.HaContext.GetState(entityId).Returns(entityState);
        if (_entities.All(e => e.EntityId != entityId))
            _entities.Add(new Entity(_ctx.HaContext, entityId));
    }

    private void Events(params (string Summary, string Start, string End, string? Location)[] events) =>
        _ctx.HaContext.CallServiceWithResponseAsync(
                "calendar", "get_events",
                Arg.Is<ServiceTarget?>(t => t != null && t.EntityIds!.Single() == AppointmentRoutes.SharedCalendar),
                Arg.Any<object?>())
            .Returns(Task.FromResult<JsonElement?>(JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                [AppointmentRoutes.SharedCalendar] = new { events = events.Select(e => new { summary = e.Summary, start = e.Start, end = e.End, location = e.Location }) }
            })));

    private AppointmentRoutes StartAt(int hour, int minute)
    {
        // Monday 21 Dec 2026 (UTC+1)
        _ctx.SetCurrentTime(new DateTime(2026, 12, 21, hour - 1, minute, 0, DateTimeKind.Utc));
        return new AppointmentRoutes(
            _ctx.HaContext,
            Substitute.For<ILogger<AppointmentRoutes>>(),
            _ctx.Notify,
            _ctx.Scheduler,
            Options.Create(new AppConfig()),
            _storage,
            _entityManager,
            _client);
    }

    [Fact]
    public async Task CarAppointmentWithAddress_CreatesOutboundAndReturnAnwbRoutes_AndShowsAlertOneHourBeforeDeparture()
    {
        // Appointment at 18:00, drive 30 min, margin 10 min => leave at 17:20 => alert from 16:20
        Events(("V: Tandarts", "2026-12-21T18:00:00+01:00", "2026-12-21T19:00:00+01:00", "Stationsplein 1, Utrecht"));
        _client.GeocodeAddressAsync("Stationsplein 1, Utrecht", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<(double Lat, double Lon)?>((52.089, 5.110)));

        var app = StartAt(16, 00);
        await app.SyncCalendarAndRoutesAsync();

        await _client.Received(1).SaveAnwbRouteAsync(
            Arg.Is<AnwbRouteInput>(r => r.Name == "Thuis -> Tandarts" && r.Person == "person.vincent_maarschalkerweerd"),
            Arg.Any<CancellationToken>());
        await _client.Received(1).SaveAnwbRouteAsync(
            Arg.Is<AnwbRouteInput>(r => r.Name == "Tandarts -> Thuis" && r.Person == "person.vincent_maarschalkerweerd"),
            Arg.Any<CancellationToken>());

        // Route sensors load in HA
        var savedOutId = AppointmentRoutePlanner.ParseAppointments([
            JsonSerializer.SerializeToElement(new { summary = "V: Tandarts", start = "2026-12-21T18:00:00+01:00", end = "2026-12-21T19:00:00+01:00", location = "Stationsplein 1, Utrecht" })
        ]).Single().OutboundRouteId;

        SetState("sensor.anwb_route_thuis_tandarts_route", "A12", new { route_id = savedOutId });
        SetState("sensor.anwb_route_thuis_tandarts_reistijd", "30", new { route_id = savedOutId });
        SetState("sensor.anwb_route_thuis_tandarts_vertraging", "0", new { route_id = savedOutId });

        // At 16:00: more than 1 hour before 17:20 -> no alert yet
        app.RefreshAlerts();
        _sensorOutputs["sensor.afspraak_vertrek_vincent"].State.Should().Be("geen");

        // At 16:25: within 1 hour of 17:20 -> alert shows "Vertrek om 17:20 · Tandarts"
        _ctx.SetCurrentTime(new DateTime(2026, 12, 21, 15, 25, 0, DateTimeKind.Utc));
        app.RefreshAlerts();
        _sensorOutputs["sensor.afspraak_vertrek_vincent"].State.Should().Be("melding");
        JsonSerializer.Serialize(_sensorOutputs["sensor.afspraak_vertrek_vincent"].Attrs).Should().Contain("Vertrek om 17:20");

        // At 16:30: traffic speeds up (10 min drive -> departure 17:40, 1h before = 16:40), alert stays latched!
        SetState("sensor.anwb_route_thuis_tandarts_reistijd", "10", new { route_id = savedOutId });
        _ctx.SetCurrentTime(new DateTime(2026, 12, 21, 15, 30, 0, DateTimeKind.Utc));
        app.RefreshAlerts();
        _sensorOutputs["sensor.afspraak_vertrek_vincent"].State.Should().Be("melding");
        JsonSerializer.Serialize(_sensorOutputs["sensor.afspraak_vertrek_vincent"].Attrs).Should().Contain("Vertrek om 17:40");

        // Once Vincent is away (on the way) -> alert clears!
        SetState("input_boolean.awayvincent", "on");
        app.RefreshAlerts();
        _sensorOutputs["sensor.afspraak_vertrek_vincent"].State.Should().Be("geen");
    }

    [Fact]
    public async Task ZiggoDomeAppointment_Creates9292OutboundAndReturnRoutes_WithTenMinuteMargin()
    {
        Events(("Concert", "2026-12-21T20:00:00+01:00", "2026-12-21T23:00:00+01:00", "Ziggo Dome"));
        _client.List9292RoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TransitSavedRoute>>([
            new TransitSavedRoute { Id = "manual1", Name = "Thuis -> Werk", From = "utrecht/home", FromLabel = "Thuis", FromLatLong = [52.028, 5.528] }
        ]));
        _client.Search9292LocationsAsync("Ziggo Dome", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TransitLocation>>([
            new TransitLocation { Id = "amsterdam/ziggo-dome", Label = "Ziggo Dome", LatLong = [52.313, 4.937] }
        ]));

        var app = StartAt(17, 00);
        await app.SyncCalendarAndRoutesAsync();

        await _client.Received(1).Save9292RouteAsync(
            Arg.Is<TransitRouteInput>(r => r.Name == "Thuis -> Concert" && r.Timing == "arrival" && r.TimeOffset == -10 && r.TimeEntity == "input_datetime.afspraak_tijd_samen"),
            Arg.Any<CancellationToken>());
        await _client.Received(1).Save9292RouteAsync(
            Arg.Is<TransitRouteInput>(r => r.Name == "Concert -> Thuis" && r.Timing == "departure" && r.TimeEntity == "input_datetime.afspraak_eind_samen"),
            Arg.Any<CancellationToken>());
        await _client.DidNotReceive().SaveAnwbRouteAsync(Arg.Any<AnwbRouteInput>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FinishedAgendaRoutes_AreDeletedAutomatically()
    {
        Events();
        _client.ListAnwbRoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<AnwbSavedRoute>>([
            new AnwbSavedRoute { Id = "manual_work", Name = "Huis => Werk" },
            new AnwbSavedRoute { Id = "agenda_vincent_heen_deadbeef", Name = "Thuis -> Oud" }
        ]));
        _client.List9292RoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TransitSavedRoute>>([
            new TransitSavedRoute { Id = "manual_9292", Name = "Thuis -> Werk" },
            new TransitSavedRoute { Id = "agenda_samen_terug_deadbeef", Name = "Ziggo -> Thuis" }
        ]));

        var app = StartAt(23, 30);
        await app.SyncCalendarAndRoutesAsync();

        await _client.Received(1).DeleteAnwbRouteAsync("agenda_vincent_heen_deadbeef", Arg.Any<CancellationToken>());
        await _client.DidNotReceive().DeleteAnwbRouteAsync("manual_work", Arg.Any<CancellationToken>());
        await _client.Received(1).Delete9292RouteAsync("agenda_samen_terug_deadbeef", Arg.Any<CancellationToken>());
        await _client.DidNotReceive().Delete9292RouteAsync("manual_9292", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TrainAppointment_Shows9292DepartureAlertOneHourBefore_AndIgnoresShortAwayGlitch()
    {
        // Concert at 20:00; 9292 finds train departing at 18:40 arriving at 19:48 (within 10 min margin of 20:00)
        Events(("Concert", "2026-12-21T20:00:00+01:00", "2026-12-21T23:00:00+01:00", "AFAS Live"));
        _client.List9292RoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TransitSavedRoute>>([
            new TransitSavedRoute { Id = "manual1", Name = "Thuis -> Werk", From = "utrecht/home", FromLabel = "Thuis", FromLatLong = [52.028, 5.528] }
        ]));
        _client.Search9292LocationsAsync("AFAS Live", Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TransitLocation>>([
            new TransitLocation { Id = "amsterdam/afas-live", Label = "AFAS Live", LatLong = [52.313, 4.943] }
        ]));

        var app = StartAt(17, 30);
        await app.SyncCalendarAndRoutesAsync();

        var outId = AppointmentRoutePlanner.ParseAppointments([
            JsonSerializer.SerializeToElement(new { summary = "Concert", start = "2026-12-21T20:00:00+01:00", end = "2026-12-21T23:00:00+01:00", location = "AFAS Live" })
        ]).Single().OutboundRouteId;

        SetState("sensor.9292_thuis_concert_lijnen", "3064 · 3147", new
        {
            route_id = outId,
            upcoming = new[]
            {
                new
                {
                    departure_actual = "2026-12-21T18:40:00+01:00",
                    arrival = "2026-12-21T19:48:00+01:00",
                    duration_min = 68,
                    delay_min = 0,
                    cancelled = false
                }
            }
        });

        // 17:30 -> 1h10m before 18:40 departure -> not yet shown
        app.RefreshAlerts();
        _sensorOutputs["sensor.afspraak_vertrek_samen"].State.Should().Be("geen");

        // 17:45 -> within 1h of 18:40 -> alert shows!
        _ctx.SetCurrentTime(new DateTime(2026, 12, 21, 16, 45, 0, DateTimeKind.Utc));
        app.RefreshAlerts();
        _sensorOutputs["sensor.afspraak_vertrek_samen"].State.Should().Be("melding");
        JsonSerializer.Serialize(_sensorOutputs["sensor.afspraak_vertrek_samen"].Attrs).Should().Contain("Vertrek om 18:40");

        // Brief 1-second person glitch does NOT dismiss the alert
        SetState("person.vincent_maarschalkerweerd", "not_home");
        _ctx.ChangeStateFor("person.vincent_maarschalkerweerd").FromState("home").ToState("not_home");
        _ctx.HaContextMock.ProcessPendingOperations();
        _ctx.AdvanceTimeBy(TimeSpan.FromSeconds(10).Ticks);
        app.RefreshAlerts();
        _sensorOutputs["sensor.afspraak_vertrek_samen"].State.Should().Be("melding");

        // Actually away > 20s (on the way) -> clears!
        _ctx.AdvanceTimeBy(TimeSpan.FromSeconds(15).Ticks);
        app.RefreshAlerts();
        _sensorOutputs["sensor.afspraak_vertrek_samen"].State.Should().Be("geen");
    }

    [Fact]
    public async Task DeletedAgendaRoutes_WaitUntilEntitiesAreGone_ThenClearLongTermStatistics()
    {
        Events();
        _client.ListAnwbRoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<AnwbSavedRoute>>([
            new AnwbSavedRoute { Id = "manual_work", Name = "Huis => Werk" },
            new AnwbSavedRoute { Id = "agenda_vincent_heen_deadbeef", Name = "Thuis -> Oud" }
        ]));
        _client.List9292RoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TransitSavedRoute>>([
            new TransitSavedRoute { Id = "manual_9292", Name = "Thuis -> Werk" },
            new TransitSavedRoute { Id = "agenda_samen_terug_deadbeef", Name = "Ziggo -> Thuis" }
        ]));

        var manualAnwb = new EntityRegistryEntry { EntityId = "sensor.anwb_route_huis_werk_reistijd", Platform = "anwb_file", UniqueId = "entry1_route_manual_work_duration" };
        var manualTransit = new EntityRegistryEntry { EntityId = "sensor.9292_thuis_werk_reistijd", Platform = "ov_9292", UniqueId = "entry2_route_manual_9292_duration" };
        var agendaAnwbDuration = new EntityRegistryEntry { EntityId = "sensor.anwb_route_oud_reistijd", Platform = "anwb_file", UniqueId = "entry1_route_agenda_vincent_heen_deadbeef_duration" };
        var agendaAnwbDelay = new EntityRegistryEntry { EntityId = "sensor.anwb_route_oud_vertraging", Platform = "anwb_file", UniqueId = "entry1_route_agenda_vincent_heen_deadbeef_delay" };
        var agendaTransitDuration = new EntityRegistryEntry { EntityId = "sensor.9292_ziggo_thuis_reistijd", Platform = "ov_9292", UniqueId = "entry2_route_agenda_samen_terug_deadbeef_duration" };

        _client.ListEntityRegistryAsync(Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyList<EntityRegistryEntry>>([manualAnwb, manualTransit, agendaAnwbDuration, agendaAnwbDelay, agendaTransitDuration]));
        SetState("sensor.anwb_route_oud_reistijd", "25", new { route_id = "agenda_vincent_heen_deadbeef" });

        var app = StartAt(23, 30);
        await app.SyncCalendarAndRoutesAsync();

        await _client.Received(1).DeleteAnwbRouteAsync("agenda_vincent_heen_deadbeef", Arg.Any<CancellationToken>());
        await _client.Received(1).Delete9292RouteAsync("agenda_samen_terug_deadbeef", Arg.Any<CancellationToken>());
        // Entities are still present right after delete_route queues reload -> do not clear prematurely
        await _client.DidNotReceive().ClearStatisticsAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>());

        // Simulate HA finishing the integration reload and removing the route entities
        _client.ListAnwbRoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<AnwbSavedRoute>>([
            new AnwbSavedRoute { Id = "manual_work", Name = "Huis => Werk" }
        ]));
        _client.List9292RoutesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<TransitSavedRoute>>([
            new TransitSavedRoute { Id = "manual_9292", Name = "Thuis -> Werk" }
        ]));
        _client.ListEntityRegistryAsync(Arg.Any<CancellationToken>()).Returns(
            Task.FromResult<IReadOnlyList<EntityRegistryEntry>>([manualAnwb, manualTransit]));
        _ctx.HaContext.GetState("sensor.anwb_route_oud_reistijd").Returns((EntityState?)null);
        _entities.RemoveAll(e => e.EntityId == "sensor.anwb_route_oud_reistijd");

        _ctx.AdvanceTimeBy(TimeSpan.FromSeconds(10).Ticks);

        await _client.Received(1).ClearStatisticsAsync(
            Arg.Is<IReadOnlyCollection<string>>(ids =>
                ids.Count == 3
                && ids.Contains("sensor.anwb_route_oud_reistijd")
                && ids.Contains("sensor.anwb_route_oud_vertraging")
                && ids.Contains("sensor.9292_ziggo_thuis_reistijd")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ActiveAgendaRouteEntities_AreRememberedAndClearedEvenIfAttributesDisappearBeforeDeletion()
    {
        Events(("V: Tandarts", "2026-12-21T18:00:00+01:00", "2026-12-21T19:00:00+01:00", "Stationsplein 1, Utrecht"));
        var outId = AppointmentRoutePlanner.ParseAppointments([
            JsonSerializer.SerializeToElement(new { summary = "V: Tandarts", start = "2026-12-21T18:00:00+01:00", end = "2026-12-21T19:00:00+01:00", location = "Stationsplein 1, Utrecht" })
        ]).Single().OutboundRouteId;

        IReadOnlyList<AnwbSavedRoute> routes = [new AnwbSavedRoute { Id = outId, Name = "Thuis -> Tandarts" }];
        _client.ListAnwbRoutesAsync(Arg.Any<CancellationToken>()).Returns(_ => Task.FromResult(routes));
        _client.When(c => c.DeleteAnwbRouteAsync(outId, Arg.Any<CancellationToken>()))
            .Do(_ => routes = []);
        _client.GeocodeAddressAsync("Stationsplein 1, Utrecht", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<(double Lat, double Lon)?>((52.089, 5.110)));
        SetState("sensor.anwb_route_thuis_tandarts_reistijd", "28", new { route_id = outId });

        var app = StartAt(16, 00);
        await app.SyncCalendarAndRoutesAsync();

        // Appointment ends and sensors already went unavailable/missing attributes before deletion runs
        Events();
        _ctx.HaContext.GetState("sensor.anwb_route_thuis_tandarts_reistijd").Returns((EntityState?)null);
        _entities.RemoveAll(e => e.EntityId == "sensor.anwb_route_thuis_tandarts_reistijd");
        _ctx.SetCurrentTime(new DateTime(2026, 12, 21, 18, 30, 0, DateTimeKind.Utc));

        await app.SyncCalendarAndRoutesAsync();

        await _client.Received(1).DeleteAnwbRouteAsync(outId, Arg.Any<CancellationToken>());
        await _client.Received(1).ClearStatisticsAsync(
            Arg.Is<IReadOnlyCollection<string>>(ids => ids.Single() == "sensor.anwb_route_thuis_tandarts_reistijd"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PendingStatisticsCleanup_PersistedAcrossRestarts_ClearsOnlyEntitiesGoneFromHa()
    {
        var persisted = new AppointmentRoutesStore
        {
            PendingStatisticsCleanup = ["sensor.anwb_route_oud_reistijd", "sensor.9292_oud_reistijd"]
        };
        _storage.Get<AppointmentRoutesStore>("AppointmentRoutes").Returns(persisted);
        Events();
        _client.ListEntityRegistryAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<EntityRegistryEntry>>([
            new EntityRegistryEntry { EntityId = "sensor.9292_oud_reistijd", Platform = "ov_9292" }
        ]));

        var app = StartAt(23, 30);
        await app.SyncCalendarAndRoutesAsync();

        await _client.Received(1).ClearStatisticsAsync(
            Arg.Is<IReadOnlyCollection<string>>(ids => ids.Single() == "sensor.anwb_route_oud_reistijd"),
            Arg.Any<CancellationToken>());
        persisted.PendingStatisticsCleanup.Should().Equal("sensor.9292_oud_reistijd");
    }
}
