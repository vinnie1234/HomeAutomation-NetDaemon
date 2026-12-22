namespace Automation.Helpers;

/// <summary>
/// Persists per-title notification timestamps so repeated alerts can be throttled across apps.
/// </summary>
internal sealed class NotificationHistoryTracker(IDataRepository storage, TimeProvider timeProvider)
{
    private const string StorageKey = "notificationHistory";
    private static readonly Lock HistoryLock = new();

    public bool CanSend(Entities entities, ILogger logger, bool canAlwaysSend, string title, double? sendAfterMinutes)
    {
        if (!canAlwaysSend && entities.InputBoolean.Datenight.IsOn())
        {
            logger.LogDebug("Skipped notification {Title}: date night", title);
            return false;
        }

        if (canAlwaysSend) return true;

        var lastSent = GetLastNotification(title);
        if (lastSent is null) return true;

        // Only send again once the waiting time since the last notification with this title has passed
        return timeProvider.GetLocalNow() >= lastSent.LastSendNotification.AddMinutes(sendAfterMinutes ?? 60);
    }

    public void RecordSent(string title, string message)
    {
        var now = timeProvider.GetLocalNow();

        // Every app has its own Notify, but they share the history: update it one at a time
        lock (HistoryLock)
        {
            var history = storage.Get<List<NotificationModel>>(StorageKey) ?? [];
            var entry = history.Find(x => x.Name == title);
            if (entry != null)
            {
                entry.Value = message;
                entry.LastSendNotification = now;
            }
            else
            {
                history.Add(new NotificationModel(name: title, value: message, lastSendNotification: now));
            }

            storage.Save(StorageKey, history);
        }
    }

    public void Reset(string title)
    {
        lock (HistoryLock)
        {
            var history = storage.Get<List<NotificationModel>>(StorageKey) ?? [];
            var entry = history.Find(x => x.Name == title);
            if (entry != null)
            {
                history.Remove(entry);
                storage.Save(StorageKey, history);
            }
        }
    }

    private NotificationModel? GetLastNotification(string title)
    {
        lock (HistoryLock)
        {
            var history = storage.Get<List<NotificationModel>>(StorageKey) ?? [];
            return history.Find(x => x.Name == title);
        }
    }
}
