using System.Globalization;
using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Enum;
using Automation.Helpers;
using Automation.Models.Travel;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Vehicles;

/// <summary>
/// Follows who is on their way (home) and shows it live, on the phones and on the dashboard (page <c>reis-live</c>):
/// <list type="bullet">
/// <item>Whoever sits in a train of their routes (sensor "Trein" of the NS integration) gets a live notification with where the train is, where
/// to get off (and the side of the doors) and the delay. Without the NS recognition the zones around the station do: leaving the station
/// and then being in the passive zone on the track means that train.</item>
/// <item>When that train brings them home and the other one is home, the other gets the live notification too, with when to leave to be at the
/// station five minutes before the train gets there (the drive time of the ANWB route to the station).</item>
/// <item>Whoever drives home (coming closer to home at car speed, not in a train) shows up for the other one with how far they still are and
/// when they are home.</item>
/// </list>
/// What the dashboard shows is in <c>sensor.reis_live_{person}</c>.
/// </summary>
[NetDaemonApp(Id = nameof(TravelLiveUpdates))]
public class TravelLiveUpdates : BaseApp
{
    /// <summary>Who travels: their phone, the phone of the one at home, and where we find their train, their zones and their route home.</summary>
    private sealed record Traveler(
        string Id,
        string Name,
        PhoneOwner Phone,
        PhoneOwner Partner,
        string Person,
        string TrainSensor,
        string? AnwbRoute,
        ZoneRoute? Zones,
        string? WorkZone = null);

    /// <summary>The station and the passive zone on the track where the train home starts, and where it ends.</summary>
    private sealed record ZoneRoute(string StationZone, string TrackZone, string FromStation, string HomeStationZone);

    private sealed record ZoneTrip(DateTimeOffset Departure, DateTimeOffset? Arrival, DateTimeOffset? Planned, int DelayMin, string Train, string To);

    private sealed record Shown(LiveUpdate Update, DateTimeOffset SentAt);

    /// <summary>A train ride as it was seen: since when without a gap, whether it has lasted long enough to show, and the last time it was there.</summary>
    private sealed record Track(DateTimeOffset Since, bool Shown, TrainRide Ride, DateTimeOffset LastSeen);

    private static readonly Traveler[] Travelers =
    [
        new("carleen", "Carleen", PhoneOwner.Carleen, PhoneOwner.Vincent, "person.carleen", "sensor.ns_carleen_trein",
            "sensor.anwb_route_carleen_vincent_carleen",
            new ZoneRoute("zone.station_nijmegen", "zone.trein_nijmegen_arnhem", "Nijmegen", "zone.de_klomp"), "zone.werk_carleen"),
        new("vincent", "Vincent", PhoneOwner.Vincent, PhoneOwner.Carleen, "person.vincent_maarschalkerweerd",
            "sensor.ns_vincent_trein", null, null)
    ];

    /// <summary>The stations where a trip home ends. At De Klomp the other one picks the traveler up, with the drive from home as the time to leave.</summary>
    private static readonly HomeStation[] HomeStations =
    [
        new("De Klomp", "sensor.anwb_route_huis_de_klomp_reistijd"),
        new("Ede-Wageningen", null)
    ];

    private const string HomeZone = "zone.home";

    /// <summary>The trip home starts after noon.</summary>
    private const int AfternoonHour = 12;

    private static readonly TimeSpan InTrainWithin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SameTrain = TimeSpan.FromMinutes(10);

    /// <summary>A trip that is gone for a moment (a train that drops out of the feed) is not over yet.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

    /// <summary>A ride is shown only when it has been there this long: a ride that flickers for a moment (a position that jumps) is not a trip.</summary>
    private static readonly TimeSpan ConfirmAfter = TimeSpan.FromSeconds(60);

    /// <summary>A phone is not updated more often than this: iOS throttles live activities that change all the time.</summary>
    private static readonly TimeSpan MinBetweenUpdates = TimeSpan.FromSeconds(20);

    /// <summary>How long the proof of a car ride holds without new proof (a red light, a tunnel, a phone that is quiet).</summary>
    private static readonly TimeSpan CarProofValid = TimeSpan.FromMinutes(4);

    private static readonly TimeSpan AskLocationEvery = TimeSpan.FromMinutes(2);

    /// <summary>The car reports its place now and then: this far from the phone it still counts as with them (meters).</summary>
    private const double CarReach = 8000;

    /// <summary>Nearer to home than this, the person is as good as there.</summary>
    private const double ArrivedM = 1500;

