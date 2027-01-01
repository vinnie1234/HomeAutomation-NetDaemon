namespace HomeAssistantGenerated;

/// <summary>
/// Names the living room TV (Samsung QE65Q95TCTXXH), Google TV Streamer, and soundbar (Samsung HW-Q950A) once, so
/// apps do not repeat their generated names. The older <c>media_player.tv</c> of the SamsungTV integration cannot turn the TV on and is
/// no longer used.
/// </summary>
public partial class MediaPlayerEntities
{
    /// <summary>Gets the living room TV.</summary>
    public MediaPlayerEntity LivingRoomTv => WoonkamerSamsungTvQe65q95tctxxh;

    /// <summary>Gets the living room soundbar.</summary>
    public MediaPlayerEntity LivingRoomSoundbar => WoonkamerSamsungSoundbarHwQ950a;

    /// <summary>Gets the Google TV Streamer media player (Android TV HA Bridge) reporting live now-playing state.</summary>
    public MediaPlayerEntity GoogleTvStreamer => new(_haContext, "media_player.google_tv_streamer");
}

public partial class RemoteEntities
{
    /// <summary>Gets the Google TV Streamer remote (Android TV HA Bridge).</summary>
    public RemoteEntity GoogleTvRemote => new(_haContext, "remote.google_tv_streamer_remote");
}

public partial class SensorEntities
{
    /// <summary>Gets the active app name reported by the Google TV Streamer.</summary>
    public SensorEntity GoogleTvCurrentApp => new(_haContext, "sensor.google_tv_streamer_current_app");
}
