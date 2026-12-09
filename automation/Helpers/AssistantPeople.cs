using Automation.Models.Persons;

namespace Automation.Helpers;

/// <summary>
/// The people of the house, and who is who: a WhatsApp number belongs to one of them, and "ik" in a message is that one.
/// </summary>
public static class AssistantPeople
{
    /// <summary>Vincent.</summary>
    public static readonly AssistantPerson Vincent = new("vincent", "Vincent", "person.vincent_maarschalkerweerd");

    /// <summary>Carleen.</summary>
    public static readonly AssistantPerson Carleen = new("carleen", "Carleen", "person.carleen");

    /// <summary>
    /// Gets the other person.
    /// </summary>
    /// <param name="person">One of the two.</param>
    /// <returns>The other one.</returns>
    public static AssistantPerson Other(AssistantPerson person) => person == Vincent ? Carleen : Vincent;

    /// <summary>
    /// Gets a person by their id.
    /// </summary>
    /// <param name="id">The id (<c>vincent</c> or <c>carleen</c>), in any case.</param>
    /// <returns>The person, or null when it is neither of them.</returns>
    public static AssistantPerson? ById(string? id) =>
        string.Equals(id, Vincent.Id, StringComparison.OrdinalIgnoreCase) ? Vincent
        : string.Equals(id, Carleen.Id, StringComparison.OrdinalIgnoreCase) ? Carleen
        : null;

    /// <summary>
    /// Gets a person by their person entity in Home Assistant.
    /// </summary>
    /// <param name="entityId">The entity id (for example <c>person.carleen</c>).</param>
    /// <returns>The person, or null when it is neither of them.</returns>
    public static AssistantPerson? ByEntityId(string? entityId) =>
        string.Equals(entityId, Vincent.EntityId, StringComparison.OrdinalIgnoreCase) ? Vincent
        : string.Equals(entityId, Carleen.EntityId, StringComparison.OrdinalIgnoreCase) ? Carleen
        : null;
}
