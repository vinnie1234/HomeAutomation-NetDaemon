using System.Net.Http;
using System.Net.Http.Json;
using System.Reactive.Concurrency;
using System.Text.Json;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Models.System;
using Microsoft.Extensions.Options;
using NetDaemon.Client;

namespace Automation.apps.General.System;

/// <summary>
/// Fetches live WiFi network credentials and status (<c>Het Kraaiennest</c> and <c>Beunhazen</c>) from the
/// ASUS Router Studio add-on and publishes them to <c>sensor.wifi_netwerken</c> for the dashboard QR cards.
/// <para>
/// Refreshes on startup, every <see cref="RefreshInterval"/>, and immediately when
/// <c>input_button.wifi_vernieuwen</c> is pressed (when the user opens the WiFi button on the dashboard).
/// </para>
/// </summary>
[NetDaemonApp(Id = nameof(WifiNetworks))]
public class WifiNetworks : BaseApp
{
    public const string SensorId = "sensor.wifi_netwerken";
    public const string RefreshButton = "input_button.wifi_vernieuwen";
    private const string StorageKey = "WifiNetworks";

    /// <summary>How often the sensor refreshes in the background.</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(10);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IHomeAssistantRunner _runner;
    private readonly IDataRepository _storage;
    private readonly IEntityManager _entityManager;
    private readonly AppConfig _config;
    private readonly string? _localHaBaseUrl;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IReadOnlyList<DashboardWifiNetwork> _networks;
    private DateTimeOffset? _updatedAt;
    private string? _lastError;
    private string? _cachedBaseUrl;
    private string? _ingressSession;

    public WifiNetworks(
        IHaContext ha,
        ILogger<WifiNetworks> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config,
        IHttpClientFactory httpClientFactory,
        IHomeAssistantRunner runner,
        IDataRepository storage,
        IEntityManager entityManager,
        IOptions<HomeAssistantConnectionOptions>? haConnection = null)
        : base(ha, logger, notify, scheduler, config)
    {
        _config = config.Value;
        _httpClientFactory = httpClientFactory;
        _runner = runner;
        _storage = storage;
        _entityManager = entityManager;
        _localHaBaseUrl = FormatLocalHaUrl(haConnection?.Value);
        _networks = _storage.Get<List<DashboardWifiNetwork>>(StorageKey) ?? [];

        // An input_button's state is the timestamp of its last press; ignore "unknown"/"unavailable" on startup
        new Entity(HaContext, RefreshButton).StateChanges()
            .Where(x => DateTimeOffset.TryParse(x.New?.State, out _))
            .Subscribe(_ => TriggerRefresh());

        Scheduler.SchedulePeriodic(RefreshInterval, TriggerRefresh);

        InitializeAndRefreshAsync().FireAndForget(Logger);
    }

    private void TriggerRefresh() => RefreshAsync().FireAndForget(Logger);

    /// <summary>Forces a single live refresh from ASUS Router Studio (used at startup, periodically and on button press).</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureSensorExistsAsync();

            var (snapshot, baseUrl, error) = await FetchSnapshotAsync(cancellationToken);
            if (snapshot is not null)
            {
                _cachedBaseUrl = baseUrl;
                _networks = WifiNetworkSelector.SelectTargetNetworks(snapshot.Wlans);
                _updatedAt = Scheduler.NowNl();
                _lastError = null;
                _storage.Save(StorageKey, _networks);
            }
            else
            {
                _lastError = error ?? "ASUS Router Studio is nu niet bereikbaar.";
                Logger.LogWarning("WiFi netwerken ophalen mislukt: {Error}", _lastError);
            }

            Publish();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Fout bij het verversen van de WiFi-netwerken");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task InitializeAndRefreshAsync()
    {
        await EnsureSensorExistsAsync();
        if (_networks.Count > 0) Publish();
        await RefreshAsync();
    }

