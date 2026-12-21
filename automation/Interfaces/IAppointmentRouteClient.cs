using Automation.Models.Traffic;

namespace Automation.Interfaces;

/// <summary>
/// Geocodes appointment addresses and manages dynamic ANWB File and 9292 OV routes in Home Assistant.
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
}
