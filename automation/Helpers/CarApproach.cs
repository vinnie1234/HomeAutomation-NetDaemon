using Automation.Models.Travel;

namespace Automation.Helpers;

/// <summary>
/// Whether someone is driving home, from how fast they come closer to home: a phone that gets closer at car speed, and is not in a train, is
/// in a car. Keeps the distances of the last minutes.
/// </summary>
public sealed class CarApproach
{
    /// <summary>Closer at this speed (km/h) or faster is a car: a bike or a walk is slower.</summary>
    public const double MinCarKmh = 25;

    /// <summary>A trip that is under way stays alive in a traffic jam: still closer to home, at least this fast (km/h).</summary>
    public const double JamKmh = 8;

    /// <summary>Faster than this is a measuring error: a location that jumps.</summary>
    public const double MaxCarKmh = 220;

    /// <summary>The speed is measured over a time this long at least (a location is not exact), and this long at most.</summary>
    private static readonly TimeSpan MinSpan = TimeSpan.FromSeconds(45);

    private static readonly TimeSpan MaxSpan = TimeSpan.FromMinutes(5);

    /// <summary>How fast a car gets somewhere over the roads when no route says so, in km/h, and how much longer the road is than a straight line.</summary>
    private const double AverageKmh = 60;

    private const double RoadFactor = 1.35;

    private readonly List<(DateTimeOffset At, double DistanceM)> _samples = [];
    private double _farthestM;

    /// <summary>The distance to home at the start of the trip: the farthest we saw.</summary>
    public double FarthestM => _farthestM;

    public void Add(DateTimeOffset now, double distanceM)
    {
        _samples.RemoveAll(s => now - s.At > MaxSpan);
        _samples.Add((now, distanceM));
        _farthestM = Math.Max(_farthestM, distanceM);
    }

    public void Reset()
    {
        _samples.Clear();
        _farthestM = 0;
    }

    /// <summary>How fast the person comes closer to home in km/h (negative: farther away); null while there are too few measurements.</summary>
    public double? ClosingKmh(DateTimeOffset now)
    {
        var oldest = _samples.Where(s => now - s.At >= MinSpan).OrderBy(s => s.At).FirstOrDefault();
        if (oldest == default || _samples.Count == 0) return null;
        var latest = _samples[^1];
        var seconds = (latest.At - oldest.At).TotalSeconds;
        return seconds <= 0 ? null : (oldest.DistanceM - latest.DistanceM) / seconds * 3.6;
    }

    public static bool IsCarSpeed(double? closingKmh) => closingKmh is >= MinCarKmh and <= MaxCarKmh;

    /// <summary>
    /// The ride from the straight-line distance: the road is longer than that, and the car drives at the given average speed
    /// (the speed of the ANWB route when that is known, else <see cref="AverageKmh"/>).
    /// </summary>
    public CarRide Estimate(DateTimeOffset now, double distanceM, double? routeKmh = null)
    {
        var km = distanceM / 1000 * RoadFactor;
        var speed = routeKmh is >= 30 and <= 110 ? routeKmh.Value : AverageKmh;
        return new CarRide(km, now + TimeSpan.FromHours(km / speed), PercentOf(distanceM));
    }

    /// <summary>How far the trip has come, from 0 to 100, from the farthest distance seen.</summary>
    public int? PercentOf(double distanceM) =>
        _farthestM <= 0 ? null : (int)Math.Round(Math.Clamp(1 - distanceM / _farthestM, 0, 1) * 100);

    /// <summary>The distance between two points in meters (haversine).</summary>
    public static double DistanceM(double lat1, double lng1, double lat2, double lng2)
    {
        const double earth = 6_371_000;
        static double Rad(double deg) => deg * Math.PI / 180;
        var h = Math.Pow(Math.Sin(Rad(lat2 - lat1) / 2), 2) +
                Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2)) * Math.Pow(Math.Sin(Rad(lng2 - lng1) / 2), 2);
        return 2 * earth * Math.Asin(Math.Sqrt(h));
    }
}
