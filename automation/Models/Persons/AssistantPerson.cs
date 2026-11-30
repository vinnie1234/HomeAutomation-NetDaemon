namespace Automation.Models.Persons;

/// <summary>
/// One of the two people who talk to the assistant.
/// </summary>
/// <param name="Id">The name as the helpers use it: <c>vincent</c> or <c>carleen</c>.</param>
/// <param name="Name">The name to say.</param>
/// <param name="EntityId">The person entity in Home Assistant.</param>
public sealed record AssistantPerson(string Id, string Name, string EntityId);
