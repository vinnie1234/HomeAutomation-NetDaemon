using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Messages;

namespace Automation.Core;

/// <summary>
/// Persists dashboard messages, expires them cleanly (defaulting to midnight), records who posted
/// and read them, and broadcasts spoken TTS announcements to the whole house or a chosen room.
/// </summary>
public class DashboardMessageService(
    IHaContext ha,
    IDataRepository storage,
    ILogger<DashboardMessageService> logger) : IDashboardMessageService
{
    public const string StoreKey = "DashboardMessages";
    private const int MaxStoredHistory = 50;
    private const double AnnouncementVolume = 0.45;

    private static readonly Lock StoreLock = new();
    private static event Action? StoreChanged;

    public event Action? Changed
    {
        add => StoreChanged += value;
        remove => StoreChanged -= value;
    }

    public DashboardMessageResult PostMessage(string sender, string text, string? recipient, string? durationOrEndTime, DateTimeOffset now)
    {
        var cleanText = text?.Trim() ?? "";
        if (string.IsNullOrEmpty(cleanText))
            return new DashboardMessageResult(false, Error: "Leeg bericht");

        var cleanSender = string.IsNullOrWhiteSpace(sender) ? "Onbekend" : sender.Trim();
        var normalizedRecipient = DashboardMessagePlanner.NormalizeRecipient(recipient);
        var expiresAt = DashboardMessagePlanner.ComputeExpiresAt(durationOrEndTime, now);

        var item = new DashboardMessageItem
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Text = cleanText,
            Sender = cleanSender,
            Recipient = normalizedRecipient,
            CreatedAt = now,
            ExpiresAt = expiresAt,
            Status = DashboardMessageStatuses.Active
        };

        lock (StoreLock)
        {
            var store = LoadStore();
            ExpireInStore(store, now);
            store.Messages.Insert(0, item);
            TrimHistory(store);
            SaveStore(store);
        }

        logger.LogInformation("Dashboard message {Id} posted by {Sender} for {Recipient} until {ExpiresAt}",
            item.Id, item.Sender, item.Recipient, item.ExpiresAt);
        StoreChanged?.Invoke();
        return new DashboardMessageResult(true, item);
    }

    public bool MarkAsRead(string id, string? reader, DateTimeOffset now)
    {
        var cleanId = id?.Trim() ?? "";
        if (string.IsNullOrEmpty(cleanId)) return false;

        bool updated = false;
        lock (StoreLock)
        {
            var store = LoadStore();
            ExpireInStore(store, now);
            var item = store.Messages.FirstOrDefault(m =>
                string.Equals(m.Id, cleanId, StringComparison.OrdinalIgnoreCase)
                && m.Status == DashboardMessageStatuses.Active);
            if (item is not null)
            {
                item.Status = DashboardMessageStatuses.Read;
                item.ReadAt = now;
                item.ReadBy = string.IsNullOrWhiteSpace(reader) ? null : reader.Trim();
                updated = true;
                SaveStore(store);
            }
        }

        if (updated)
        {
            logger.LogInformation("Dashboard message {Id} marked as read by {Reader}", cleanId, reader ?? "dashboard");
            StoreChanged?.Invoke();
        }
        return updated;
    }

    public int ExpireDueMessages(DateTimeOffset now)
    {
        int expired;
        lock (StoreLock)
        {
            var store = LoadStore();
            expired = ExpireInStore(store, now);
            if (expired > 0)
            {
                TrimHistory(store);
                SaveStore(store);
            }
        }

        if (expired > 0)
        {
            logger.LogInformation("Expired {Count} dashboard message(s)", expired);
            StoreChanged?.Invoke();
        }
        return expired;
    }

    public IReadOnlyList<DashboardMessageItem> GetActiveMessages(DateTimeOffset now)
    {
        lock (StoreLock)
        {
            var store = LoadStore();
            if (ExpireInStore(store, now) > 0)
                SaveStore(store);

            return
            [
                .. store.Messages
                    .Where(m => m.Status == DashboardMessageStatuses.Active && m.ExpiresAt > now)
                    .OrderByDescending(m => m.CreatedAt)
            ];
        }
    }

    public IReadOnlyList<DashboardMessageItem> GetHistory(DateTimeOffset now, int maxCount = 30)
    {
        lock (StoreLock)
        {
            var store = LoadStore();
            if (ExpireInStore(store, now) > 0)
                SaveStore(store);

            return
            [
                .. store.Messages
                    .OrderByDescending(m => m.CreatedAt)
                    .Take(maxCount)
            ];
        }
    }

    public AnnouncementResult Announce(string sender, string text, string? room)
    {
        var cleanText = text?.Trim() ?? "";
        var resolvedRoom = DashboardMessagePlanner.ResolveRoom(room);
        if (string.IsNullOrEmpty(cleanText))
            return new AnnouncementResult(false, resolvedRoom.Name, resolvedRoom.EntityId, "", "Leeg bericht");

        if (IsAnyoneSleeping())
        {
            logger.LogInformation("Skipped spoken announcement in {Room}: someone is sleeping", resolvedRoom.Name);
            return new AnnouncementResult(false, resolvedRoom.Name, resolvedRoom.EntityId, cleanText, "Er slaapt iemand");
        }

        var spokenText = DashboardMessagePlanner.BuildSpokenText(sender, cleanText);
        ha.CallService("media_player", "volume_set", ServiceTarget.FromEntity(resolvedRoom.EntityId), new { volume_level = AnnouncementVolume });
        ha.CallService("tts", "cloud_say", null, new { entity_id = resolvedRoom.EntityId, message = spokenText });

        logger.LogInformation("Announced message from {Sender} in {Room} ({EntityId})", sender, resolvedRoom.Name, resolvedRoom.EntityId);
        return new AnnouncementResult(true, resolvedRoom.Name, resolvedRoom.EntityId, spokenText);
    }

    private bool IsAnyoneSleeping() =>
        ha.GetState("input_boolean.sleepingvincent")?.State == "on"
        || ha.GetState("input_boolean.sleepingcarleen")?.State == "on";

    private DashboardMessagesStore LoadStore() =>
        storage.Get<DashboardMessagesStore>(StoreKey) ?? new DashboardMessagesStore();

    private void SaveStore(DashboardMessagesStore store) =>
        storage.Save(StoreKey, store);

    private static int ExpireInStore(DashboardMessagesStore store, DateTimeOffset now)
    {
        int count = 0;
        foreach (var item in store.Messages)
        {
            if (item.Status == DashboardMessageStatuses.Active && now >= item.ExpiresAt)
            {
                item.Status = DashboardMessageStatuses.Expired;
                count++;
            }
        }
        return count;
    }

    private static void TrimHistory(DashboardMessagesStore store)
    {
        var active = store.Messages.Where(m => m.Status == DashboardMessageStatuses.Active).ToList();
        var archived = store.Messages
            .Where(m => m.Status != DashboardMessageStatuses.Active)
            .OrderByDescending(m => m.CreatedAt)
            .Take(Math.Max(0, MaxStoredHistory - active.Count));

        store.Messages =
        [
            .. active.Concat(archived).OrderByDescending(m => m.CreatedAt)
        ];
    }
}
