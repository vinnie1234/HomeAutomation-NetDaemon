using System.Collections.Concurrent;
using System.Reactive.Disposables;
using Automation.Configuration;
using Automation.Enum;
using Automation.Helpers;
using Automation.Models.DiscordNotificationModels;
using Automation.Models.Persons;
using Microsoft.Extensions.Options;
using static System.Enum;

namespace Automation.apps;

public sealed class Notify : INotify, IDisposable
{
    private const string MusicAssistantWholeHousePlayerId = "media_player.hele_huis_2";

    [Flags]
    private enum PhoneTargets
    {
        None = 0,
        Vincent = 1,
        Carleen = 2,
        Both = Vincent | Carleen
    }

    private readonly Entities _entities;
    private readonly IServices _services;
    private readonly IHaContext _ha;
    private readonly ILogger<Notify> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly NotificationHistoryTracker _history;
    private readonly DiscordNotificationSender _discord;
    private readonly CarleenModel _carleen;
    private readonly VincentModel _vincentModel;

    /// <summary>Live notifications currently on a phone: only the first one for a tag makes a sound; updates stay silent.</summary>
    private static readonly ConcurrentDictionary<string, byte> ShownLiveUpdates = new();

    /// <summary>How long the buttons of an actionable notification keep working when nobody presses them.</summary>
    private static readonly TimeSpan NotificationActionLifetime = TimeSpan.FromDays(1);

    public Notify(
        IHaContext ha,
        IDataRepository storage,
        ILogger<Notify> logger,
        IOptions<AppConfig> config,
        TimeProvider? timeProvider = null)
    {
        ha = new Core.ActivityHaContext(ha, nameof(Notify));
        _ha = ha;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _entities = new Entities(ha);
        _services = new Services(ha);
        _history = new NotificationHistoryTracker(storage, _timeProvider);
        _discord = new DiscordNotificationSender(_services, logger);
        _vincentModel = new VincentModel(_entities, config);
        _carleen = new CarleenModel(_entities, config);
    }

    /// <summary>
    /// Announces a notification through the house speakers. Skipped while Vincent or Carleen is sleeping,
    /// during date night, or when nobody is home.
    /// </summary>
    public void NotifyHouse(string title, string message, bool canAlwaysSendNotification, double? sendAfterMinutes = null)
    {
        if (SpeakersNotAllowed(nameof(NotifyHouse))) return;
        if (!_history.CanSend(_entities, _logger, canAlwaysSendNotification, title, sendAfterMinutes)) return;

        _history.RecordSent(title, message);

        _entities.MediaPlayer.HeleHuis.VolumeSet(0.4);
        _services.Tts.CloudSay(_entities.MediaPlayer.HeleHuis.EntityId, message);
    }

    public void NotifyPhoneVincent(
        string title,
        string message,
        bool canAlwaysSendNotification,
        double? sendAfterMinutes = null,
        List<ActionModel>? action = null,
        string? image = null,
        string? channel = null,
        string? vibrationPattern = null) =>
        SendToPhones(PhoneTargets.Vincent, title, message, canAlwaysSendNotification, sendAfterMinutes,
            action, image, channel, vibrationPattern);

    public void NotifyPeopleHome(
        string title,
        string message,
        bool canAlwaysSendNotification,
        double? sendAfterMinutes = null,
        List<ActionModel>? action = null,
        string? image = null,
        string? channel = null,
        string? vibrationPattern = null)
    {
        var targets = (_vincentModel.IsHome, _carleen.IsHome) switch
        {
            (true, true) => PhoneTargets.Both,
            (false, true) => PhoneTargets.Carleen,
            _ => PhoneTargets.Vincent
        };

        SendToPhones(targets, title, message, canAlwaysSendNotification, sendAfterMinutes,
            action, image, channel, vibrationPattern);
    }

    public void NotifyPhoneCarleen(
        string title,
        string message,
        bool canAlwaysSendNotification,
        double? sendAfterMinutes = null,
        List<ActionModel>? action = null,
        string? image = null,
        string? channel = null,
        string? vibrationPattern = null) =>
        SendToPhones(PhoneTargets.Carleen, title, message, canAlwaysSendNotification, sendAfterMinutes,
            action, image, channel, vibrationPattern);

