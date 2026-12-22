using System.Globalization;
using System.Text.RegularExpressions;
using Automation.Models.Messages;

namespace Automation.Helpers;

/// <summary>
/// Pure helper logic for dashboard messages and spoken house announcements: recipient normalization,
/// room-to-speaker mapping, expiry time calculation (defaulting to upcoming midnight), and sender resolution.
/// </summary>
public static partial class DashboardMessagePlanner
{
    public const string DefaultDurationLabel = "Tot middernacht";
    public const string WholeHouseRoomName = "Hele huis";

    /// <summary>Home Assistant user IDs used to identify who submitted a dashboard form or dismissed a message.</summary>
    public const string VincentUserId = "0d3e17e157c247858fd93001d40168c6";
    public const string CarleenUserId = "9514100788474b41a07a5e773d81bac2";

    public static readonly string[] DurationOptions =
    [
        DefaultDurationLabel,
        "15 minuten",
        "30 minuten",
        "1 uur",
        "2 uur",
        "4 uur",
        "8 uur",
        "24 uur",
        "2 dagen",
        "1 week"
    ];

    public static readonly IReadOnlyList<AnnouncementRoom> Rooms =
    [
        new(WholeHouseRoomName, "media_player.hele_huis", "hele_huis"),
        new("Woonkamer", "media_player.woonkamer", "woonkamer"),
        new("Keuken", "media_player.keuken_speaker_cast", "keuken"),
        new("Badkamer", "media_player.badkamer_speaker_cast", "badkamer"),
        new("Gang", "media_player.friends_speakers", "gang"),
        new("Slaapkamer", "media_player.hub_vincent", "slaapkamer")
    ];

    public static string NormalizeRecipient(string? raw)
    {
        var value = raw?.Trim().ToLowerInvariant() ?? "";
        return value switch
        {
            "vincent" or "v" => DashboardMessageRecipients.Vincent,
            "carleen" or "c" => DashboardMessageRecipients.Carleen,
            _ => DashboardMessageRecipients.General
        };
    }

    public static AnnouncementRoom ResolveRoom(string? raw)
    {
        var value = raw?.Trim().ToLowerInvariant() ?? "";
        if (value is "" or "overal" or "huis" or "hele huis" or "hele_huis" or "helehuis" or "algemeen")
            return Rooms[0];

        if (value is "hal" or "entree")
            return Rooms.First(r => r.Name == "Gang");

        return Rooms.FirstOrDefault(r =>
                   r.Name.Equals(value, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(r.PromptKey, value, StringComparison.OrdinalIgnoreCase))
               ?? Rooms[0];
    }

    /// <summary>Returns local midnight (00:00) at the end of <paramref name="now"/>'s calendar day.</summary>
    public static DateTimeOffset NextMidnight(DateTimeOffset now)
    {
        var midnightLocal = now.Date.AddDays(1);
        var offset = TimeZoneInfo.Local.GetUtcOffset(midnightLocal);
        return new DateTimeOffset(midnightLocal, offset);
    }

    /// <summary>
    /// Computes when a message should disappear. Without an explicit duration or end time,
    /// it expires at midnight (00:00) at the end of the current day.
    /// </summary>
    public static DateTimeOffset ComputeExpiresAt(string? durationOrEndTime, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(durationOrEndTime))
            return NextMidnight(now);

        var trimmed = durationOrEndTime.Trim();
        var lower = trimmed.ToLowerInvariant();
        if (lower is "tot middernacht" or "middernacht" or "vandaag" or "geen" or "null")
            return NextMidnight(now);

        var relativeMatch = RelativeDurationRegex().Match(lower);
        if (relativeMatch.Success && double.TryParse(relativeMatch.Groups["amount"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var amount) && amount > 0)
        {
            var unit = relativeMatch.Groups["unit"].Value;
            return unit[0] switch
            {
                'm' => now.AddMinutes(amount),
                'u' or 'h' => now.AddHours(amount),
                'd' => now.AddDays(amount),
                'w' => now.AddDays(amount * 7),
                _ => NextMidnight(now)
            };
        }

        // Exact date+time such as "2026-12-22 14:30" or ISO timestamp
        if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedFull)
            && trimmed.Contains('-'))
        {
            return parsedFull > now ? parsedFull : NextMidnight(now);
        }

