using System.Globalization;
using System.Reactive.Concurrency;
using System.Text.Json;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Integrations;
using Automation.Models.Traffic;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Work;

/// <summary>
/// Reads the shared calendar (<c>calendar.carleen_vincent</c>) for appointments that have an address
/// or name one of the train venues (Ziggo Dome, AFAS, GelreDome, ArenA, De Kuip):
/// <list type="bullet">
/// <item>Automatically creates outbound and return routes in ANWB File (car) or 9292 OV (train) up to
/// 6 hours ahead, and deletes them once the appointment is over.</item>
/// <item>Publishes <c>sensor.afspraak_vertrek_{vincent|carleen|samen}</c> with the departure time
/// (10-minute arrival margin) starting 1 hour before the calculated departure time; once shown, it
/// stays visible even if traffic eases until the traveler is on their way or the appointment ends.</item>
/// </list>
/// </summary>
[NetDaemonApp(Id = nameof(AppointmentRoutes))]
public class AppointmentRoutes : BaseApp
{
    public const string SharedCalendar = WorkFromCalendar.CarleenCalendar;
    private const string StoreKey = "AppointmentRoutes";
    private const string HomeZone = "zone.home";

    public static readonly string[] OwnerKeys = ["vincent", "carleen", "samen"];
    private static readonly TimeSpan CalendarInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AlertInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan ExtendedReturnAfter = TimeSpan.FromHours(2);
    private static readonly TimeSpan OnTheWayMinAway = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StartupRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StatisticsCleanupDelay = TimeSpan.FromSeconds(10);

    private readonly IDataRepository _storage;
    private readonly IEntityManager _entityManager;
    private readonly IAppointmentRouteClient _client;
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly Lock _alertLock = new();

    private readonly Dictionary<string, AppointmentPlan> _active = [];
    private readonly Dictionary<string, DateTimeOffset> _leftHomeAt = [];
    private readonly Dictionary<string, string> _published = [];
    private AppointmentRoutesStore _store;
    private TransitPlaceInput? _cachedHomePlace;
    private bool _statisticsCleanupScheduled;

    public AppointmentRoutes(
        IHaContext ha,
        ILogger<AppointmentRoutes> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config,
        IDataRepository storage,
        IEntityManager entityManager,
        IAppointmentRouteClient client)
        : base(ha, logger, notify, scheduler, config)
    {
        _storage = storage;
        _entityManager = entityManager;
        _client = client;
        _store = _storage.Get<AppointmentRoutesStore>(StoreKey) ?? new AppointmentRoutesStore();
        _store.ShownAlertKeys ??= [];
        _store.CreatedRouteSignatures ??= [];
        _store.RouteTypes ??= [];
        _store.RouteEntityIds ??= [];
        _store.PendingStatisticsCleanup ??= [];

        SeedLeftHomeTimes();
        EnsureSensorsAsync().FireAndForget(Logger);

        Scheduler.SchedulePeriodic(CalendarInterval, TriggerSync);
        Scheduler.SchedulePeriodic(AlertInterval, () =>
        {
            RefreshAlerts();
            EnsureRoutesIfMissingAsync().FireAndForget(Logger);
        });

        // React right away when route sensors, presence, or sync buttons update
        HaContext.StateAllChanges()
            .Where(x => IsRelevantChange(x.Entity.EntityId))
            .Subscribe(x =>
            {
                TrackLeftHome(x.Entity.EntityId, x.New?.State);
                RefreshAlerts();
            });

        foreach (var person in new[] { "vincent", "carleen" })
            new Entity(HaContext, $"input_button.sync_agenda_{person}").StateChanges()
                .Where(x => DateTimeOffset.TryParse(x.New?.State, out _))
                .Subscribe(_ => TriggerSync());

        Entities.Calendar.CarleenVincent.StateChanges()
            .Subscribe(_ => TriggerSync());

        // Short delay at startup so HelperManager and the websocket connection are ready
        Scheduler.Schedule(StartupRetryDelay, TriggerSync);
    }

    private void TriggerSync() => SyncCalendarAndRoutesAsync().FireAndForget(Logger);

    public static string SensorOf(string ownerKey) => $"sensor.afspraak_vertrek_{ownerKey}";