    public void NotifyPhoneVincentCarleen(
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
        string? tag = null) =>
        SendToPhones(PhoneTargets.Both, title, message, canAlwaysSendNotification, sendAfterMinutes,
            action, image, channel, vibrationPattern, clickAction, timeoutSeconds, tag);

    public void NotifyPhoneVincentTts(
        string title,
        string message,
        bool canAlwaysSendNotification,
        double? sendAfterMinutes = null)
    {
        if (!_history.CanSend(_entities, _logger, canAlwaysSendNotification, title, sendAfterMinutes)) return;

        _history.RecordSent(title, message);

        var data = ConstructData(tts: true, phoneMessage: message);
        _services.Notify.MobileAppVincentPhone(new NotifyMobileAppVincentPhoneParameters
            { Message = "TTS", Data = data });
    }

    private void SendToPhones(
        PhoneTargets targets,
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
        string? tag = null)
    {
        if (!_history.CanSend(_entities, _logger, canAlwaysSendNotification, title, sendAfterMinutes)) return;

        _history.RecordSent(title, message);

        var data = ConstructData(action, image: image, channel: channel, vibrationPattern: vibrationPattern,
            clickAction: clickAction, timeoutSeconds: timeoutSeconds, tag: tag);

        if (targets.HasFlag(PhoneTargets.Vincent))
            _services.Notify.MobileAppVincentPhone(new NotifyMobileAppVincentPhoneParameters
                { Title = title, Message = message, Data = data });

        if (targets.HasFlag(PhoneTargets.Carleen))
            _services.Notify.MobileAppCarleenMobiel(new NotifyMobileAppCarleenMobielParameters
                { Title = title, Message = message, Data = data });
    }

    public void ResetNotificationHistoryForNotificationTitle(string title) => _history.Reset(title);

    public void NotifyDiscord(string message, string[] target, DiscordNotificationModel? data = null) =>
        Task.Run(() => _discord.SendAsync(message, target, data)).FireAndForget(_logger);

    public void SendMusicToHome(string mediaContentId, double volume = 0.5)
    {
        if (SpeakersNotAllowed(nameof(SendMusicToHome))) return;

        // With Music Assistant enabled, route playback to Music Assistant's whole-house speaker group
        if (Spotcast.IsMusicAssistantOn(_ha))
        {
            var player = ServiceTarget.FromEntity(MusicAssistantWholeHousePlayerId);
            _ha.CallService("music_assistant", "play_media", player,
                new { media_id = mediaContentId, media_type = "track", enqueue = "replace", radio_mode = false });
            _ha.CallService("media_player", "volume_set", player, new { volume_level = volume });
            return;
        }

        _entities.MediaPlayer.HeleHuis.PlayMedia(new MediaPlayerPlayMediaParameters
        {
            Media = mediaContentId,
            Announce = false
        });

        _entities.MediaPlayer.HeleHuis.VolumeSet(volume);
    }

    private bool SpeakersNotAllowed(string operation)
    {
        string? reason = null;
        if (_entities.InputBoolean.Sleepingvincent.IsOn() || _entities.InputBoolean.Sleepingcarleen.IsOn())
            reason = "someone is sleeping";
        else if (_entities.InputBoolean.Away.IsOn())
            reason = "nobody is home";
        else if (_entities.InputBoolean.Datenight.IsOn())
            reason = "date night";

        if (reason is null) return false;

        _logger.LogDebug("Skipped {Operation}: {Reason}", operation, reason);
        return true;
    }

    public void NotifyLiveUpdate(PhoneOwner phone, LiveUpdate update)
    {
        var firstTime = ShownLiveUpdates.TryAdd($"{phone}|{update.Tag}", 0);
        var data = new Dictionary<string, object?>
        {
            ["tag"] = update.Tag,
            ["live_update"] = true,
            ["priority"] = "high",
            ["ttl"] = 0,
            ["sticky"] = true,
            ["notification_icon"] = update.Icon,
            ["color"] = update.Color,
            ["notification_icon_color"] = update.Color,
            ["progress_bar_color"] = update.Color,
            ["critical_text"] = update.ShortText,
            // Only the first one makes a sound and a vibration: the updates only change what is shown
            ["alert_once"] = true,
            ["silent"] = !firstTime,
            // A tap opens the page of Home Assistant that follows the trip (Android and iOS)
            ["clickAction"] = update.ClickAction,
            ["url"] = update.ClickAction
        };
        if (update.Percent is { } percent)
        {
            data["progress"] = Math.Clamp(percent, 0, 100);
            data["progress_max"] = 100;
        }

        if (update.CountdownTo is { } until && until > _timeProvider.GetLocalNow())
        {
            data["chronometer"] = true;
            data["when"] = until.ToUnixTimeSeconds();
        }

        _ha.CallService("notify", ServiceOf(phone), null, new { title = update.Title, message = update.Message, data });
    }

