using Automation.Models.Integrations;
using Automation.Models.Traffic;

namespace Automation.Interfaces;

/// <summary>
/// Geocodes appointment addresses, manages dynamic ANWB File and 9292 OV routes,
/// and cleans up orphaned recorder statistics in Home Assistant.
/// </summary>
public interface IAppointmentRouteClient
{
    Task<(double Lat, double Lon)?> GeocodeAddressAsync(string address, CancellationToken cancellationToken = default);
    Task<string?> ReverseGeocodeAsync(double latitude, double longitude, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AnwbSavedRoute>> ListAnwbRoutesAsync(CancellationToken cancellationToken = default);
    Task SaveAnwbRouteAsync(AnwbRouteInput route, CancellationToken cancellationToken = default);
    Task DeleteAnwbRouteAsync(string routeId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TransitSavedRoute>> List9292RoutesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TransitLocation>> Search9292LocationsAsync(string query, CancellationToken cancellationToken = default);
    Task Save9292RouteAsync(TransitRouteInput route, CancellationToken cancellationToken = default);
    Task Delete9292RouteAsync(string routeId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EntityRegistryEntry>> ListEntityRegistryAsync(CancellationToken cancellationToken = default);
    Task ClearStatisticsAsync(IReadOnlyCollection<string> statisticIds, CancellationToken cancellationToken = default);
}
