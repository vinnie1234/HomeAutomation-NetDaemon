using Automation.Models.Persons;

namespace Automation.Models.Top2000;

/// <summary>
/// A track of the Top 2000 that one of us voted for, as the integration publishes it in <c>sensor.top_2000_stemmen</c>.
/// </summary>
/// <param name="Person">Who voted for it.</param>
/// <param name="Position">The position in the list of the edition on show.</param>
/// <param name="Artist">The artist.</param>
/// <param name="Title">The title.</param>
/// <param name="At">When the track is on the radio, or null when the list has no time for it.</param>
public sealed record Top2000Vote(AssistantPerson Person, int Position, string Artist, string Title, DateTimeOffset? At);

/// <summary>
/// The track of the Top 2000 that plays right now, as the integration publishes it in <c>media_player.top_2000_nu_gedraaid</c>.
/// </summary>
/// <param name="Position">The position in the list.</param>
/// <param name="Artist">The artist.</param>
/// <param name="Title">The title.</param>
/// <param name="VotedBy">Who voted for it, which is nobody for most tracks.</param>
public sealed record Top2000Playing(int Position, string Artist, string Title, List<AssistantPerson> VotedBy);
