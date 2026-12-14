using System.Globalization;

namespace Automation.Helpers;

/// <summary>
/// Whether the calendar says a person cannot be on their way home yet: they are at an appointment that is not over, or at the office
/// until their time to leave. Someone who is seen coming closer to home at car speed then is not coming home (they drive somewhere else).
/// </summary>
public static class TripPlausibility
{
    /// <summary>Home is expected from this long before the end of the appointment or the time to leave the office.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(15);

    /// <param name="appointment">The appointment of today or later as "start|end|title" ("yyyy-MM-dd HH:mm", Dutch time), or empty.</param>
    /// <param name="officeLeave">When they can leave the office on their next office day ("yyyy-MM-dd HH:mm:ss", Dutch time), or empty.</param>
    /// <param name="now">The moment to judge.</param>
    public static bool IsExpectedAway(string? appointment, string? officeLeave, DateTimeOffset now) =>
        AtAppointment(appointment, now) || AtOffice(officeLeave, now);

    private static bool AtAppointment(string? appointment, DateTimeOffset now)
    {
        var parts = (appointment ?? "").Split('|');
        return parts.Length >= 2 && Dutch(parts[0]) is { } start && Dutch(parts[1]) is { } end &&
               start <= now && now < end - Margin;
    }

    private static bool AtOffice(string? officeLeave, DateTimeOffset now) =>
        Dutch(officeLeave) is { } leave && Extensions.SchedulerExtensions.ToDutchTime(leave).Date == Extensions.SchedulerExtensions.ToDutchTime(now).Date &&
        now < leave - Margin;

    private static DateTimeOffset? Dutch(string? clock)
    {
        if (!DateTime.TryParse(clock, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return null;
        return new DateTimeOffset(local, Extensions.SchedulerExtensions.DutchTimeZone.GetUtcOffset(local));
    }
}
