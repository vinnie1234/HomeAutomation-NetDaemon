namespace HomeAssistantGenerated;

/// <summary>
/// Names the living room TV (Samsung QE65Q95TCTXXH) and soundbar (Samsung HW-Q950A), both through the LocalThings integration, once, so
/// apps do not repeat their generated names. The older <c>media_player.tv</c> of the SamsungTV integration cannot turn the TV on and is
/// no longer used.
/// </summary>
public partial class MediaPlayerEntities
{
    /// <summary>Gets the living room TV.</summary>
    public MediaPlayerEntity LivingRoomTv => WoonkamerSamsungTvQe65q95tctxxh;

    /// <summary>Gets the living room soundbar.</summary>
    public MediaPlayerEntity LivingRoomSoundbar => WoonkamerSamsungSoundbarHwQ950a;
}