    /// <summary>Synchronizes calendar appointments, HA routes, and dashboard alert sensors.</summary>
    public async Task SyncCalendarAndRoutesAsync(CancellationToken cancellationToken = default)
    {
        await _syncGate.WaitAsync(cancellationToken);
        try
        {
            await EnsureSensorsAsync();
            var now = Scheduler.Now;
            var events = await FetchCalendarEventsAsync(now, cancellationToken);
            if (events is not null)
            {
                var parsed = AppointmentRoutePlanner.ParseAppointments(events);
                var selected = AppointmentRoutePlanner.SelectActiveAppointments(parsed, now);
                UpdateActiveAppointments(selected, now);
            }

            await SyncRoutesCoreAsync(now, cancellationToken);
            RefreshAlerts();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not synchronize appointment routes");
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private async Task EnsureRoutesIfMissingAsync()
    {
        bool needsSync;
        bool hasPendingCleanup;
        lock (_alertLock)
        {
            var now = Scheduler.Now;
            needsSync = _active.Values.Any(p =>
                !_store.CreatedRouteSignatures.ContainsKey(p.OutboundRouteId)
                || (p.Transport == AppointmentTransport.Train && now > p.End + TimeSpan.FromMinutes(20)
                    && _store.CreatedRouteSignatures.GetValueOrDefault(p.ReturnRouteId) != ReturnSignature(p, liveNow: true))
                || now >= p.End);
            hasPendingCleanup = _store.PendingStatisticsCleanup.Count > 0 && !_statisticsCleanupScheduled;
        }

        if (needsSync)
            await SyncCalendarAndRoutesAsync();
        else if (hasPendingCleanup)
            await CleanupPendingStatisticsOnlyAsync();
    }

    private void UpdateActiveAppointments(List<AppointmentPlan> selected, DateTimeOffset now)
    {
        lock (_alertLock)
        {
            var byOwner = selected.ToDictionary(p => p.OwnerKey);
            foreach (var owner in OwnerKeys)
            {
                if (byOwner.TryGetValue(owner, out var next))
                {
                    _active[owner] = next;
                }
                else if (_active.TryGetValue(owner, out var existing))
                {
                    // Keep an ended appointment briefly if the traveler is still away so the return route stays available
                    var keepForReturn = now < existing.End + ExtendedReturnAfter && IsAway(owner);
                    if (!keepForReturn)
                        _active.Remove(owner);
                }
            }
        }
    }

    private async Task<List<JsonElement>?> FetchCalendarEventsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var today = Extensions.SchedulerExtensions.ToDutchTime(now).Date;
        var response = await HaContext.CallServiceWithResponseAsync(
            "calendar",
            "get_events",
            ServiceTarget.FromEntity(SharedCalendar),
            new Dictionary<string, object>
            {
                ["start_date_time"] = today.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
                ["end_date_time"] = today.AddDays(2).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)
            });

        if (response is not { } root
            || !root.TryGetProperty(SharedCalendar, out var calendar)
            || !calendar.TryGetProperty("events", out var events)
            || events.ValueKind != JsonValueKind.Array)
            return null;

        return [.. events.EnumerateArray()];
    }

    private async Task SyncRoutesCoreAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<AppointmentPlan> active;
        lock (_alertLock)
            active = [.. _active.Values];

