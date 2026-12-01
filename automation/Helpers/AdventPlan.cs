using System.Globalization;
using Automation.Models.Advent;

namespace Automation.Helpers;

/// <summary>What the list of advent calendars asks of you right now.</summary>
public enum AdventStatus
{
    /// <summary>It is not the season (November and the advent), so the dashboard does not show the list at all.</summary>
    Off,

    /// <summary>There are no calendars in the list.</summary>
    Empty,

    /// <summary>It is November: the advent has not begun, so there is nothing to open yet.</summary>
    Waiting,

    /// <summary>Every calendar is opened today.</summary>
    Done,

    /// <summary>Some calendars are still to be opened, and it is not yet time to nag.</summary>
    Open,

    /// <summary>Some calendars are still to be opened today and it is evening: the dashboard shows an alert until midnight.</summary>
    Alert
}

/// <summary>
/// The rules of the advent list: when the advent is, when the dashboard starts to nag, what a link has to look like and what a calendar is called.
/// </summary>
public static class AdventPlan
{
    /// <summary>The last day of December with a door to open.</summary>
    public const int LastDay = 24;

    /// <summary>From this time of day (Dutch time) a calendar that is not opened yet is an alert, until midnight.</summary>
    public static readonly TimeSpan AlertFrom = new(21, 0, 0);

    /// <summary>The longest link the helper of the dashboard can hold (a Home Assistant state is at most 255 characters).</summary>
    public const int MaxUrlLength = 255;

    private const int MaxNameLength = 60;

    /// <summary>Whether there is a door to open on this day: 1 to 24 December.</summary>
    public static bool IsAdvent(DateOnly day) => day is { Month: 12, Day: <= LastDay };

    /// <summary>Whether the list is worth showing on this day: the advent and November before it, so calendars can be added in time.</summary>
    public static bool InSeason(DateOnly day) => day.Month == 11 || IsAdvent(day);

    /// <summary>
    /// Gets what the list asks right now.
    /// </summary>
    /// <param name="calendars">The calendars in the list.</param>
    /// <param name="now">The current Dutch date and time.</param>
    /// <returns>The status.</returns>
    public static AdventStatus StatusOf(IReadOnlyCollection<AdventCalendar> calendars, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        if (!InSeason(today)) return AdventStatus.Off;
        if (calendars.Count == 0) return AdventStatus.Empty;
        if (!IsAdvent(today)) return AdventStatus.Waiting;
        if (calendars.All(calendar => calendar.IsOpenedOn(today))) return AdventStatus.Done;
        return now.TimeOfDay >= AlertFrom ? AdventStatus.Alert : AdventStatus.Open;
    }

    /// <summary>
    /// Gets the word the sensor has as its state.
    /// </summary>
    /// <param name="status">The status.</param>
    /// <returns>The state, in Dutch like the other sensors.</returns>
    public static string StateOf(AdventStatus status) => status switch
    {
        AdventStatus.Off => "uit",
        AdventStatus.Empty => "leeg",
        AdventStatus.Waiting => "wacht",
        AdventStatus.Done => "klaar",
        AdventStatus.Open => "open",
        AdventStatus.Alert => "melding",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown advent status")
    };

    /// <summary>
    /// Makes a link of what was typed or pasted: "lego.com/advent" becomes "https://lego.com/advent".
    /// </summary>
    /// <param name="text">What was typed or pasted.</param>
    /// <returns>The link, or null when it is not a web address (no http or https, no domain, spaces, or too long for the helper).</returns>
    public static Uri? ParseUrl(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Any(char.IsWhiteSpace)) return null;
        if (!trimmed.Contains("://", StringComparison.Ordinal)) trimmed = $"https://{trimmed}";

        var valid = Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                    && uri.Host.Contains('.', StringComparison.Ordinal);
        return valid && uri!.AbsoluteUri.Length <= MaxUrlLength ? uri : null;
    }

    /// <summary>
    /// Gets the name of a calendar: what was typed, otherwise the site it is on ("https://www.lego.com/advent" is "Lego").
    /// </summary>
    /// <param name="typed">The name that was typed, if any.</param>
    /// <param name="url">The link, if there is one.</param>
    /// <returns>The name.</returns>
    /// <exception cref="ArgumentException">Neither a name nor a link was given: a calendar needs one of them.</exception>
    public static string NameOf(string? typed, Uri? url)
    {
        var name = typed?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            if (url is null) throw new ArgumentException("A calendar needs a name or a link", nameof(typed));
            var labels = url.Host.Split('.');
            var site = labels.Length >= 2 ? labels[^2] : labels[0];
            name = CultureInfo.GetCultureInfo("nl-NL").TextInfo.ToTitleCase(site);
        }

        return name.Length > MaxNameLength ? name[..MaxNameLength].TrimEnd() : name;
    }

    /// <summary>
    /// Whether two links are the same calendar: the same address, whatever the case, and with or without the slash at the end.
    /// </summary>
    /// <param name="first">A link.</param>
    /// <param name="second">Another link.</param>
    /// <returns>True when they point to the same page.</returns>
    public static bool SameUrl(string first, string second) =>
        string.Equals(first.TrimEnd('/'), second.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a calendar is already in the list: one with the same link, or, for a calendar without a link, one without a link and with the same name.
    /// </summary>
    /// <param name="calendars">The calendars in the list.</param>
    /// <param name="name">The name of the new calendar.</param>
    /// <param name="url">The link of the new calendar, if it has one.</param>
    /// <returns>True when it is already there.</returns>
    public static bool IsAlreadyThere(IEnumerable<AdventCalendar> calendars, string name, Uri? url) =>
        url is not null
            ? calendars.Any(calendar => calendar.Url is not null && SameUrl(calendar.Url, url.AbsoluteUri))
            : calendars.Any(calendar => calendar.Url is null && string.Equals(calendar.Name, name, StringComparison.OrdinalIgnoreCase));
}
