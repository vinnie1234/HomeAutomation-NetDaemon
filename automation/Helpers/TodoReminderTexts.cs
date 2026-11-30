namespace Automation.Helpers;

/// <summary>
/// The wording the reminders and the answers to a reply have in common: how a task is listed and what to reply.
/// </summary>
public static class TodoReminderTexts
{
    /// <summary>What to reply when the reminder has one task.</summary>
    public const string HintOne = "Antwoord \"klaar\" (of 👍) als het gedaan is.";

    /// <summary>What to reply when the reminder has several tasks.</summary>
    public const string HintMany = "Antwoord met de nummers die gedaan zijn (bijvoorbeeld \"1 en 3\"), \"alles gedaan\" of \"alles behalve 2\".";

    /// <summary>
    /// Gets what to reply for a reminder with this many tasks.
    /// </summary>
    /// <param name="count">The number of tasks.</param>
    /// <returns>The hint.</returns>
    public static string Hint(int count) => count == 1 ? HintOne : HintMany;

    /// <summary>
    /// Gets one task as a line: numbered when there are several tasks (so a reply can name them), otherwise with a bullet.
    /// </summary>
    /// <param name="text">The task.</param>
    /// <param name="number">The number of the task in the reminder.</param>
    /// <param name="numbered">Whether the reminder has several tasks.</param>
    /// <returns>The line.</returns>
    public static string Line(string text, int number, bool numbered) => numbered ? $"{number}. {text}" : $"• {text}";
}