    private readonly IEntityManager _entityManager;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Shown> _shown = [];
    private readonly Dictionary<string, Track> _tracks = [];
    private readonly Dictionary<string, CarApproach> _approach = [];
    private readonly Dictionary<string, DateTimeOffset> _lastCarSeen = [];
    private readonly Dictionary<string, DateTimeOffset> _askedLocation = [];
    private readonly HashSet<string> _atStation = [];
    private readonly Dictionary<string, List<ZoneTrip>> _tripsAtStation = [];
    private readonly Dictionary<string, (DateTimeOffset Left, ZoneTrip? Trip)> _left = [];
    private readonly Dictionary<string, ZoneTrip> _zoneTrips = [];
    private readonly Dictionary<string, string> _published = [];

    public TravelLiveUpdates(
        IHaContext ha,
        ILogger<TravelLiveUpdates> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config,
        IEntityManager entityManager)
        : base(ha, logger, notify, scheduler, config)
    {
        _entityManager = entityManager;

        foreach (var traveler in Travelers)
        {
            new Entity(HaContext, traveler.TrainSensor).StateAllChanges().Subscribe(_ => Refresh());
            new Entity(HaContext, traveler.Person).StateAllChanges().Subscribe(_ => Refresh());
            if (traveler.Zones is { } zones)
                foreach (var zone in new[] { zones.StationZone, zones.TrackZone, zones.HomeStationZone })
                    new Entity(HaContext, zone).StateChanges().Subscribe(_ => Refresh());
        }

        Scheduler.SchedulePeriodic(TimeSpan.FromSeconds(30), Refresh);
        CreateSensorsAsync().FireAndForget(Logger);
    }

