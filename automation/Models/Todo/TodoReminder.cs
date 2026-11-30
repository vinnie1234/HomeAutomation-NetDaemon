namespace Automation.Models.Todo;

/// <summary>
/// A WhatsApp message with open tasks that was sent to one person, kept so the tasks can be ticked off when that person replies
/// ("klaar", "1 en 3", a thumbs up).
/// </summary>
public sealed record TodoReminder
{
    /// <summary>Gets when the message was sent.</summary>
    public DateTimeOffset SentAt { get; init; }

    /// <summary>Gets the tasks in the message, numbered as they are in the message.</summary>
    public List<TodoReminderItem> Items { get; init; } = [];
}

/// <summary>
/// One task in a <see cref="TodoReminder"/>.
/// </summary>
public sealed record TodoReminderItem
{
    /// <summary>Gets the number the task has in the message (from 1).</summary>
    public int Number { get; init; }

    /// <summary>Gets the entity id of the todo list the task is on, for example <c>todo.vincent</c>.</summary>
    public string List { get; init; } = "";

    /// <summary>Gets the name of the task, as it is on the list.</summary>
    public string Summary { get; init; } = "";

    /// <summary>Gets the id of the task in its list, or null when the list did not give one (the name is used then).</summary>
    public string? Uid { get; init; }

    /// <summary>Gets a value indicating whether the task has been ticked off through a reply.</summary>
    public bool Done { get; init; }
}
