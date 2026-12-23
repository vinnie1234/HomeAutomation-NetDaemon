namespace Automation.Configuration;

/// <summary>
/// Vitens consumer water tariffs per calendar year (including 9% VAT).
/// </summary>
public class WaterTariffConfiguration
{
    public List<WaterYearTariff> Tariffs { get; set; } =
    [
        new()
        {
            Year = 2026,
            DrinkingWaterPerM3 = 1.34,
            WaterTaxPerM3 = 0.477,
            AnnualFixedFee = 56.68
        },
        new()
        {
            Year = 2027,
            DrinkingWaterPerM3 = 1.38,
            WaterTaxPerM3 = 0.601,
            AnnualFixedFee = 58.53
        }
    ];

    /// <summary>
    /// Resolves the tariff for <paramref name="year"/>, falling back to the most recent prior year (or earliest available)
    /// when that year is not configured yet.
    /// </summary>
    public (WaterYearTariff Tariff, bool IsFallback) ResolveTariff(int year)
    {
        if (Tariffs.Count == 0)
            throw new InvalidOperationException("No water tariffs configured.");

        var exact = Tariffs.FirstOrDefault(t => t.Year == year);
        if (exact != null) return (exact, false);

        var prior = Tariffs.Where(t => t.Year <= year).OrderByDescending(t => t.Year).FirstOrDefault();
        return (prior ?? Tariffs.OrderBy(t => t.Year).First(), true);
    }
}

/// <summary>
/// Drinking water, water tax (BoL), and fixed annual capacity fee for a single year.
/// </summary>
public class WaterYearTariff
{
    public int Year { get; set; }
    public double DrinkingWaterPerM3 { get; set; }
    public double WaterTaxPerM3 { get; set; }
    public double AnnualFixedFee { get; set; }

    /// <summary>Combined variable price per m³ (drinking water + BoL).</summary>
    public double TotalPerM3 => DrinkingWaterPerM3 + WaterTaxPerM3;

    /// <summary>Fixed capacity fee distributed equally over the calendar days of <paramref name="year"/>.</summary>
    public double DailyFixedFee(int year) => AnnualFixedFee / (DateTime.IsLeapYear(year) ? 366.0 : 365.0);
}
