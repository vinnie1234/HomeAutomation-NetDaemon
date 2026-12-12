namespace Automation.Models;

/// <summary>
/// A live notification: a Live Activity on iOS, a Live Update on Android. It stays on the lock screen and is updated in place under its
/// <see cref="Tag"/>, with a progress bar, a countdown and a short text. The title is fixed once it is shown; the message is not.
/// </summary>
public sealed record LiveUpdate(string Tag, string Title, string Message)
{
    /// <summary>How far along the progress bar is, from 0 to 100. No bar when null.</summary>
    public int? Percent { get; init; }

    /// <summary>The moment a countdown runs to. No countdown when null or when it has passed.</summary>
    public DateTimeOffset? CountdownTo { get; init; }

    /// <summary>A few characters for the status bar and the Dynamic Island, such as a time.</summary>
    public string? ShortText { get; init; }

    /// <summary>A Material Design Icon, for example <c>mdi:train</c>.</summary>
    public string Icon { get; init; } = "mdi:train";

    /// <summary>The color of the icon and the progress bar, as a hex code.</summary>
    public string Color { get; init; } = LiveColors.Blue;

    /// <summary>Where a tap goes, a path of Home Assistant.</summary>
    public string? ClickAction { get; init; }
}

/// <summary>The colors of a live notification: calm blue, orange when something needs attention, green when it is almost over.</summary>
public static class LiveColors
{
    public const string Blue = "#1565C0";
    public const string Orange = "#EF6C00";
    public const string Green = "#2E7D32";
}
