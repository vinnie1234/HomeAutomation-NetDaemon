using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Text.Json;
using Automation.Configuration;
using Microsoft.Extensions.Options;

namespace Automation.apps.Rooms.LivingRoom;

/// <summary>
/// Pausing a film or video on the living room TV puts the pendant lamp on, playing it again puts the lamp out. This works for:
/// - Jellyfin (every Jellyfin user playing on "Tv in Woonkamer", whoever is logged in)
/// - Google Cast on the living room TV (<see cref="CastEntity"/>)
/// - Google TV playback entities on the living room TV (e.g. Android TV HA Bridge / ADB reporting playing and paused for Netflix, Disney+, YouTube, etc.)
/// A pause is only counted after <see cref="PauseDelay"/>: skipping and buffering pause for a moment. Playing always puts the lamp out.
/// </summary>
[NetDaemonApp(Id = nameof(TvPauseLight))]
public class TvPauseLight : BaseApp
{
    /// <summary>The name Jellyfin gives the TV in the living room.</summary>
    public const string JellyfinDevice = "Tv in Woonkamer";

    /// <summary>The Google Cast entity of the living room Google TV Streamer.</summary>
    public const string CastEntity = "media_player.tv_in_woonkamer";

    /// <summary>The Android TV Remote entity of the living room Google TV Streamer.</summary>
    public const string RemoteEntity = "media_player.tv_in_woonkamer_2";

    /// <summary>The Jellyfin players of the users (JellyHA).</summary>
    public static readonly string[] JellyfinPlayers =
    [
        "media_player.jellyha_user_vincent", "media_player.jellyha_user_dewin", "media_player.jellyha_user_falco",
        "media_player.jellyha_user_roelof", "media_player.jellyha_user_zoe"
    ];

    /// <summary>How long a film has to stay paused before the lamp goes on.</summary>
    public static readonly TimeSpan PauseDelay = TimeSpan.FromSeconds(2);

    /// <summary>Bright enough to play a game or read the board: pausing a film is mostly for games and snacks.</summary>
    public const int Brightness = 80;

    public const int Kelvin = 3000;

    private readonly SerialDisposable _pending = new();

    public TvPauseLight(
        IHaContext ha,
        ILogger<TvPauseLight> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        foreach (var player in JellyfinPlayers)
            new Entity(HaContext, player).StateChanges()
                .Where(x => OnTheLivingRoomTv(x.New?.AttributesJson))
                .Subscribe(x => Changed(x.New?.State));

        HaContext.StateAllChanges()
            .Where(x => x.Old?.State != x.New?.State && IsLivingRoomGoogleTvPlayback(x.Entity.EntityId, x.New))
            .Subscribe(x => Changed(x.New?.State));
    }

    private static bool OnTheLivingRoomTv(JsonElement? attributes) =>
        attributes is { ValueKind: JsonValueKind.Object } a &&
        a.TryGetProperty("device_name", out var name) && name.ValueKind == JsonValueKind.String &&
        string.Equals(name.GetString(), JellyfinDevice, StringComparison.OrdinalIgnoreCase);

    internal static bool IsLivingRoomGoogleTvPlayback(string entityId, EntityState? state)
    {
        if (!entityId.StartsWith("media_player.", StringComparison.OrdinalIgnoreCase))
            return false;
        if (entityId.EndsWith("_spotcast", StringComparison.OrdinalIgnoreCase))
            return false;

        var isTarget = entityId.Equals(CastEntity, StringComparison.OrdinalIgnoreCase)
            || entityId.Equals(RemoteEntity, StringComparison.OrdinalIgnoreCase)
            || entityId.StartsWith("media_player.tv_in_woonkamer", StringComparison.OrdinalIgnoreCase)
            || entityId.StartsWith("media_player.google_tv", StringComparison.OrdinalIgnoreCase)
            || entityId.StartsWith("media_player.android_tv", StringComparison.OrdinalIgnoreCase);

        if (!isTarget) return false;
        return !IsAudioOnlyPlayback(state?.AttributesJson);
    }

    private static bool IsAudioOnlyPlayback(JsonElement? attributes)
    {
        if (attributes is not { ValueKind: JsonValueKind.Object } a)
            return false;

        if (a.TryGetProperty("mass_player_type", out _))
            return true;
        if (a.TryGetProperty("media_content_type", out var contentType) && contentType.ValueKind == JsonValueKind.String &&
            string.Equals(contentType.GetString(), "music", StringComparison.OrdinalIgnoreCase))
            return true;

        foreach (var prop in new[] { "app_id", "app_name" })
        {
            if (a.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String)
            {
                var text = val.GetString();
                if (!string.IsNullOrEmpty(text) &&
                    (text.Contains("spotify", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(text, "music_assistant", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
        }

        return false;
    }

    private void Changed(string? state)
    {
        switch (state)
        {
            case "paused":
                _pending.Disposable = Scheduler.Schedule(PauseDelay, Paused);
                break;
            case "playing":
                _pending.Disposable = Disposable.Empty;
                Playing();
                break;
        }
    }

    private bool MayChangeLights =>
        Entities.InputBoolean.Disablelightautomationlivingroom.IsOff() &&
        Entities.MediaPlayer.LivingRoomTv.State is "on" or "playing" or "paused" or "idle" &&
        !IsSleepMode && Entities.InputBoolean.Away.IsOff();

    private void Paused()
    {
        if (!MayChangeLights) return;
        if (Entities.Light.Hanglamp.IsOn())
        {
            Logger.LogDebug("The film is paused, the pendant lamp is already on");
            return;
        }

        Logger.LogInformation("The film is paused: the pendant lamp goes on");
        Entities.Light.Hanglamp.TurnOn(brightnessPct: Brightness, colorTempKelvin: Kelvin);
    }

    private void Playing()
    {
        Logger.LogInformation("The film plays again: the pendant lamp goes out");
        Entities.Light.Hanglamp.TurnOff();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _pending.Dispose();
        base.Dispose(disposing);
    }
}