        var tomorrow = lower.Contains("morgen");
        var timeMatch = TimeOfDayRegex().Match(lower);
        if (timeMatch.Success
            && int.TryParse(timeMatch.Groups["hour"].Value, out var hour)
            && hour is >= 0 and <= 23)
        {
            var minute = timeMatch.Groups["min"].Success && int.TryParse(timeMatch.Groups["min"].Value, out var m) && m is >= 0 and <= 59
                ? m
                : 0;
            var baseDate = tomorrow ? now.Date.AddDays(1) : now.Date;
            var candidateLocal = baseDate.AddHours(hour).AddMinutes(minute);
            var candidate = new DateTimeOffset(candidateLocal, TimeZoneInfo.Local.GetUtcOffset(candidateLocal));
            if (!tomorrow && candidate <= now)
            {
                var nextDayLocal = candidateLocal.AddDays(1);
                candidate = new DateTimeOffset(nextDayLocal, TimeZoneInfo.Local.GetUtcOffset(nextDayLocal));
            }
            return candidate;
        }

        return NextMidnight(now);
    }

    public static string ResolveUserName(string? userId, string? fallback = null)
    {
        if (string.Equals(userId, VincentUserId, StringComparison.OrdinalIgnoreCase))
            return "Vincent";
        if (string.Equals(userId, CarleenUserId, StringComparison.OrdinalIgnoreCase))
            return "Carleen";

        var cleaned = fallback?.Trim();
        return string.IsNullOrEmpty(cleaned) || cleaned is "unknown" or "unavailable"
            ? "Onbekend"
            : cleaned;
    }

    public static string BuildSpokenText(string? sender, string text)
    {
        var cleanText = text.Trim();
        if (string.IsNullOrWhiteSpace(sender) || sender == "Onbekend")
            return cleanText;

        if (cleanText.StartsWith($"{sender}:", StringComparison.OrdinalIgnoreCase)
            || cleanText.StartsWith($"{sender} zegt", StringComparison.OrdinalIgnoreCase))
            return cleanText;

        return $"{sender} zegt: {cleanText}";
    }

    public static string FormatTimestampShort(DateTimeOffset value, DateTimeOffset now)
    {
        var nl = CultureInfo.GetCultureInfo("nl-NL");
        var time = value.ToString("HH:mm", nl);
        if (value.Date == now.Date) return time;
        if (value.Date == now.Date.AddDays(1)) return value.Hour == 0 && value.Minute == 0 ? "00:00 (vannacht)" : $"morgen {time}";
        return $"{value.ToString("ddd d MMM", nl)} {time}";
    }

    public static (string ColorRgb, string Icon) AccentForRecipient(string recipient) => recipient switch
    {
        DashboardMessageRecipients.Vincent => ("122, 162, 255", "mdi:message-badge-outline"),
        DashboardMessageRecipients.Carleen => ("244, 114, 182", "mdi:message-heart-outline"),
        _ => ("56, 189, 248", "mdi:message-text-outline")
    };

    [GeneratedRegex(@"^(?:voor\s+|gedurende\s+)?(?<amount>\d+(?:[.,]\d+)?)\s*(?<unit>minuten|minuut|min|uren|uur|u|h|dagen|dag|d|weken|week|w)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RelativeDurationRegex();

    [GeneratedRegex(@"(?:om\s+|tot\s+)?(?<hour>\d{1,2})(?::|\.|u|uur\s*)(?<min>\d{2})?(?:\s*uur)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex TimeOfDayRegex();
}
