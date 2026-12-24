using System.Globalization;
using Automation.Models.Persons;
using Automation.Models.Top2000;

namespace Automation.Helpers;

/// <summary>What the Top 2000 asks of the dashboard right now.</summary>
public enum Top2000Status
{
    /// <summary>The Top 2000 is not near, so the dashboard shows nothing of it.</summary>
    Off,

    /// <summary>The Top 2000 is near or on: the dashboard shows what plays and the tracks we voted for.</summary>
    On,

    /// <summary>One of our tracks plays now or this hour: Home shows an alert.</summary>
    Alert
}

/// <summary>The moment the dashboard starts showing the Top 2000 and the last Dutch day it stays visible.</summary>
/// <param name="From">The first moment (two hours before the first track).</param>
/// <param name="Until">The last Dutch day (a day after the last track).</param>
public readonly record struct Top2000Window(DateTimeOffset From, DateOnly Until)
{
    /// <summary>Whether the Top 2000 is shown on the dashboard at this moment.</summary>
    public bool Contains(DateTimeOffset moment) => moment >= From && Top2000Plan.DayOf(moment) <= Until;

    /// <summary>Whether this Dutch day overlaps the window.</summary>
    public bool Contains(DateOnly day) => day >= Top2000Plan.DayOf(From) && day <= Until;
}

/// <summary>The alert on Home: what it says and the line under it.</summary>
/// <param name="Title">What it says.</param>
/// <param name="Label">The line under it.</param>
public sealed record Top2000Alert(string Title, string Label);

/// <summary>
/// The rules of the Top 2000 on the dashboard: from when until when it is shown, when one of our tracks is an alert, and the
/// message with the tracks of the day.
/// </summary>
public static class Top2000Plan
{
    /// <summary>
    /// How long before the first track the dashboard starts showing the Top 2000 (the list of 2026 starts on 25 December at 00:02, so it is shown from 24 December at 22:02).
    /// </summary>
    public static readonly TimeSpan BeforeStart = TimeSpan.FromHours(2);

    /// <summary>The days the dashboard keeps showing it after the last track (the number one), so after the broadcast and not after its start.</summary>
    public const int DaysAfter = 1;

    /// <summary>
    /// How long a track counts as "this hour" after its time: a few minutes is a song, and the radio can be late. After that the alert goes,
    /// also when the hour is not over.
    /// </summary>
    public static readonly TimeSpan TrackLength = TimeSpan.FromMinutes(6);

    /// <summary>
    /// Gets when the dashboard shows the Top 2000.
    /// </summary>
    /// <param name="firstTrackAt">When the first track of the edition is on the radio.</param>
    /// <param name="lastTrackAt">When the last track of the edition is on the radio.</param>
    /// <returns>The window, or null when the list has no times (it is not published yet).</returns>
    public static Top2000Window? WindowOf(DateTimeOffset? firstTrackAt, DateTimeOffset? lastTrackAt) =>
        firstTrackAt is { } first && lastTrackAt is { } last
            ? new Top2000Window(ToDutch(first) - BeforeStart, DayOf(last).AddDays(DaysAfter))
            : null;

    /// <summary>
    /// Gets whether the Top 2000 is on the radio now: from the first track until the last one is over. The dashboard shows it earlier than
    /// this (see <see cref="WindowOf"/>), but NPO Radio 2 only plays it during the broadcast.
    /// </summary>
    /// <param name="firstTrackAt">When the first track of the edition is on the radio.</param>
    /// <param name="lastTrackAt">When the last track of the edition is on the radio.</param>
    /// <param name="now">The moment to check.</param>
    /// <returns>True during the broadcast; false before it, after it and when the list has no times.</returns>
    public static bool IsOnAir(DateTimeOffset? firstTrackAt, DateTimeOffset? lastTrackAt, DateTimeOffset now) =>
        firstTrackAt is { } first && lastTrackAt is { } last && now >= first && now < last + TrackLength;

    /// <summary>
    /// Gets what the Top 2000 asks of the dashboard.
    /// </summary>
    /// <param name="window">The window it is shown in, if known.</param>
    /// <param name="now">The current moment.</param>
    /// <param name="isAlert">Whether one of our tracks plays now or this hour.</param>
    /// <returns>The status.</returns>
    public static Top2000Status StatusOf(Top2000Window? window, DateTimeOffset now, bool isAlert)
    {
        if (window is not { } shown || !shown.Contains(now)) return Top2000Status.Off;
        return isAlert ? Top2000Status.Alert : Top2000Status.On;
    }

    /// <summary>
    /// Gets the word the sensor has as its state.
    /// </summary>
    /// <param name="status">The status.</param>
    /// <returns>The state, in Dutch like the other sensors.</returns>
    public static string StateOf(Top2000Status status) => status switch
    {
        Top2000Status.Off => "uit",
        Top2000Status.On => "aan",
        Top2000Status.Alert => "melding",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown Top 2000 status")
    };

    /// <summary>
    /// Gets the Dutch date of a moment.
    /// </summary>
    /// <param name="moment">The moment.</param>
    /// <returns>The date on the Dutch clock.</returns>
    public static DateOnly DayOf(DateTimeOffset moment) => DateOnly.FromDateTime(ToDutch(moment).DateTime);

