using System.Globalization;
using Automation.Models.Persons;
using Automation.Models.Top2000;

namespace Automation.Helpers;

/// <summary>
/// Reads what the Top 2000 integration publishes in Home Assistant: when the edition is on the radio, the tracks we voted for and the
/// track that plays. Only Vincent and Carleen count: a vote of another person of Home Assistant is left out.
/// </summary>
public static class Top2000Reader
{
    /// <summary>The edition: the year, and the attributes <c>starts_at</c> and <c>ends_at</c>.</summary>
    public const string EditionId = "sensor.top_2000_editie";

    /// <summary>The votes: the attribute <c>persons</c> has the tracks of every person.</summary>
    public const string VotesId = "sensor.top_2000_stemmen";

    /// <summary>The track that plays now.</summary>
    public const string PlayerId = "media_player.top_2000_nu_gedraaid";

    /// <summary>
    /// Reads when the first and the last track of the edition are on the radio.
    /// </summary>
    /// <param name="edition">The state of <see cref="EditionId"/>.</param>
    /// <returns>The two moments, each null when the list has no times.</returns>
    public static (DateTimeOffset? FirstTrackAt, DateTimeOffset? LastTrackAt) ReadSpan(EntityState? edition) =>
        (ReadTime(edition?.AttributesJson, "starts_at"), ReadTime(edition?.AttributesJson, "ends_at"));

    /// <summary>
    /// Reads the tracks we voted for.
    /// </summary>
    /// <param name="votes">The state of <see cref="VotesId"/>.</param>
    /// <returns>The votes of Vincent and Carleen. Empty when the sensor is not there or has no votes.</returns>
    public static List<Top2000Vote> ReadVotes(EntityState? votes)
    {
        List<Top2000Vote> result = [];
        if (votes?.AttributesJson is not { } attributes
            || !attributes.TryGetProperty("persons", out var persons)
            || persons.ValueKind != JsonValueKind.Object)
            return result;

        foreach (var entry in persons.EnumerateObject())
        {
            if (AssistantPeople.ByEntityId(entry.Name) is not { } person || entry.Value.ValueKind != JsonValueKind.Array) continue;
            result.AddRange(entry.Value.EnumerateArray().Select(track => ReadVote(person, track)).OfType<Top2000Vote>());
        }

        return result;
    }

    /// <summary>
    /// Reads the track that plays.
    /// </summary>
    /// <param name="player">The state of <see cref="PlayerId"/>.</param>
    /// <returns>The track, or null when nothing plays or the track is not in the Top 2000.</returns>
    public static Top2000Playing? ReadPlaying(EntityState? player)
    {
        if (player is not { State: "playing", AttributesJson: { } attributes }
            || !attributes.TryGetProperty("top2000_position", out var position) || position.ValueKind != JsonValueKind.Number)
            return null;

        var votedBy = attributes.TryGetProperty("voted_by", out var voters) && voters.ValueKind == JsonValueKind.Array
            ? voters.EnumerateArray().Select(voter => AssistantPeople.ByEntityId(voter.GetString())).OfType<AssistantPerson>().ToList()
            : [];
        return new Top2000Playing(position.GetInt32(), Text(attributes, "media_artist"), Text(attributes, "media_title"), votedBy);
    }

    private static Top2000Vote? ReadVote(AssistantPerson person, JsonElement track) =>
        track.ValueKind == JsonValueKind.Object && track.TryGetProperty("position", out var position) && position.ValueKind == JsonValueKind.Number
            ? new Top2000Vote(person, position.GetInt32(), Text(track, "artist"), Text(track, "title"), ReadTime(track, "broadcast"))
            : null;

    private static DateTimeOffset? ReadTime(JsonElement? element, string name) =>
        element is { } json && json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)
            ? time
            : null;

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