    public void ClearLiveUpdate(PhoneOwner phone, string tag)
    {
        ShownLiveUpdates.TryRemove($"{phone}|{tag}", out _);
        _ha.CallService("notify", ServiceOf(phone), null, new { message = "clear_notification", data = new { tag } });
    }

    public void RequestLocationUpdate(PhoneOwner phone) =>
        _ha.CallService("notify", ServiceOf(phone), null, new { message = "request_location_update" });

    private static string ServiceOf(PhoneOwner phone) =>
        phone == PhoneOwner.Vincent ? "mobile_app_vincent_phone" : "mobile_app_carleen_mobiel";

    private IDisposable SubscribeToNotificationAction(string key, Action onPressed) =>
        _ha.Events.Where(x => x.EventType == "mobile_app_notification_action")
            .Subscribe(x =>
            {
                var eventActionModel = x.DataElement?.ToObject<EventActionModel>();
                if (eventActionModel?.Action == key) onPressed();
            });

    public void ClearNotificationOnPhones(string tag)
    {
        var data = new { tag };
        _services.Notify.MobileAppVincentPhone(new NotifyMobileAppVincentPhoneParameters
            { Message = "clear_notification", Data = data });
        _services.Notify.MobileAppCarleenMobiel(new NotifyMobileAppCarleenMobielParameters
            { Message = "clear_notification", Data = data });
    }

    private RecordNotifyData ConstructData(
        List<ActionModel>? actions = null,
        bool tts = false,
        NotifyPriority priority = NotifyPriority.High,
        string? phoneMessage = null,
        string? image = null,
        string? channel = null,
        string? vibrationPattern = null,
        string? clickAction = null,
        int? timeoutSeconds = null,
        string? tag = null)
    {
        RecordNotifyData data = new(
            priority: GetName(priority)?.ToLower(),
            ttl: 0,
            tag: tag,
            color: "",
            sticky: "true");

        if (tts)
            data.TtsText = phoneMessage;

        // TTS notifications must use the "process" channel, otherwise the phone doesn't speak them
        data.Channel = tts ? "process" : channel;
        data.VibrationPattern = vibrationPattern;
        // Notifications with a vibration pattern are alarms: show them with a red LED
        data.LedColor = vibrationPattern != null ? "red" : null;
        data.Image = image;
        data.ClickAction = clickAction;
        data.Url = clickAction;

        if (actions != null)
        {
            if (actions.Count > 3) throw new ArgumentException("Too many actions", nameof(actions));

            // A tag is needed to clear the notification once one of its actions is pressed
            tag ??= $"actionable-{Guid.NewGuid()}";
            data.Tag = tag;

            var subscriptions = new CompositeDisposable();
            var handled = 0;
            subscriptions.Add(Observable.Timer(NotificationActionLifetime).Subscribe(_ => subscriptions.Dispose()));

            // Expired question notifications are removed from the phones so stale buttons stop working
            if (timeoutSeconds is { } seconds)
            {
                data.Timeout = seconds;
                subscriptions.Add(Observable.Timer(TimeSpan.FromSeconds(seconds)).Subscribe(_ =>
                {
                    if (Interlocked.Exchange(ref handled, 1) == 1) return;
                    subscriptions.Dispose();
                    ClearNotificationOnPhones(tag);
                }));
            }

            foreach (var action in actions.Where(action => action.Func != null))
            {
                action.Action = $"{action.Action}-{Guid.NewGuid()}";
                var func = action.Func!;
                subscriptions.Add(SubscribeToNotificationAction(action.Action, () =>
                {
                    // Only the first press counts, e.g. when both phones press a button of the same notification
                    if (Interlocked.Exchange(ref handled, 1) == 1) return;

                    subscriptions.Dispose();
                    func.Invoke();
                    ClearNotificationOnPhones(tag);
                }));
                action.Func = null;
            }

            data.Actions = actions;
        }

        return data;
    }

    public void Dispose()
    {
        _vincentModel.Dispose();
        _carleen.Dispose();
    }
}
