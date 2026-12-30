using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Integrations;
using Automation.Models.Traffic;
using NetDaemon.Client;

namespace Automation.Core;

/// <summary>
/// Geocodes Dutch and international addresses via PDOK Locatieserver (with Nominatim fallback)
/// and manages dynamic ANWB File / 9292 OV routes via Home Assistant WebSocket commands.
/// </summary>
public class AppointmentRouteClient(
    IHttpClientFactory httpClientFactory,
    IHomeAssistantRunner runner,
    ILogger<AppointmentRouteClient> logger) : IAppointmentRouteClient
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly ConcurrentDictionary<string, (double Lat, double Lon)> _geocodeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyList<TransitLocation>> _locationCache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<(double Lat, double Lon)?> GeocodeAddressAsync(string address, CancellationToken cancellationToken = default)
    {
        var key = address.Trim();
        if (string.IsNullOrEmpty(key)) return null;
        if (_geocodeCache.TryGetValue(key, out var cached)) return cached;

        var pdok = await GeocodeViaPdokAsync(key, cancellationToken);
        if (pdok is { } coords)
        {
            _geocodeCache[key] = coords;
            return coords;
        }

        var nominatim = await GeocodeViaNominatimAsync(key, cancellationToken);
        if (nominatim is { } nomCoords)
        {
            _geocodeCache[key] = nomCoords;
            return nomCoords;
        }

        return null;
    }

    public async Task<string?> ReverseGeocodeAsync(double latitude, double longitude, CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = httpClientFactory.CreateClient(nameof(AppointmentRouteClient));
            client.Timeout = Timeout;
            var url = $"https://api.pdok.nl/bzk/locatieserver/search/v3_1/reverse?lat={latitude.ToString(CultureInfo.InvariantCulture)}&lon={longitude.ToString(CultureInfo.InvariantCulture)}&type=adres&rows=1&fl=weergavenaam";
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (doc.RootElement.TryGetProperty("response", out var resp)
                && resp.TryGetProperty("docs", out var docs)
                && docs.ValueKind == JsonValueKind.Array
                && docs.GetArrayLength() > 0
                && docs[0].TryGetProperty("weergavenaam", out var name))
            {
                return name.GetString();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "PDOK reverse geocoding failed for {Lat}, {Lon}", latitude, longitude);
        }

        return null;
    }

    public Task<IReadOnlyList<AnwbSavedRoute>> ListAnwbRoutesAsync(CancellationToken cancellationToken = default) =>
        SendListAsync<ListAnwbRoutesCommand, AnwbSavedRoute>(new ListAnwbRoutesCommand(), cancellationToken);

    public Task SaveAnwbRouteAsync(AnwbRouteInput route, CancellationToken cancellationToken = default) =>
        SendSaveAsync(new SaveAnwbRouteCommand(route), cancellationToken);

    public Task DeleteAnwbRouteAsync(string routeId, CancellationToken cancellationToken = default) =>
        SendCommandAsync(new DeleteAnwbRouteCommand(routeId), cancellationToken);

    public Task<IReadOnlyList<TransitSavedRoute>> List9292RoutesAsync(CancellationToken cancellationToken = default) =>
        SendListAsync<List9292RoutesCommand, TransitSavedRoute>(new List9292RoutesCommand(), cancellationToken);

    public async Task<IReadOnlyList<TransitLocation>> Search9292LocationsAsync(string query, CancellationToken cancellationToken = default)
    {
        var key = query.Trim();
        if (string.IsNullOrEmpty(key)) return [];
        if (_locationCache.TryGetValue(key, out var cached)) return cached;

        var results = await SendListAsync<Search9292LocationsCommand, TransitLocation>(new Search9292LocationsCommand(key), cancellationToken);
        if (results.Count > 0) _locationCache[key] = results;
        return results;
    }

    public Task Save9292RouteAsync(TransitRouteInput route, CancellationToken cancellationToken = default) =>
        SendSaveAsync(new Save9292RouteCommand(route), cancellationToken);

    public Task Delete9292RouteAsync(string routeId, CancellationToken cancellationToken = default) =>
        SendCommandAsync(new Delete9292RouteCommand(routeId), cancellationToken);

    public Task<IReadOnlyList<EntityRegistryEntry>> ListEntityRegistryAsync(CancellationToken cancellationToken = default) =>
        SendListAsync<GetEntityRegistryCommand, EntityRegistryEntry>(new GetEntityRegistryCommand(), cancellationToken);

    public async Task ClearStatisticsAsync(IReadOnlyCollection<string> statisticIds, CancellationToken cancellationToken = default)
    {
        if (statisticIds.Count == 0) return;
        await SendCommandAsync(new ClearStatisticsCommand(statisticIds), cancellationToken);
    }

    private async Task<IReadOnlyList<TItem>> SendListAsync<TCommand, TItem>(TCommand command, CancellationToken cancellationToken)
        where TCommand : NetDaemon.Client.HomeAssistant.Model.CommandMessage
    {
        if (runner.CurrentConnection is not { } connection) return [];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Timeout);
        return await connection.SendCommandAndReturnResponseAsync<TCommand, List<TItem>>(command, cts.Token) ?? [];
    }

    private async Task SendSaveAsync<TCommand>(TCommand command, CancellationToken cancellationToken)
        where TCommand : NetDaemon.Client.HomeAssistant.Model.CommandMessage
    {
        if (runner.CurrentConnection is not { } connection)
            throw new InvalidOperationException("Not connected to Home Assistant");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Timeout);
        await connection.SendCommandAndReturnResponseAsync<TCommand, SaveRouteResult>(command, cts.Token);
    }

    private async Task SendCommandAsync<TCommand>(TCommand command, CancellationToken cancellationToken)
        where TCommand : NetDaemon.Client.HomeAssistant.Model.CommandMessage
    {
        if (runner.CurrentConnection is not { } connection)
            throw new InvalidOperationException("Not connected to Home Assistant");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Timeout);
        await connection.SendCommandAndReturnResponseAsync<TCommand, JsonElement?>(command, cts.Token);
    }

    private async Task<(double Lat, double Lon)?> GeocodeViaPdokAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            using var client = httpClientFactory.CreateClient(nameof(AppointmentRouteClient));
            client.Timeout = Timeout;
            var url = $"https://api.pdok.nl/bzk/locatieserver/search/v3_1/free?q={Uri.EscapeDataString(address)}&rows=1&fl=weergavenaam,centroide_ll";
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (doc.RootElement.TryGetProperty("response", out var resp)
                && resp.TryGetProperty("docs", out var docs)
                && docs.ValueKind == JsonValueKind.Array
                && docs.GetArrayLength() > 0
                && docs[0].TryGetProperty("centroide_ll", out var point))
            {
                return AppointmentRoutePlanner.ParsePdokPoint(point.GetString());
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "PDOK geocoding failed for '{Address}'", address);
        }

        return null;
    }

    private async Task<(double Lat, double Lon)?> GeocodeViaNominatimAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            using var client = httpClientFactory.CreateClient(nameof(AppointmentRouteClient));
            client.Timeout = Timeout;
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://nominatim.openstreetmap.org/search?q={Uri.EscapeDataString(address)}&format=json&limit=1");
            request.Headers.UserAgent.ParseAdd("HomeAutomation-NetDaemon/1.0");
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var first = doc.RootElement[0];
                if (first.TryGetProperty("lat", out var latEl) && first.TryGetProperty("lon", out var lonEl)
                    && double.TryParse(latEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                    && double.TryParse(lonEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
                {
                    return (lat, lon);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Nominatim geocoding failed for '{Address}'", address);
        }

        return null;
    }
}