        var desiredAnwbIds = new HashSet<string>(StringComparer.Ordinal);
        var desiredTransitIds = new HashSet<string>(StringComparer.Ordinal);
        var anwbRoutes = await _client.ListAnwbRoutesAsync(cancellationToken);
        var transitRoutes = await _client.List9292RoutesAsync(cancellationToken);
        var entityRegistry = await _client.ListEntityRegistryAsync(cancellationToken);
        var existingAnwbIds = anwbRoutes.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var existingTransitIds = transitRoutes.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);

        TrackActiveAgendaRouteEntities(
            anwbRoutes.Select(r => r.Id).Concat(transitRoutes.Select(r => r.Id))
                .Where(id => id.StartsWith(AppointmentRoutePlanner.RouteIdPrefix, StringComparison.Ordinal)),
            entityRegistry);

        foreach (var plan in active)
        {
            UpdateTimeHelpers(plan);

            if (plan.Transport == AppointmentTransport.Car)
            {
                desiredAnwbIds.Add(plan.OutboundRouteId);
                desiredAnwbIds.Add(plan.ReturnRouteId);
                await EnsureAnwbRoutesAsync(plan, existingAnwbIds, cancellationToken);
            }
            else
            {
                desiredTransitIds.Add(plan.OutboundRouteId);
                desiredTransitIds.Add(plan.ReturnRouteId);
                await EnsureTransitRoutesAsync(plan, now, transitRoutes, existingTransitIds, cancellationToken);
            }
        }

        await DeleteStaleRoutesAsync(
            anwbRoutes.Where(r => IsStaleAgendaRoute(r.Id, desiredAnwbIds)).Select(r => (r.Id, r.Name)),
            "ANWB",
            entityRegistry,
            _client.DeleteAnwbRouteAsync,
            cancellationToken);

        await DeleteStaleRoutesAsync(
            transitRoutes.Where(r => IsStaleAgendaRoute(r.Id, desiredTransitIds)).Select(r => (r.Id, r.Name)),
            "9292",
            entityRegistry,
            _client.Delete9292RouteAsync,
            cancellationToken);

        await CleanupPendingStatisticsAsync(entityRegistry, cancellationToken);
    }

    private static bool IsStaleAgendaRoute(string routeId, HashSet<string> desiredIds) =>
        routeId.StartsWith(AppointmentRoutePlanner.RouteIdPrefix, StringComparison.Ordinal)
        && !desiredIds.Contains(routeId);

    private async Task DeleteStaleRoutesAsync(
        IEnumerable<(string Id, string Name)> staleRoutes,
        string typeLabel,
        IReadOnlyList<EntityRegistryEntry> entityRegistry,
        Func<string, CancellationToken, Task> deleteAsync,
        CancellationToken cancellationToken)
    {
        foreach (var (routeId, routeName) in staleRoutes)
        {
            var entityIds = CollectRouteEntityIds(routeId, entityRegistry);
            await deleteAsync(routeId, cancellationToken);
            QueueCleanupAndRemoveRouteFromStore(routeId, entityIds);
            Logger.LogInformation("Removed finished {Type} appointment route {RouteId} ({Name})", typeLabel, routeId, routeName);
        }
    }

    private async Task CleanupPendingStatisticsOnlyAsync(CancellationToken cancellationToken = default)
    {
        await _syncGate.WaitAsync(cancellationToken);
        try
        {
            bool hasPending;
            lock (_alertLock)
                hasPending = _store.PendingStatisticsCleanup.Count > 0;
            if (!hasPending) return;

            var entityRegistry = await _client.ListEntityRegistryAsync(cancellationToken);
            await CleanupPendingStatisticsAsync(entityRegistry, cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not clean up orphaned appointment route statistics");
        }
        finally
        {
            _syncGate.Release();
        }
    }

    private async Task CleanupPendingStatisticsAsync(IReadOnlyList<EntityRegistryEntry> entityRegistry, CancellationToken cancellationToken)
    {
        List<string> pending;
        lock (_alertLock)
        {
            if (_store.PendingStatisticsCleanup.Count == 0) return;
            pending = [.. _store.PendingStatisticsCleanup];
        }

        var activeRegistryIds = entityRegistry.Select(e => e.EntityId).ToHashSet(StringComparer.Ordinal);
        var readyToClear = pending
            .Where(id => !activeRegistryIds.Contains(id) && HaContext.GetState(id) is null)
            .ToList();

        if (readyToClear.Count > 0)
        {
            await _client.ClearStatisticsAsync(readyToClear, cancellationToken);
            lock (_alertLock)
            {
                var changed = false;
                foreach (var id in readyToClear)
                    changed |= _store.PendingStatisticsCleanup.Remove(id);
                if (changed)
                    _storage.Save(StoreKey, _store);
            }
            Logger.LogInformation("Cleared long-term statistics for {Count} removed appointment route entities: {Entities}",
                readyToClear.Count, string.Join(", ", readyToClear));
        }

        bool stillPending;
        lock (_alertLock)
            stillPending = _store.PendingStatisticsCleanup.Count > 0;
        if (stillPending)
            ScheduleStatisticsCleanup();
    }

    private void ScheduleStatisticsCleanup()
    {
        lock (_alertLock)
        {
            if (_statisticsCleanupScheduled) return;
            _statisticsCleanupScheduled = true;
        }

        Scheduler.Schedule(StatisticsCleanupDelay, () =>
        {
            lock (_alertLock)
                _statisticsCleanupScheduled = false;
            CleanupPendingStatisticsOnlyAsync().FireAndForget(Logger);
        });
    }

    private void TrackActiveAgendaRouteEntities(IEnumerable<string> routeIds, IReadOnlyList<EntityRegistryEntry> entityRegistry)
    {
        var ids = routeIds.Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return;

        var discovered = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var routeId in ids)
        {
            var found = FindRouteEntityIds(routeId, entityRegistry);
            if (found.Count > 0)
                discovered[routeId] = found;
        }
        if (discovered.Count == 0) return;

        lock (_alertLock)
        {
            var changed = false;
            foreach (var (routeId, found) in discovered)
            {
                if (!_store.RouteEntityIds.TryGetValue(routeId, out var existing))
                {
                    _store.RouteEntityIds[routeId] = found;
                    changed = true;
                }
                else
                {
                    var merged = existing.Union(found, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                    if (!merged.SequenceEqual(existing, StringComparer.Ordinal))
                    {
                        _store.RouteEntityIds[routeId] = merged;
                        changed = true;
                    }
                }
            }

            if (changed)
                _storage.Save(StoreKey, _store);
        }
    }

    private List<string> CollectRouteEntityIds(string routeId, IReadOnlyList<EntityRegistryEntry> entityRegistry)
    {
        var ids = FindRouteEntityIds(routeId, entityRegistry).ToHashSet(StringComparer.Ordinal);
        lock (_alertLock)
        {
            if (_store.RouteEntityIds.TryGetValue(routeId, out var stored))
            {
                foreach (var id in stored)
                    ids.Add(id);
            }
        }
        return [.. ids.Order(StringComparer.Ordinal)];
    }

    private List<string> FindRouteEntityIds(string routeId, IReadOnlyList<EntityRegistryEntry> entityRegistry)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var uniqueIdMarker = $"_route_{routeId}_";

        foreach (var entry in entityRegistry)
        {
            if (entry.UniqueId is not null
                && entry.UniqueId.Contains(uniqueIdMarker, StringComparison.Ordinal)
                && entry.Platform is null or "anwb_file" or "ov_9292")
            {
                ids.Add(entry.EntityId);
            }
        }

        foreach (var entity in HaContext.GetAllEntities())
        {
            if (!entity.EntityId.StartsWith("sensor.anwb_route_", StringComparison.Ordinal)
                && !entity.EntityId.StartsWith("sensor.9292_", StringComparison.Ordinal))
                continue;

            if (entity.EntityState?.AttributesJson is { ValueKind: JsonValueKind.Object } attrs
                && Text(attrs, "route_id") == routeId)
            {
                ids.Add(entity.EntityId);
            }
        }

        return [.. ids.Order(StringComparer.Ordinal)];
    }

    private async Task EnsureAnwbRoutesAsync(AppointmentPlan plan, HashSet<string> existingIds, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(plan.Address)) return;
        var outSig = $"{plan.Address}|{plan.PersonEntity}|{plan.OutboundRouteName}";
        var retSig = $"{plan.Address}|{plan.PersonEntity}|{plan.ReturnRouteName}";

        bool needOut;
        bool needRet;
        lock (_alertLock)
        {
            needOut = !existingIds.Contains(plan.OutboundRouteId) || _store.CreatedRouteSignatures.GetValueOrDefault(plan.OutboundRouteId) != outSig;
            needRet = !existingIds.Contains(plan.ReturnRouteId) || _store.CreatedRouteSignatures.GetValueOrDefault(plan.ReturnRouteId) != retSig;
        }
        if (!needOut && !needRet) return;

        var coords = await _client.GeocodeAddressAsync(plan.Address, cancellationToken);
        if (coords is not { } target)
        {
            Logger.LogWarning("Could not geocode appointment address '{Address}' for '{Title}'", plan.Address, plan.Title);
            return;
        }

        var homeOrigin = new { entity_id = HomeZone };
        var destCoords = new { latitude = target.Lat, longitude = target.Lon };

        if (needOut)
        {
            await _client.SaveAnwbRouteAsync(new AnwbRouteInput(plan.OutboundRouteId, plan.OutboundRouteName, plan.PersonEntity, homeOrigin, destCoords), cancellationToken);
            SaveRouteSignature(plan.OutboundRouteId, outSig, "anwb");
            Logger.LogInformation("Created ANWB outbound route '{Name}' for '{Address}'", plan.OutboundRouteName, plan.Address);
        }

        if (needRet)
        {
            await _client.SaveAnwbRouteAsync(new AnwbRouteInput(plan.ReturnRouteId, plan.ReturnRouteName, plan.PersonEntity, destCoords, homeOrigin), cancellationToken);
            SaveRouteSignature(plan.ReturnRouteId, retSig, "anwb");
            Logger.LogInformation("Created ANWB return route '{Name}' from '{Address}'", plan.ReturnRouteName, plan.Address);
        }
    }

    private async Task EnsureTransitRoutesAsync(
        AppointmentPlan plan,
        DateTimeOffset now,
        IReadOnlyList<TransitSavedRoute> transitRoutes,
        HashSet<string> existingIds,
        CancellationToken cancellationToken)
    {
        var liveReturn = now > plan.End + TimeSpan.FromMinutes(20);
        var outSig = $"{plan.DestinationLabel}|{plan.PersonEntity}|{plan.OutboundRouteName}";
        var retSig = ReturnSignature(plan, liveReturn);

        bool needOut;
        bool needRet;
        lock (_alertLock)
        {
            needOut = !existingIds.Contains(plan.OutboundRouteId) || _store.CreatedRouteSignatures.GetValueOrDefault(plan.OutboundRouteId) != outSig;
            needRet = !existingIds.Contains(plan.ReturnRouteId) || _store.CreatedRouteSignatures.GetValueOrDefault(plan.ReturnRouteId) != retSig;
        }
        if (!needOut && !needRet) return;

        var homePlace = await ResolveHomeTransitPlaceAsync(transitRoutes, cancellationToken);
        var destPlace = await ResolveDestinationTransitPlaceAsync(plan, cancellationToken);
        if (homePlace is null || destPlace is null)
        {
            Logger.LogWarning("Could not resolve 9292 locations for appointment '{Title}' (home={HasHome}, dest={HasDest})",
                plan.Title, homePlace != null, destPlace != null);
            return;
        }

        if (needOut)
        {
            await _client.Save9292RouteAsync(new TransitRouteInput
            {
                Id = plan.OutboundRouteId,
                Name = plan.OutboundRouteName,
                Person = plan.PersonEntity,
                From = homePlace,
                To = destPlace,
                Timing = "arrival",
                TimeEntity = $"input_datetime.afspraak_tijd_{plan.OwnerKey}",
                TimeOffset = -(int)AppointmentRoutePlanner.ArrivalMargin.TotalMinutes
            }, cancellationToken);
            SaveRouteSignature(plan.OutboundRouteId, outSig, "9292");
            Logger.LogInformation("Created 9292 outbound route '{Name}' -> '{Dest}'", plan.OutboundRouteName, destPlace.Label);
        }

        if (needRet)
        {
            await _client.Save9292RouteAsync(new TransitRouteInput
            {
                Id = plan.ReturnRouteId,
                Name = plan.ReturnRouteName,
                Person = plan.PersonEntity,
                From = destPlace,
                To = homePlace,
                Timing = liveReturn ? "now" : "departure",
                TimeEntity = liveReturn ? null : $"input_datetime.afspraak_eind_{plan.OwnerKey}",
                TimeOffset = liveReturn ? null : 0
            }, cancellationToken);
            SaveRouteSignature(plan.ReturnRouteId, retSig, "9292");
            Logger.LogInformation("Created 9292 return route '{Name}' ({Timing})", plan.ReturnRouteName, liveReturn ? "now" : "departure");
        }
    }

    private static string ReturnSignature(AppointmentPlan plan, bool liveNow) =>
        $"{plan.DestinationLabel}|{plan.PersonEntity}|{plan.ReturnRouteName}|{(liveNow ? "now" : "departure")}";

    private async Task<TransitPlaceInput?> ResolveHomeTransitPlaceAsync(IReadOnlyList<TransitSavedRoute> transitRoutes, CancellationToken cancellationToken)
    {
        if (_cachedHomePlace is not null) return _cachedHomePlace;

        var fromExisting = transitRoutes.FirstOrDefault(r =>
            !string.IsNullOrEmpty(r.From) &&
            ((r.FromLabel ?? "").StartsWith("Thuis", StringComparison.OrdinalIgnoreCase)
             || (r.FromLabel ?? "").StartsWith("Huis", StringComparison.OrdinalIgnoreCase)
             || r.Name.StartsWith("Thuis", StringComparison.OrdinalIgnoreCase)
             || r.Name.StartsWith("Huis", StringComparison.OrdinalIgnoreCase)));
        if (fromExisting is not null)
        {
            _cachedHomePlace = new TransitPlaceInput(fromExisting.From!, fromExisting.FromLabel ?? fromExisting.From!, fromExisting.FromLatLong);
            return _cachedHomePlace;
        }

        var homeState = HaContext.GetState(HomeZone);
        if (homeState?.AttributesJson is { ValueKind: JsonValueKind.Object } attrs
            && Number(attrs, "latitude") is { } lat
            && Number(attrs, "longitude") is { } lon)
        {
            var address = await _client.ReverseGeocodeAsync(lat, lon, cancellationToken);
            if (!string.IsNullOrWhiteSpace(address))
            {
                var found = await _client.Search9292LocationsAsync(address, cancellationToken);
                if (found.Count > 0)
                {
                    _cachedHomePlace = new TransitPlaceInput(found[0].Id, found[0].Label, found[0].LatLong);
                    return _cachedHomePlace;
                }
            }
        }

        return null;
    }

    private async Task<TransitPlaceInput?> ResolveDestinationTransitPlaceAsync(AppointmentPlan plan, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(plan.Address))
        {
            var byAddress = await _client.Search9292LocationsAsync(plan.Address, cancellationToken);
            if (byAddress.Count > 0)
                return new TransitPlaceInput(byAddress[0].Id, byAddress[0].Label, byAddress[0].LatLong);
        }

        if (!string.IsNullOrWhiteSpace(plan.VenueQuery))
        {
            var byVenue = await _client.Search9292LocationsAsync(plan.VenueQuery, cancellationToken);
            if (byVenue.Count > 0)
                return new TransitPlaceInput(byVenue[0].Id, byVenue[0].Label, byVenue[0].LatLong);
        }

        return null;
    }

    private void UpdateTimeHelpers(AppointmentPlan plan)
    {
        SetDateTimeIfExists($"input_datetime.afspraak_tijd_{plan.OwnerKey}", Extensions.SchedulerExtensions.ToDutchTime(plan.Start).DateTime);
        SetDateTimeIfExists($"input_datetime.afspraak_eind_{plan.OwnerKey}", Extensions.SchedulerExtensions.ToDutchTime(plan.End).DateTime);
    }

    private void SetDateTimeIfExists(string entityId, DateTime localClock)
    {
        if (HaContext.GetState(entityId) is null) return;
        var text = localClock.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        if (HaContext.GetState(entityId)?.State == text) return;
        HaContext.CallService("input_datetime", "set_datetime", ServiceTarget.FromEntity(entityId), new { datetime = text });
    }

    /// <summary>Evaluates and publishes <c>sensor.afspraak_vertrek_{owner}</c> for each owner.</summary>
    public void RefreshAlerts()
    {
        try
        {
            lock (_alertLock)
            {
                var now = Scheduler.Now;
                var storeChanged = false;

                foreach (var ownerKey in OwnerKeys)
                {
                    if (!_active.TryGetValue(ownerKey, out var plan))
                    {
                        if (_store.ShownAlertKeys.Remove(ownerKey)) storeChanged = true;
                        PublishSensor(ownerKey, null, null, null);
                        continue;
                    }

                    var estimate = plan.Transport == AppointmentTransport.Car
                        ? ReadAnwbEstimate(plan.OutboundRouteId)
                        : ReadTransitEstimate(plan.OutboundRouteId);

                    var alreadyShown = _store.ShownAlertKeys.TryGetValue(ownerKey, out var shownKey) && shownKey == plan.Key;
                    var onTheWay = IsOwnerOnTheWay(ownerKey, now);
                    var decision = AppointmentRoutePlanner.EvaluateAlert(plan, estimate, now, alreadyShown, onTheWay);

                    if (decision.ClearLatch)
                    {
                        if (_store.ShownAlertKeys.Remove(ownerKey)) storeChanged = true;
                    }
                    else if (decision.ShouldShow && (!alreadyShown || shownKey != plan.Key))
                    {
                        _store.ShownAlertKeys[ownerKey] = plan.Key;
                        storeChanged = true;
                    }

                    PublishSensor(ownerKey, plan, estimate, decision);
                }

                if (storeChanged)
                    _storage.Save(StoreKey, _store);
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not update appointment departure alerts");
        }
    }

    private void PublishSensor(string ownerKey, AppointmentPlan? plan, AppointmentTravelEstimate? estimate, AppointmentAlertDecision? decision)
    {
        var sensor = SensorOf(ownerKey);
        if (!_entityManager.EntityExists(sensor)) return;

        var active = plan is not null && Scheduler.Now < plan.End;
        var state = decision is { ShouldShow: true } ? "melding" : "geen";
        var attributes = new
        {
            eigenaar = ownerKey,
            actief = active,
            route_heen_id = plan?.OutboundRouteId,
            route_terug_id = plan?.ReturnRouteId,
            afspraak = plan?.Title,
            adres = plan?.DestinationLabel,
            afspraak_tijd = plan is null ? null : Extensions.SchedulerExtensions.ToDutchTime(plan.Start).ToString("HH:mm", CultureInfo.InvariantCulture),
            afspraak_eind = plan is null ? null : Extensions.SchedulerExtensions.ToDutchTime(plan.End).ToString("HH:mm", CultureInfo.InvariantCulture),
            afspraak_start_iso = plan?.Start.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            afspraak_eind_iso = plan?.End.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            vertrek_tijd = decision?.DepartureAt is { } dep ? Extensions.SchedulerExtensions.ToDutchTime(dep).ToString("HH:mm", CultureInfo.InvariantCulture) : null,
            vervoer = plan?.Transport == AppointmentTransport.Train ? "ov" : plan is not null ? "auto" : null,
            reis_minuten = estimate is null ? (int?)null : (int)Math.Round(estimate.DurationMin),
            vertraging_minuten = estimate is null ? (int?)null : (int)Math.Round(estimate.DelayMin),
            marge_minuten = (int)AppointmentRoutePlanner.ArrivalMargin.TotalMinutes,
            route_sensor = estimate?.RouteSensorId,
            titel = decision?.Title,
            label = decision?.Label,
            icoon = decision?.Icon ?? "mdi:car-clock",
            kleur = decision?.Color ?? "122, 162, 255",
            pulse = decision?.Pulse ?? false
        };

        var payload = $"{state}|{JsonSerializer.Serialize(attributes)}";
        if (_published.TryGetValue(sensor, out var previous) && previous == payload) return;
        _published[sensor] = payload;
        _entityManager.SetState(sensor, state, attributes);
    }

    private AppointmentTravelEstimate? ReadAnwbEstimate(string routeId)
    {
        string? routeSensorId = null;
        double? durationMin = null;
        double delayMin = 0;
        DateTimeOffset? arrival = null;

        foreach (var entity in HaContext.GetAllEntities().Where(e => e.EntityId.StartsWith("sensor.anwb_route_", StringComparison.Ordinal)))
        {
            if (entity.EntityState?.AttributesJson is not { ValueKind: JsonValueKind.Object } attrs
                || Text(attrs, "route_id") != routeId) continue;

            var id = entity.EntityId;
            if (id.EndsWith("_route", StringComparison.Ordinal))
            {
                routeSensorId = id;
            }
            else if (id.EndsWith("_reistijd", StringComparison.Ordinal) || id.EndsWith("_travel_time", StringComparison.Ordinal))
            {
                if (double.TryParse(entity.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                    durationMin = d;
            }
            else if (id.EndsWith("_vertraging", StringComparison.Ordinal) || id.EndsWith("_delay", StringComparison.Ordinal))
            {
                if (double.TryParse(entity.State, NumberStyles.Float, CultureInfo.InvariantCulture, out var delay))
                    delayMin = delay;
            }
            else if (id.EndsWith("_aankomsttijd", StringComparison.Ordinal) || id.EndsWith("_arrival_time", StringComparison.Ordinal))
            {
                if (DateTimeOffset.TryParse(entity.State, CultureInfo.InvariantCulture, DateTimeStyles.None, out var arr))
                    arrival = arr;
            }
        }

        return durationMin is { } mins ? new AppointmentTravelEstimate(mins, delayMin, null, arrival, routeSensorId) : null;
    }

    private AppointmentTravelEstimate? ReadTransitEstimate(string routeId)
    {
        foreach (var entity in HaContext.GetAllEntities().Where(e =>
                     e.EntityId.StartsWith("sensor.9292_", StringComparison.Ordinal)
                     && e.EntityId.EndsWith("_lijnen", StringComparison.Ordinal)))
        {
            if (entity.EntityState?.AttributesJson is not { ValueKind: JsonValueKind.Object } attrs
                || Text(attrs, "route_id") != routeId) continue;

            if (!attrs.TryGetProperty("upcoming", out var upcoming) || upcoming.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var trip in upcoming.EnumerateArray())
            {
                if (trip.TryGetProperty("cancelled", out var cancelled) && cancelled.ValueKind == JsonValueKind.True) continue;
                if (!DateTimeOffset.TryParse(Text(trip, "departure_actual"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dep)) continue;
                DateTimeOffset? arr = DateTimeOffset.TryParse(Text(trip, "arrival"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var a) ? a : null;
                var duration = Number(trip, "duration_min") ?? (arr is not null ? Math.Max(0, (arr.Value - dep).TotalMinutes) : 0);
                var delay = Number(trip, "delay_min") ?? 0;
                var lines = entity.State is not (null or "unknown" or "unavailable") ? entity.State : null;
                return new AppointmentTravelEstimate(duration, delay, dep, arr, entity.EntityId, lines);
            }
        }

        return null;
    }

    private async Task EnsureSensorsAsync()
    {
        try
        {
            foreach (var ownerKey in OwnerKeys)
            {
                var sensor = SensorOf(ownerKey);
                if (!_entityManager.EntityExists(sensor))
                    await _entityManager.CreateAsync(sensor, new EntityCreationOptions { Name = $"Afspraak vertrek {ownerKey}", Icon = "mdi:calendar-clock" });
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not create appointment departure sensors");
        }
    }

    private bool IsOwnerOnTheWay(string ownerKey, DateTimeOffset now) => ownerKey switch
    {
        "vincent" => IsPersonOnTheWay("vincent", now),
        "carleen" => IsPersonOnTheWay("carleen", now),
        "samen" => Entities.InputBoolean.Away.IsOn()
                   || IsPersonOnTheWay("vincent", now)
                   || LiveTripActive("carleen"),
        _ => false
    };

    private bool IsPersonOnTheWay(string person, DateTimeOffset now)
    {
        if (HaContext.GetState($"input_boolean.away{person}")?.State == "on") return true;
        if (LiveTripActive(person)) return true;
        if (person == "vincent" && Vincent.IsDriving) return true;
        return _leftHomeAt.TryGetValue(person, out var since) && now - since >= OnTheWayMinAway;
    }

    private bool IsAway(string ownerKey) => ownerKey switch
    {
        "vincent" => Entities.InputBoolean.Awayvincent.IsOn(),
        "carleen" => Entities.InputBoolean.Awaycarleen.IsOn(),
        "samen" => Entities.InputBoolean.Awayvincent.IsOn() || Entities.InputBoolean.Awaycarleen.IsOn(),
        _ => false
    };

    private bool LiveTripActive(string person) =>
        HaContext.GetState($"sensor.reis_live_{person}")?.State is "trein" or "auto";

    private void SeedLeftHomeTimes()
    {
        TrackLeftHome("person.vincent_maarschalkerweerd", Entities.Person.VincentMaarschalkerweerd.State);
        TrackLeftHome("person.carleen", Entities.Person.Carleen.State);
    }

    private void TrackLeftHome(string entityId, string? state)
    {
        var person = entityId switch
        {
            "person.vincent_maarschalkerweerd" => "vincent",
            "person.carleen" => "carleen",
            _ => null
        };
        if (person is null) return;

        if (string.Equals(state, "home", StringComparison.OrdinalIgnoreCase))
            _leftHomeAt.Remove(person);
        else if (!string.IsNullOrEmpty(state) && state is not ("unknown" or "unavailable") && !_leftHomeAt.ContainsKey(person))
            _leftHomeAt[person] = Scheduler.Now;
    }

    private static bool IsRelevantChange(string entityId) =>
        entityId.StartsWith("sensor.anwb_route_", StringComparison.Ordinal)
        || entityId.StartsWith("sensor.9292_", StringComparison.Ordinal)
        || entityId.StartsWith("input_boolean.away", StringComparison.Ordinal)
        || entityId.StartsWith("sensor.reis_live_", StringComparison.Ordinal)
        || entityId is "person.vincent_maarschalkerweerd" or "person.carleen" or "binary_sensor.vincent_phone_android_auto";

    private void SaveRouteSignature(string routeId, string signature, string type)
    {
        lock (_alertLock)
        {
            _store.CreatedRouteSignatures[routeId] = signature;
            _store.RouteTypes[routeId] = type;
            _storage.Save(StoreKey, _store);
        }
    }

    private void QueueCleanupAndRemoveRouteFromStore(string routeId, IReadOnlyCollection<string> entityIds)
    {
        lock (_alertLock)
        {
            var changed = _store.CreatedRouteSignatures.Remove(routeId)
                          | _store.RouteTypes.Remove(routeId)
                          | _store.RouteEntityIds.Remove(routeId);

            foreach (var entityId in entityIds)
                changed |= _store.PendingStatisticsCleanup.Add(entityId);

            if (changed) _storage.Save(StoreKey, _store);
        }
    }

    private static string? Text(JsonElement attributes, string name) =>
        attributes.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? Number(JsonElement attributes, string name) =>
        attributes.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _syncGate.Dispose();
        base.Dispose(disposing);
    }
}
