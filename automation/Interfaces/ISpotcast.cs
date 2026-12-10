namespace Automation.Interfaces;

public interface ISpotcast
{
    /// <summary>Starts a playlist on a speaker.</summary>
    /// <param name="mediaPlayer">The speaker.</param>
    /// <param name="spotifyUrl">The playlist (a Spotify link or URI).</param>
    /// <param name="account">The Spotcast account (its config entry id); the default account when null.</param>
    void PlaySpotify(MediaPlayerEntity mediaPlayer, string spotifyUrl, string? account = null);

    /// <summary>
    /// Starts the music a room starts by itself (shower, kitchen, Christmas): NPO Radio 2 while the Top 2000 is on the radio, otherwise the playlist.
    /// </summary>
    /// <param name="mediaPlayer">The speaker.</param>
    /// <param name="playlistUrl">The playlist (a Spotify link or URI); nothing plays when it is empty and the Top 2000 is not on.</param>
    /// <param name="account">The Spotcast account (its config entry id); the default account when null.</param>
    void PlayRoomMusic(MediaPlayerEntity mediaPlayer, string? playlistUrl, string? account = null);
}