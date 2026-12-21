using Automation.Models.Messages;

namespace Automation.Interfaces;

/// <summary>
/// Manages dashboard messages (post, expire, mark as read, history) and spoken house announcements.
/// </summary>
public interface IDashboardMessageService
{
    event Action? Changed;

    DashboardMessageResult PostMessage(string sender, string text, string? recipient, string? durationOrEndTime, DateTimeOffset now);

    bool MarkAsRead(string id, string? reader, DateTimeOffset now);

    int ExpireDueMessages(DateTimeOffset now);

    IReadOnlyList<DashboardMessageItem> GetActiveMessages(DateTimeOffset now);

    IReadOnlyList<DashboardMessageItem> GetHistory(DateTimeOffset now, int maxCount = 30);

    AnnouncementResult Announce(string sender, string text, string? room);
}
