using System.Text.Json.Serialization;

namespace Automation.Models.Energy;

/// <summary>
/// Persisted cumulative water cost state so restarts and missed days do not lose or double-count costs.
/// </summary>
public class WaterCostState
{
    /// <summary>Last observed cumulative reading of <c>sensor.watermeter_total_water_usage</c> in m³.</summary>
    public double? LastMeterM3 { get; set; }

    /// <summary>Last Dutch calendar date (<c>yyyy-MM-dd</c>) for which the daily fixed fee was added.</summary>
    public string? LastFixedFeeDate { get; set; }

    /// <summary>Cumulative water consumption counted since tracking started, in m³.</summary>
    public double UsageM3 { get; set; }

    /// <summary>Cumulative variable water costs (drinking water + BoL) in EUR.</summary>
    public double UsageCost { get; set; }

    /// <summary>Cumulative fixed capacity fee (vastrecht) in EUR.</summary>
    public double FixedFeeCost { get; set; }

    /// <summary>Last fallback year for which a missing-tariff warning was already sent.</summary>
    public int? LastWarnedFallbackYear { get; set; }

    /// <summary>Total cumulative water cost in EUR.</summary>
    [JsonIgnore]
    public double TotalCost => UsageCost + FixedFeeCost;
}
