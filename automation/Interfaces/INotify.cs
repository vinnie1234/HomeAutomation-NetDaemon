using Automation.Enum;
using Automation.Models.DiscordNotificationModels;

namespace Automation.Interfaces;

public interface INotify
{
    void NotifyHouse(string title, string message, bool canAlwaysSendNotification, double? sendAfterMinutes = null);

    void NotifyPeopleHome(
        string title, 
        string message, 
        bool canAlwaysSendNotification, 
        double? sendAfterMinutes = null,
        List<ActionModel>? action = null, 
        string? image = null, 
        string? channel = null,
        string? vibrationPattern = null);

    void NotifyPhoneVincent(
        string title,
        string message,
        bool canAlwaysSendNotification,
        double? sendAfterMinutes = null,
        List<ActionModel>? action = null,
        string? image = null,
        string? channel = null,
        string? vibrationPattern = null);

    void NotifyPhoneCarleen(
        string title,
        string message,
        bool canAlwaysSendNotification,
        double? sendAfterMinutes = null,
        List<ActionModel>? action = null,
        string? image = null,
        string? channel = null,
        string? vibrationPattern = null);

    void NotifyPhoneVincentCarleen(
        string title,
        string message,
        bool canAlwaysSendNotification,
        double? sendAfterMinutes = null,
        List<ActionModel>? action = null,
        string? image = null,
        string? channel = null,
        string? vibrationPattern = null,
        string? clickAction = null,
        int? timeoutSeconds = null,
        string? tag = null);


    // ReSharper disable once UnusedMember.Global
    void NotifyPhoneVincentTts(string title, string message, bool canAlwaysSendNotification,
        double? sendAfterMinutes = null);

    /// <summary>
    /// Shows a live notification on a phone (a Live Activity on iOS, a Live Update on Android), or updates the one with the same tag in place.
    /// The first time it makes a sound; updates are silent.
    /// </summary>
    void NotifyLiveUpdate(PhoneOwner phone, LiveUpdate update);

    /// <summary>Removes the live notification with this tag from the phone.</summary>
    void ClearLiveUpdate(PhoneOwner phone, string tag);

    /// <summary>Removes the notification with this tag from both phones (a notification that was sent with that <c>tag</c>).</summary>
    void ClearNotificationOnPhones(string tag);

    /// <summary>Asks the Companion app of the phone to report its location now (it otherwise does so every few minutes or at a zone change).</summary>
    void RequestLocationUpdate(PhoneOwner phone);

    void ResetNotificationHistoryForNotificationTitle(string title);

    void NotifyDiscord(string message, string[] target, DiscordNotificationModel? data = null);

    void SendMusicToHome(string mediaContentId, double volume = 0.5);
}