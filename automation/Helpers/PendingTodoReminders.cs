using Automation.Interfaces;
using Automation.Models.Todo;

namespace Automation.Helpers;

/// <summary>
/// The last reminder with open tasks that was sent to each person (by WhatsApp id), kept in the data repository so a reply can tick the tasks
/// off, also after a restart. A new reminder replaces the old one, and a reminder that is older than <see cref="Lifetime"/> is no longer
/// answered: "ok" some days later is not about it.
/// </summary>
public static class PendingTodoReminders
{
    /// <summary>The key in the data repository.</summary>
    public const string StorageKey = "TodoReminders";

    /// <summary>How long after it was sent a reminder can be answered.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    /// <summary>
    /// Finds the reminder a person can still answer.
    /// </summary>
    /// <param name="storage">The data repository.</param>
    /// <param name="person">The WhatsApp id of the person.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The reminder, or null when there is none or it is too old.</returns>
    public static TodoReminder? Find(IDataRepository storage, string person, DateTimeOffset now)
    {
        var reminder = Load(storage).GetValueOrDefault(person);
        return reminder is not null && IsFresh(reminder, now) ? reminder : null;
    }

    /// <summary>
    /// Keeps a reminder as the one a person can answer, and drops the reminders that are too old.
    /// </summary>
    /// <param name="storage">The data repository.</param>
    /// <param name="person">The WhatsApp id of the person.</param>
    /// <param name="reminder">The reminder.</param>
    /// <param name="now">The current time.</param>
    public static void Keep(IDataRepository storage, string person, TodoReminder reminder, DateTimeOffset now)
    {
        var all = Load(storage).Where(pair => IsFresh(pair.Value, now)).ToDictionary();
        all[person] = reminder;
        storage.Save(StorageKey, all);
    }

    /// <summary>
    /// Forgets the reminder of a person (all its tasks are done).
    /// </summary>
    /// <param name="storage">The data repository.</param>
    /// <param name="person">The WhatsApp id of the person.</param>
    public static void Forget(IDataRepository storage, string person)
    {
        var all = Load(storage);
        if (all.Remove(person)) storage.Save(StorageKey, all);
    }

    private static bool IsFresh(TodoReminder reminder, DateTimeOffset now) => now - reminder.SentAt < Lifetime;

    private static Dictionary<string, TodoReminder> Load(IDataRepository storage) =>
        storage.Get<Dictionary<string, TodoReminder>>(StorageKey) ?? [];
}
