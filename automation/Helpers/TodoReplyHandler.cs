using Automation.Interfaces;
using Automation.Models.Todo;

namespace Automation.Helpers;

/// <summary>
/// Ticks off tasks when someone replies to a reminder (see <see cref="TodoReplyParser"/> for what a reply can say) and gives the answer to
/// send back. Only the reminder that person received last, and only tasks in it, can be ticked off.
/// </summary>
/// <param name="haContext">The Home Assistant context the tasks are ticked off through.</param>
/// <param name="storage">The data repository with the last reminder of each person.</param>
public sealed class TodoReplyHandler(IHaContext haContext, IDataRepository storage)
{
    /// <summary>
    /// Handles a message of a person as a possible reply to the last reminder that person got.
    /// </summary>
    /// <param name="person">The WhatsApp id of the person.</param>
    /// <param name="text">The message, or the emoji of a reaction.</param>
    /// <param name="now">The current time.</param>
    /// <param name="lastReplyAt">When the person was last sent a reply to something else than the reminder (a short "ok" after that is not about the reminder), or null.</param>
    /// <returns>The answer to send back, or null when the message is not a reply to a reminder and must be handled as any other message.</returns>
    public string? Handle(string person, string text, DateTimeOffset now, DateTimeOffset? lastReplyAt)
    {
        var reminder = PendingTodoReminders.Find(storage, person, now);
        if (reminder is null) return null;

        var open = reminder.Items.Where(item => !item.Done).ToList();
        var reply = TodoReplyParser.Parse(text, reminder.Items.Count, open.Count);
        if (reply.Kind == TodoReplyKind.NotAReply || (reply.IsWeak && lastReplyAt > reminder.SentAt)) return null;

        return reply.Kind switch
        {
            TodoReplyKind.Done => TickOff(person, reminder, reply.Numbers, now),
            TodoReplyKind.NothingDone => "Oké, ik laat alles open staan.",
            TodoReplyKind.WhichOnes => $"Welke zijn gedaan?\n{Listing(open)}\n\n{TodoReminderTexts.HintMany}",
            _ => $"{UnknownNumbers(reply.Numbers, reminder.Items.Count)}\n{Listing(open)}"
        };
    }

    private string TickOff(string person, TodoReminder reminder, List<int> numbers, DateTimeOffset now)
    {
        var ticked = reminder.Items.Where(item => !item.Done && numbers.Contains(item.Number)).ToList();
        if (ticked.Count == 0)
            return $"Die waren al afgevinkt.\n{Listing(OpenItems(reminder))}";

        ticked.ForEach(CompleteTask);
        var updated = reminder with { Items = [.. reminder.Items.Select(item => ticked.Contains(item) ? item with { Done = true } : item)] };
        Remember(person, updated, now);

        var many = reminder.Items.Count > 1;
        var confirmation = $"✅ Afgevinkt: {string.Join(", ", ticked.Select(item => many ? $"{item.Number}. {item.Summary}" : item.Summary))}";
        var open = OpenItems(updated);
        return open.Count == 0 ? confirmation : $"{confirmation}\n\nNog open:\n{Listing(open)}";
    }

    private void CompleteTask(TodoReminderItem item) =>
        haContext.CallService("todo", "update_item", ServiceTarget.FromEntity(item.List),
            new Dictionary<string, object> { ["item"] = item.Uid ?? item.Summary, ["status"] = "completed" });

    /// <summary>Keeps what is left of the reminder, or forgets it when everything is done.</summary>
    private void Remember(string person, TodoReminder reminder, DateTimeOffset now)
    {
        if (OpenItems(reminder).Count == 0)
            PendingTodoReminders.Forget(storage, person);
        else
            PendingTodoReminders.Keep(storage, person, reminder, now);
    }

    private static List<TodoReminderItem> OpenItems(TodoReminder reminder) => reminder.Items.Where(item => !item.Done).ToList();

    private static string UnknownNumbers(List<int> unknown, int itemCount) =>
        $"Ik zie geen nummer {string.Join(" en ", unknown)} in het bericht. Er {(itemCount == 1 ? "is alleen nummer 1" : $"zijn de nummers 1 t/m {itemCount}")}:";

    private static string Listing(List<TodoReminderItem> items) =>
        string.Join("\n", items.Select(item => TodoReminderTexts.Line(item.Summary, item.Number, true)));
}
