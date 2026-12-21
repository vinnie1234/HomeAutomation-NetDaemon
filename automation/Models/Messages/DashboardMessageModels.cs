namespace Automation.Models.Messages;

/// <summary>
/// A dashboard message created from WhatsApp or the personal Vincent/Carleen page.
/// </summary>
public class DashboardMessageItem
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string Sender { get; set; } = "";
    public string Recipient { get; set; } = DashboardMessageRecipients.General;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public string Status { get; set; } = DashboardMessageStatuses.Active;
    public DateTimeOffset? ReadAt { get; set; }
    public string? ReadBy { get; set; }
}

/// <summary>Persisted list of active and historical dashboard messages.</summary>
public class DashboardMessagesStore
{
    public List<DashboardMessageItem> Messages { get; set; } = [];
}

/// <summary>Allowed recipient labels for dashboard messages.</summary>
public static class DashboardMessageRecipients
{
    public const string General = "Algemeen";
    public const string Vincent = "Vincent";
    public const string Carleen = "Carleen";

    public static readonly string[] All = [General, Vincent, Carleen];
}

/// <summary>Lifecycle states of a dashboard message.</summary>
public static class DashboardMessageStatuses
{
    public const string Active = "actief";
    public const string Read = "gelezen";
    public const string Expired = "verlopen";
}

/// <summary>A target room (or whole house) and its Google Cast media_player entity for spoken announcements.</summary>
public sealed record AnnouncementRoom(string Name, string EntityId, string? PromptKey = null);

/// <summary>Result of posting a dashboard message.</summary>
public sealed record DashboardMessageResult(bool Success, DashboardMessageItem? Message = null, string? Error = null);

/// <summary>Result of sending a spoken announcement.</summary>
public sealed record AnnouncementResult(bool Success, string RoomName, string SpeakerEntityId, string SpokenText, string? Error = null);