    private async Task EnsureSensorExistsAsync()
    {
        try
        {
            if (!_entityManager.EntityExists(SensorId))
                await _entityManager.CreateAsync(SensorId, new EntityCreationOptions { Name = "WiFi netwerken", Icon = "mdi:wifi" });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "De sensor {SensorId} kon niet worden aangemaakt", SensorId);
        }
    }

    private async Task<(RouterStudioSnapshot? Snapshot, string? BaseUrl, string? Error)> FetchSnapshotAsync(
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(_cachedBaseUrl))
        {
            var cachedResult = await TryBaseUrlAsync(_cachedBaseUrl, cancellationToken);
            if (cachedResult.Snapshot is not null)
                return (cachedResult.Snapshot, _cachedBaseUrl, null);
            _cachedBaseUrl = null;
            _ingressSession = null;
        }

        var candidates = await GetCandidateUrlsAsync(cancellationToken);
        if (candidates.Count == 0)
            return (null, null, "Geen adres gevonden voor ASUS Router Studio.");

        if (candidates.Any(IsIngressUrl) && string.IsNullOrEmpty(_ingressSession))
            _ingressSession = await CreateIngressSessionAsync(cancellationToken);

        string? lastFailure = null;
        foreach (var baseUrl in candidates)
        {
            var result = await TryBaseUrlAsync(baseUrl, cancellationToken);
            if (result.Snapshot is not null)
                return (result.Snapshot, baseUrl, null);
            if (result.Error is not null) lastFailure = result.Error;
        }

        _cachedBaseUrl = null;
        _ingressSession = null;
        return (null, null, lastFailure ?? "ASUS Router Studio reageert niet.");
    }

    private async Task<(RouterStudioSnapshot? Snapshot, string? Error)> TryBaseUrlAsync(
        string baseUrl,
        CancellationToken cancellationToken)
    {
        using var client = _httpClientFactory.CreateClient(nameof(WifiNetworks));
        client.Timeout = HttpTimeout;

        var isIngress = IsIngressUrl(baseUrl);
        var session = isIngress ? _ingressSession : null;
        // ASUS Router Studio already polls WLANs every few seconds; /api/snapshot returns immediately without stalling on heavy SSH
        var snapshotUrl = $"{baseUrl}/api/snapshot";
        string? error = null;
        var (snapshot, unauthorized) = await TryGetSnapshotAsync(client, snapshotUrl, session, msg => error = msg, cancellationToken);
        if (isIngress && unauthorized)
        {
            _ingressSession = await CreateIngressSessionAsync(cancellationToken);
            if (!string.IsNullOrEmpty(_ingressSession))
                (snapshot, _) = await TryGetSnapshotAsync(client, snapshotUrl, _ingressSession, msg => error = msg, cancellationToken);
        }

        if (snapshot is null && error is not null)
            Logger.LogDebug("WiFi bron {Url} niet gelukt: {Reason}", snapshotUrl, error);

        return (snapshot, error);
    }

    private static bool IsIngressUrl(string url) =>
        url.Contains("/api/hassio_ingress/", StringComparison.OrdinalIgnoreCase);

    private static async Task<(RouterStudioSnapshot? Snapshot, bool Unauthorized)> TryGetSnapshotAsync(
        HttpClient client,
        string url,
        string? ingressSession,
        Action<string> onError,
        CancellationToken cancellationToken)
    {
        try
        {
            using var perRequest = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            perRequest.CancelAfter(HttpTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(ingressSession))
                request.Headers.TryAddWithoutValidation("Cookie", $"ingress_session={ingressSession}");

            using var response = await client.SendAsync(request, perRequest.Token);
            if (!response.IsSuccessStatusCode)
            {
                onError($"HTTP {(int)response.StatusCode} van {url}");
                return (null, (int)response.StatusCode is 401 or 403);
            }

            return (await response.Content.ReadFromJsonAsync<RouterStudioSnapshot>(cancellationToken: perRequest.Token), false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            onError($"Time-out na {(int)HttpTimeout.TotalSeconds}s bij {url}");
            return (null, false);
        }
        catch (Exception ex)
        {
            onError(ex.Message);
            return (null, false);
        }
    }

    private async Task<string?> CreateIngressSessionAsync(CancellationToken cancellationToken)
    {
        if (_runner.CurrentConnection is { } connection)
        {
            try
            {
                var raw = await connection.SendCommandAndReturnResponseAsync<SupervisorApiCommand, JsonElement>(
                    new SupervisorApiCommand("/ingress/session", method: "post", data: new { }), cancellationToken);
                var session = WifiNetworkSelector.ParseIngressSession(raw);
                if (!string.IsNullOrEmpty(session)) return session;
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "WebSocket /ingress/session niet beschikbaar");
            }
        }

        var supJson = await CallSupervisorHttpAsync(HttpMethod.Post, "/ingress/session", cancellationToken);
        return supJson is { } doc ? WifiNetworkSelector.ParseIngressSession(doc) : null;
    }

    private async Task<IReadOnlyList<string>> GetCandidateUrlsAsync(CancellationToken cancellationToken)
    {
        var discovered = await DiscoverRouterStudioAddonAsync(cancellationToken);
        var built = WifiNetworkSelector.BuildCandidateBaseUrls(
            _config.RouterStudioUrl,
            discovered,
            _config.BaseUrlHomeAssistant,
            localHaBaseUrl: _localHaBaseUrl);
        if (string.IsNullOrEmpty(_cachedBaseUrl)) return built;

        // Try last working URL first to avoid probing Supervisor-unreachable aliases every press
        return [_cachedBaseUrl, .. built.Where(u => !u.Equals(_cachedBaseUrl, StringComparison.OrdinalIgnoreCase))];
    }

    private static string? FormatLocalHaUrl(HomeAssistantConnectionOptions? opts)
    {
        if (opts is null || string.IsNullOrWhiteSpace(opts.Host)) return null;
        var scheme = opts.Ssl ? "https" : "http";
        return $"{scheme}://{opts.Host.Trim()}:{opts.EffectivePort}";
    }

    private async Task<SupervisorAddonInfo?> DiscoverRouterStudioAddonAsync(CancellationToken cancellationToken)
    {
        if (_runner.CurrentConnection is { } connection)
        {
            try
            {
                var addonsRaw = await connection.SendCommandAndReturnResponseAsync<SupervisorApiCommand, JsonElement>(
                    new SupervisorApiCommand("/addons"), cancellationToken);
                var addons = WifiNetworkSelector.ParseAddonList(addonsRaw);
                var match = WifiNetworkSelector.FindRouterStudioAddon(addons);
                if (match is not null)
                {
                    var infoRaw = await connection.SendCommandAndReturnResponseAsync<SupervisorApiCommand, JsonElement>(
                        new SupervisorApiCommand($"/addons/{match.Slug}/info"), cancellationToken);
                    var info = WifiNetworkSelector.ParseAddonInfo(infoRaw);
                    if (info is not null) return info;
                }
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "WebSocket supervisor/api /addons niet toegestaan, probeer Supervisor HTTP");
            }
        }

        var supAddons = await CallSupervisorHttpAsync(HttpMethod.Get, "/addons", cancellationToken);
        if (supAddons is not { } addonsDoc) return null;

        var list = WifiNetworkSelector.ParseAddonList(addonsDoc);
        var found = WifiNetworkSelector.FindRouterStudioAddon(list);
        if (found is null) return null;

        var supInfo = await CallSupervisorHttpAsync(HttpMethod.Get, $"/addons/{found.Slug}/info", cancellationToken);
        return supInfo is { } infoDoc ? WifiNetworkSelector.ParseAddonInfo(infoDoc) : null;
    }

    private async Task<JsonElement?> CallSupervisorHttpAsync(HttpMethod method, string endpoint, CancellationToken cancellationToken)
    {
        var token = Environment.GetEnvironmentVariable("SUPERVISOR_TOKEN");
        if (string.IsNullOrWhiteSpace(token)) return null;

        try
        {
            using var client = _httpClientFactory.CreateClient(nameof(WifiNetworks));
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            using var req = new HttpRequestMessage(method, $"http://supervisor{endpoint}");
            req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
            if (method == HttpMethod.Post)
                req.Content = new StringContent("{}", global::System.Text.Encoding.UTF8, "application/json");
            using var resp = await client.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                Logger.LogDebug("Supervisor HTTP {Endpoint} gaf {Status}", endpoint, (int)resp.StatusCode);
                return null;
            }
            return await resp.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cts.Token);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Supervisor HTTP {Endpoint} niet bereikbaar", endpoint);
            return null;
        }
    }

    private void Publish()
    {
        var state = _networks.Count > 0
            ? "beschikbaar"
            : _lastError is null ? "leeg" : "niet_beschikbaar";

        _entityManager.SetState(SensorId, state, new
        {
            netwerken = _networks.Select(n => new
            {
                id = n.Id,
                naam = n.Naam,
                ssid = n.Ssid,
                wachtwoord = n.Wachtwoord,
                beveiliging = n.Beveiliging,
                qr_type = n.QrType,
                gast = n.Gast,
                aan = n.Aan,
                verborgen = n.Verborgen,
                banden = n.Banden,
                apparaten = n.Apparaten
            }).ToArray(),
            bijgewerkt = _updatedAt?.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"),
            bron = "ASUS Router Studio",
            fout = _lastError
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _gate.Dispose();
        base.Dispose(disposing);
    }
}