    private async Task CreateSensorsAsync()
    {
        try
        {
            foreach (var traveler in Travelers)
                if (!_entityManager.EntityExists(SensorOf(traveler)))
                    await _entityManager.CreateAsync(SensorOf(traveler),
                        new EntityCreationOptions { Name = $"Reis live {traveler.Name}", Icon = "mdi:map-marker-path" });
            Refresh();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "De sensoren voor de live reizen konden niet worden aangemaakt");
        }
    }

    private static string SensorOf(Traveler traveler) => $"sensor.reis_live_{traveler.Id}";

    private void Refresh()
    {
        lock (_lock)
        {
            foreach (var traveler in Travelers)
            {
                try
                {
                    Follow(traveler);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "De reis van {Person} kon niet worden gevolgd", traveler.Id);
                }
            }
        }
    }

    private void Follow(Traveler traveler)
    {
        var now = Scheduler.Now;
        FollowZones(traveler, now);

        // At the office until it is time to go home, nobody is on their way: a train that leaves from the station next to it is not theirs
        var atWork = AtWork(traveler, now);
        var train = Steady(traveler.Id, atWork ? null : CurrentTrainRide(traveler, now), now);
        var car = train is null && !atWork && StateOf(traveler.TrainSensor) != "boarding" ? CurrentCarRide(traveler, now) : null;
        var partnerHome = IsHome(traveler.Partner);
        var homeStation = train is null || !train.ExitKnown ? null : HomeStationOf(train);

        LiveUpdate? own = train is null ? null : TravelMessage.ForTraveler(traveler.Id, train, now);
        LiveUpdate? forPartner = null;
        if (partnerHome && train is not null && homeStation is not null)
            forPartner = TravelMessage.ForPickUp(traveler.Id, traveler.Name, train, PickUpFor(train, homeStation), now);
        else if (partnerHome && car is not null)
            forPartner = TravelMessage.ForCar(traveler.Id, traveler.Name, car, now);

        Sync($"{traveler.Id}|own", traveler.Phone, own, now);
        Sync($"{traveler.Id}|partner", traveler.Partner, forPartner, now);
        Publish(traveler, train, car, homeStation, now);
        KeepLocationFresh(traveler, now, atWork);
    }

    /// <summary>Whether the person is at their work and the calendar says they stay until later.</summary>
    private bool AtWork(Traveler traveler, DateTimeOffset now) =>
        traveler.WorkZone is { } zone && InZone(zone, traveler.Person) && ExpectedAway(traveler, now);

    /// <summary>
    /// The ride that is shown: only after it has been there for a minute, and still for a short while after it is gone. The notification and the
    /// dashboard both follow this, so they never say different things.
    /// </summary>
    private TrainRide? Steady(string id, TrainRide? ride, DateTimeOffset now)
    {
        _tracks.TryGetValue(id, out var track);
        if (ride is not null)
        {
            var since = track?.Since ?? now;
            _tracks[id] = new Track(since, track?.Shown == true || now - since >= ConfirmAfter, ride, now);
            return _tracks[id].Shown ? ride : null;
        }

        if (track is { Shown: true } && now - track.LastSeen < Grace) return track.Ride;
        _tracks.Remove(id);
        return null;
    }

    private bool IsHome(PhoneOwner who) => who == PhoneOwner.Vincent ? Vincent.IsHome : Carleen.IsHome;

    private static HomeStation? HomeStationOf(TrainRide train) =>
        HomeStations.FirstOrDefault(s => train.ExitStation.Contains(s.NameContains, StringComparison.OrdinalIgnoreCase));

    private PickUp? PickUpFor(TrainRide train, HomeStation station)
    {
        if (station.DriveMinutesSensor is not { } sensor || train.Arrival is not { } arrival) return null;
        return double.TryParse(HaContext.GetState(sensor)?.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes)
            ? PickUp.For(arrival, (int)Math.Ceiling(minutes))
            : null;
    }

    /// <summary>Shows the notification, updates it when it changed, or removes it when there is no trip to show.</summary>
    private void Sync(string key, PhoneOwner phone, LiveUpdate? update, DateTimeOffset now)
    {
        if (update is not null)
        {
            if (_shown.TryGetValue(key, out var shown) && (shown.Update == update || now - shown.SentAt < MinBetweenUpdates)) return;
            Notify.NotifyLiveUpdate(phone, update);
            _shown[key] = new Shown(update, now);
            return;
        }

        if (!_shown.TryGetValue(key, out var old)) return;
        Notify.ClearLiveUpdate(phone, old.Update.Tag);
        _shown.Remove(key);
    }

    // ---- the ride in a train

    private TrainRide? CurrentTrainRide(Traveler traveler, DateTimeOffset now)
    {
        var sensor = HaContext.GetState(traveler.TrainSensor);
        if (RiderSensor.Read(sensor?.State, sensor?.AttributesJson) is { } ride) return ride;
        if (!_zoneTrips.TryGetValue(traveler.Id, out var trip)) return null;

        var arrival = trip.Arrival ?? trip.Planned;
        var percent = arrival is { } end && end > trip.Departure
            ? (int?)Math.Clamp((now - trip.Departure).TotalSeconds / (end - trip.Departure).TotalSeconds * 100, 0, 100)
            : null;
        return new TrainRide(trip.Train, null, null, trip.To, trip.Planned, trip.Arrival, trip.DelayMin, null, null, null, percent);
    }

    // ---- the zones around the stations: a trip home from the station, also when the NS does not know the train

    private void FollowZones(Traveler traveler, DateTimeOffset now)
    {
        if (traveler.Zones is not { } zones) return;
        var id = traveler.Id;

        if (InZone(zones.StationZone, traveler.Person))
        {
            _atStation.Add(id);
            _left.Remove(id);
            _tripsAtStation[id] = TripsAtStation(traveler, zones);
        }
        else if (_atStation.Remove(id) && Scheduler.NowNl().Hour >= AfternoonHour)
        {
            _left[id] = (now, _tripsAtStation.GetValueOrDefault(id)?
                .Where(t => (t.Departure - now).Duration() <= SameTrain)
                .MinBy(t => (t.Departure - now).Duration()));
        }

        if (_left.TryGetValue(id, out var departure))
        {
            if (InZone(zones.TrackZone, traveler.Person))
            {
                _left.Remove(id);
                _zoneTrips[id] = departure.Trip ?? new ZoneTrip(departure.Left, null, null, 0, "trein", "huis");
                Logger.LogInformation("{Person} sits in the train home from {Station}", id, zones.FromStation);
            }
            else if (now - departure.Left > InTrainWithin) _left.Remove(id);
        }

        if (_zoneTrips.TryGetValue(id, out var ride) &&
            (InZone(zones.HomeStationZone, traveler.Person) || StateOf(traveler.Person) == "home" ||
             now > (ride.Arrival ?? ride.Planned ?? ride.Departure.AddHours(1)) + TimeSpan.FromMinutes(10)))
            _zoneTrips.Remove(id);
    }

    private bool InZone(string zone, string personId) =>
        HaContext.GetState(zone)?.AttributesJson is { ValueKind: JsonValueKind.Object } a
        && a.TryGetProperty("persons", out var persons) && persons.ValueKind == JsonValueKind.Array
        && persons.EnumerateArray().Any(p => p.GetString() == personId);

    /// <summary>The trips from the station of the person's NS routes to a home station: the ones they may be about to take.</summary>
    private List<ZoneTrip> TripsAtStation(Traveler traveler, ZoneRoute zones)
    {
        var trips = new List<ZoneTrip>();
        foreach (var entity in HaContext.GetAllEntities().Where(e =>
                     e.EntityId.StartsWith("sensor.ns_", StringComparison.Ordinal) &&
                     e.EntityId.EndsWith("_treinen", StringComparison.Ordinal)))
        {
            if (entity.EntityState?.AttributesJson is not { ValueKind: JsonValueKind.Object } a ||
                Text(a, "person") != traveler.Person ||
                Text(a, "from")?.Contains(zones.FromStation, StringComparison.OrdinalIgnoreCase) != true ||
                Text(a, "to") is not { } to || !HomeStations.Any(s => to.Contains(s.NameContains, StringComparison.OrdinalIgnoreCase)) ||
                !a.TryGetProperty("upcoming", out var upcoming) || upcoming.ValueKind != JsonValueKind.Array) continue;

            foreach (var trip in upcoming.EnumerateArray())
            {
                if (trip.TryGetProperty("cancelled", out var cancelled) && cancelled.ValueKind == JsonValueKind.True) continue;
                var departure = Time(trip, "departure");
                if (departure is null) continue;
                var line = trip.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array
                    ? string.Join(" + ", lines.EnumerateArray().Select(l => l.GetString()))
                    : "";
                trips.Add(new ZoneTrip(departure.Value, Time(trip, "arrival"), Time(trip, "planned_arrival"),
                    trip.TryGetProperty("delay_min", out var delay) && delay.ValueKind == JsonValueKind.Number ? delay.GetInt32() : 0,
                    line.Length > 0 ? line : "trein", to));
            }
        }

        return trips;
    }

    // ---- the ride home by car

    /// <summary>
    /// The ride home by car, only while there is proof every time: they come closer to home at car speed, the car is with them and running (or
    /// Android Auto is on), and the calendar does not say they are somewhere until later. Once the proof is gone for a few minutes (they park,
    /// they stop somewhere) the trip is over: nothing stays on because it was on before.
    /// </summary>
    private CarRide? CurrentCarRide(Traveler traveler, DateTimeOffset now)
    {
        var approach = _approach.TryGetValue(traveler.Id, out var existing) ? existing : _approach[traveler.Id] = new CarApproach();
        var person = HaContext.GetState(traveler.Person);
        var position = CoordinatesOf(person?.AttributesJson);
        var home = CoordinatesOf(HaContext.GetState(HomeZone)?.AttributesJson);

        if (person?.State == "home" || position is null || home is null || ExpectedAway(traveler, now))
        {
            Stop(traveler, approach);
            return null;
        }

        var distance = CarApproach.DistanceM(position.Value.Lat, position.Value.Lng, home.Value.Lat, home.Value.Lng);
        if (distance < ArrivedM)
        {
            Stop(traveler, approach);
            return null;
        }

        approach.Add(now, distance);
        var closing = approach.ClosingKmh(now);
        var driving = _lastCarSeen.ContainsKey(traveler.Id);
        // Starting needs car speed; once under way a traffic jam (slower, but still closer) keeps the trip alive
        var movingHome = CarApproach.IsCarSpeed(closing) || (driving && closing >= CarApproach.JamKmh);
        if (movingHome && InCar(traveler, position.Value)) _lastCarSeen[traveler.Id] = now;
        // Without proof for a while the trip is over, but the measurements stay: the next car speed starts a new trip at once
        else if (driving && now - _lastCarSeen[traveler.Id] > CarProofValid) _lastCarSeen.Remove(traveler.Id);

        if (!_lastCarSeen.ContainsKey(traveler.Id)) return null;
        return approach.Estimate(now, distance, RouteKmh(traveler));
    }

    private void Stop(Traveler traveler, CarApproach approach)
    {
        _lastCarSeen.Remove(traveler.Id);
        approach.Reset();
    }

    /// <summary>Whether the car is with the person and running: the car is away from home, within reach of the phone, and the engine is on (or Android Auto).</summary>
    private bool InCar(Traveler traveler, (double Lat, double Lng) position)
    {
        if (traveler.Phone == PhoneOwner.Vincent && Vincent.IsDriving) return true;
        var tracker = HaContext.GetState(CarMonitor.Tracker);
        if (StateOf(CarMonitor.Engine) != "on" || tracker is null || tracker.State == "home" ||
            CoordinatesOf(tracker.AttributesJson) is not { } car) return false;
        // The car reports its place every so often, so it can be some kilometers behind a phone that drives
        return CarApproach.DistanceM(position.Lat, position.Lng, car.Lat, car.Lng) <= CarReach;
    }

    /// <summary>Whether the calendar says the person is not on their way home: at an appointment or at the office until later.</summary>
    private bool ExpectedAway(Traveler traveler, DateTimeOffset now) =>
        TripPlausibility.IsExpectedAway(StateOf($"input_text.afspraak_{traveler.Id}"),
            StateOf($"input_datetime.kantoor_vertrek_{traveler.Id}"), now);

    /// <summary>
    /// The average speed of the car on the route of the ANWB, which knows the traffic: its distance over its travel time. The route goes from
    /// the office, not from where the person is now, so its distance and arrival time say nothing about this trip.
    /// </summary>
    private double? RouteKmh(Traveler traveler)
    {
        if (traveler.AnwbRoute is not { } route) return null;
        var km = Number(StateOf($"{route}_afstand"));
        var minutes = Number(StateOf($"{route}_reistijd"));
        return km > 0 && minutes > 0 ? km / minutes * 60 : null;
    }

    private static double? Number(string? state) =>
        double.TryParse(state, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    // ---- asking the phone where it is

    /// <summary>
    /// The Companion app reports its place only every few minutes: too rare to see a train that passes a zone or a car on the road. While
    /// someone is boarding, in a train or in a car, or just left a station, we ask the phone for its place every two minutes.
    /// </summary>
    private void KeepLocationFresh(Traveler traveler, DateTimeOffset now, bool atWork)
    {
        var status = StateOf(traveler.TrainSensor);
        var wanted = !atWork && (status is "boarding" or "on_train" || _left.ContainsKey(traveler.Id) || _zoneTrips.ContainsKey(traveler.Id) ||
                     _lastCarSeen.ContainsKey(traveler.Id) ||
                     (traveler.Zones is { } zones && InZone(zones.TrackZone, traveler.Person)));
        if (!wanted || _askedLocation.TryGetValue(traveler.Id, out var asked) && now - asked < AskLocationEvery) return;
        _askedLocation[traveler.Id] = now;
        Notify.RequestLocationUpdate(traveler.Phone);
    }

    private static (double Lat, double Lng)? CoordinatesOf(JsonElement? attributes) =>
        attributes is { ValueKind: JsonValueKind.Object } a &&
        a.TryGetProperty("latitude", out var lat) && lat.ValueKind == JsonValueKind.Number &&
        a.TryGetProperty("longitude", out var lng) && lng.ValueKind == JsonValueKind.Number
            ? (lat.GetDouble(), lng.GetDouble())
            : null;

    // ---- what the dashboard shows

    /// <summary>Puts the trip in <c>sensor.reis_live_{person}</c>, only when it changed.</summary>
    private void Publish(Traveler traveler, TrainRide? train, CarRide? car, HomeStation? homeStation, DateTimeOffset now)
    {
        var sensor = SensorOf(traveler);
        if (!_entityManager.EntityExists(sensor)) return;

        var state = train is not null ? "trein" : car is not null ? "auto" : "geen";
        LiveUpdate? card = train is not null ? TravelMessage.ForTraveler(traveler.Id, train, now)
            : car is not null ? TravelMessage.ForCar(traveler.Id, traveler.Name, car, now) : null;
        var pickUp = train is not null && homeStation is not null ? PickUpFor(train, homeStation) : null;

        var attributes = new
        {
            persoon = traveler.Name,
            entiteit = traveler.Person,
            titel = card?.Title,
            regels = card?.Message.Split('\n'),
            voortgang = card?.Percent,
            aankomst = (train?.Arrival ?? car?.Arrival)?.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            aankomst_tijd = TravelMessage.Clock(train?.Arrival ?? car?.Arrival),
            vertraging = train?.DelayMin,
            uitstappen = train?.ExitStation,
            uitstappen_bekend = train?.ExitKnown,
            spoor = train?.Track,
            kant = train?.Side,
            haltes_te_gaan = train?.StopsLeft,
            km_te_gaan = car is null ? (double?)null : Math.Round(car.RemainingKm, 1),
            schatting = car is not null,
            naar_huis = train is not null && homeStation is not null || car is not null,
            vertrek_thuis = pickUp is null ? null : TravelMessage.Clock(pickUp.LeaveAt),
            kleur = card?.Color
        };

        var published = $"{state}|{JsonSerializer.Serialize(attributes)}";
        if (_published.TryGetValue(sensor, out var last) && last == published) return;
        _published[sensor] = published;
        _entityManager.SetState(sensor, state, attributes);
    }

    private string? StateOf(string entityId) => HaContext.GetState(entityId)?.State;

    private static string? Text(JsonElement attributes, string name) =>
        attributes.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? Time(JsonElement element, string name) =>
        Text(element, name) is { } text &&
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at
            : null;
}