    /// <summary>
    /// Gets the tracks that are on the radio in the current hour of the Dutch clock and are not over yet.
    /// </summary>
    /// <param name="votes">The tracks we voted for.</param>
    /// <param name="now">The current moment.</param>
    /// <returns>The votes, the first one on the radio first.</returns>
    public static List<Top2000Vote> OnThisHour(IEnumerable<Top2000Vote> votes, DateTimeOffset now)
    {
        var local = ToDutch(now);
        var hourStart = new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset);
        var hourEnd = hourStart.AddHours(1);
        return InOrderOfBroadcast(votes.Where(vote => vote.At is { } at && at >= hourStart && at < hourEnd && now < at + TrackLength));
    }

    /// <summary>
    /// Gets the tracks that are on the radio on a Dutch day.
    /// </summary>
    /// <param name="votes">The tracks we voted for.</param>
    /// <param name="day">The day.</param>
    /// <returns>The votes, the first one on the radio first.</returns>
    public static List<Top2000Vote> OnDay(IEnumerable<Top2000Vote> votes, DateOnly day) =>
        InOrderOfBroadcast(votes.Where(vote => vote.At is { } at && DayOf(at) == day));

    /// <summary>
    /// Gets the alert for Home: one of our tracks plays right now, or is on the radio this hour.
    /// </summary>
    /// <param name="playing">The track that plays.</param>
    /// <param name="thisHour">The tracks we voted for that are on the radio this hour (<see cref="OnThisHour"/>).</param>
    /// <returns>The alert, or null when there is nothing to tell.</returns>
    public static Top2000Alert? AlertOf(Top2000Playing? playing, List<Top2000Vote> thisHour)
    {
        if (playing is { VotedBy.Count: > 0 }) return PlayingAlert(playing);
        return thisHour.Count > 0 ? HourAlert(thisHour) : null;
    }

    /// <summary>
    /// Gets the message of a person with the tracks of this day: their own, and the ones of the other.
    /// </summary>
    /// <param name="recipient">Who gets the message.</param>
    /// <param name="votes">The tracks we voted for.</param>
    /// <param name="day">The Dutch day.</param>
    /// <returns>The message, or null when none of our tracks is on the radio that day.</returns>
    public static string? DailyMessage(AssistantPerson recipient, IReadOnlyCollection<Top2000Vote> votes, DateOnly day)
    {
        var other = AssistantPeople.Other(recipient);
        var own = OnDay(votes.Where(vote => vote.Person == recipient), day);
        var theirs = OnDay(votes.Where(vote => vote.Person == other), day);

        List<string> sections = [];
        if (own.Count > 0) sections.Add(Section("Jouw nummers", own));
        if (theirs.Count > 0) sections.Add(Section($"Nummers van {other.Name}", theirs));

        return sections.Count == 0 ? null : $"🎵 Top 2000 vandaag\n\n{string.Join("\n\n", sections)}";
    }

    private static Top2000Alert PlayingAlert(Top2000Playing playing) =>
        new($"Nu in de Top 2000: {playing.Artist} – {playing.Title}", $"#{playing.Position} · stem van {Names(playing.VotedBy)}");

    private static Top2000Alert HourAlert(List<Top2000Vote> thisHour)
    {
        var tracks = thisHour.GroupBy(vote => vote.Position).Select(group => (Track: group.First(), Voters: group.Select(vote => vote.Person))).ToList();
        if (tracks.Count > 1)
        {
            var lines = tracks.Select(item => $"{Time(item.Track.At)} {Describe(item.Track)} ({Names(item.Voters)})");
            return new($"Dit uur in de Top 2000: {tracks.Count} van onze nummers", string.Join(" · ", lines));
        }

        var (track, voters) = tracks[0];
        return new($"Dit uur in de Top 2000: {Describe(track)}", $"#{track.Position} · om {Time(track.At)} · stem van {Names(voters)}");
    }

    private static string Section(string heading, List<Top2000Vote> votes) =>
        $"{heading}:\n{string.Join("\n", votes.Select(vote => $"• {Time(vote.At)} {Describe(vote)} (#{vote.Position})"))}";

    private static DateTimeOffset ToDutch(DateTimeOffset moment) => Extensions.SchedulerExtensions.ToDutchTime(moment);

    private static List<Top2000Vote> InOrderOfBroadcast(IEnumerable<Top2000Vote> votes) =>
        [.. votes.OrderBy(vote => vote.At).ThenBy(vote => vote.Position)];

    private static string Describe(Top2000Vote vote) => $"{vote.Artist} – {vote.Title}";

    private static string Time(DateTimeOffset? at) =>
        at is { } moment ? ToDutch(moment).ToString("HH:mm", CultureInfo.InvariantCulture) : "?";

    /// <summary>The names in a fixed order, so the same people always read the same: "Carleen en Vincent".</summary>
    private static string Names(IEnumerable<AssistantPerson> people) =>
        string.Join(" en ", people.Select(person => person.Name).Distinct().Order(StringComparer.Ordinal));
}
