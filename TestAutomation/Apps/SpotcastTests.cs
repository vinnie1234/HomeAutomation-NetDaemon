using System.Text.Json;
using Automation.apps;
using Automation.Helpers;
using FluentAssertions;
using HomeAssistantGenerated;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps;

public class SpotcastTests
{
    private const string Speaker = "media_player.keuken_speaker_cast";
    private const string Playlist = "https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M";

    private readonly AppTestContext _ctx = AppTestContext.New();

    private static DateTimeOffset Dutch(int month, int day, int hour, int year = 2026) => new(year, month, day, hour, 0, 0, TimeSpan.FromHours(1));

    private void SetState(string entityId, string state, object? attributes = null) =>
        _ctx.HaContext.GetState(entityId).Returns(new EntityState
        {
            EntityId = entityId,
            State = state,
            AttributesJson = attributes is null ? null : JsonSerializer.SerializeToElement(attributes)
        });

    /// <summary>
    /// A speaker that Music Assistant knows is played through Music Assistant when that is on (a Cast speaker without a device is not reachable in a test),
    /// and the list of 2026 is on the radio from 25 December 00:02 until 31 December 23:51.
    /// </summary>
    private Spotcast Start(DateTimeOffset at, bool withTimes = true, bool away = false)
    {
        _ctx.SetCurrentTime(at.UtcDateTime);
        string? starts = withTimes ? "2026-12-25T00:02:00+01:00" : null;
        string? ends = withTimes ? "2026-12-31T23:51:03+01:00" : null;
        SetState(Top2000Reader.EditionId, "2026", new { starts_at = starts, ends_at = ends });
        SetState(Spotcast.UseMusicAssistant, "on");
        SetState("input_boolean.away", away ? "on" : "off");
        return new Spotcast(_ctx.HaContext, _ctx.Scheduler);
    }

    private MediaPlayerEntity Kitchen => new(_ctx.HaContext, Speaker);

    /// <summary>What was started: the playlist goes through Music Assistant (after setting the shuffle of its player), the radio straight to the speaker.</summary>
    private List<(string Domain, string Service, string? Entity, JsonElement Data)> Calls() =>
    [
        .. _ctx.HaContext.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == "CallService")
            .Select(c => c.GetArguments())
            .Where(a => (string)a[0]! is "media_player" or "music_assistant" or "spotcast")
            .Select(a => ((string)a[0]!, (string)a[1]!, (a[2] as ServiceTarget)?.EntityIds?.SingleOrDefault(), JsonSerializer.SerializeToElement(a[3])))
    ];

    [Fact]
    public void WhileTheTop2000IsOn_TheRoomMusicIsNpoRadio2_NotThePlaylist()
    {
        Start(Dutch(12, 26, 8)).PlayRoomMusic(Kitchen, Playlist);

        var call = Calls().Should().ContainSingle().Which;
        (call.Domain, call.Service, call.Entity).Should().Be(("media_player", "play_media", Speaker));
        call.Data.GetProperty("media_content_id").GetString().Should().Be(Spotcast.Top2000Radio);
    }

    [Fact]
    public void WhileTheTop2000IsOn_TheRadioPlaysEvenWithoutAPlaylist() =>
        Start(Dutch(12, 26, 8)).PlayRoomMusic(Kitchen, null);

    [Theory]
    [InlineData(12, 24, 23)]
    [InlineData(12, 25, 0)]
    public void BeforeTheTop2000_TheRoomMusicIsThePlaylist(int month, int day, int hour)
    {
        Start(Dutch(month, day, hour)).PlayRoomMusic(Kitchen, Playlist);

        var call = Calls().Should().ContainSingle(c => c.Domain == "music_assistant").Which;
        call.Service.Should().Be("play_media");
        call.Data.GetProperty("media_id").GetString().Should().Be("spotify://playlist/37i9dQZF1DXcBWIGoYBM5M");
        Calls().Should().NotContain(c => c.Service == "play_media" && c.Domain == "media_player");
    }

    [Fact]
    public void AfterTheTop2000_TheRoomMusicIsThePlaylistAgain()
    {
        Start(Dutch(1, 1, 8, year: 2027)).PlayRoomMusic(Kitchen, Playlist);

        Calls().Should().ContainSingle(c => c.Domain == "music_assistant");
    }

    [Fact]
    public void WithoutTheTimesOfTheList_TheRoomMusicIsThePlaylist()
    {
        Start(Dutch(12, 26, 8), withTimes: false).PlayRoomMusic(Kitchen, Playlist);

        Calls().Should().ContainSingle(c => c.Domain == "music_assistant");
    }

    [Fact]
    public void WithoutAPlaylist_WhenTheTop2000IsNotOn_NothingStarts()
    {
        Start(Dutch(12, 20, 8)).PlayRoomMusic(Kitchen, null);

        Calls().Should().BeEmpty();
    }

    [Fact]
    public void WhenTheTop2000IsOn_AndMusicAssistantIsOn_TheRadioStillPlaysOnTheSpeakerItself()
    {
        Start(Dutch(12, 27, 12)).PlayRoomMusic(Kitchen, Playlist);

        Calls().Select(c => c.Domain).Should().Equal("media_player");
    }

    [Fact]
    public void WhenBothAreAway_NoRadioStarts()
    {
        Start(Dutch(12, 27, 12), away: true).PlayRoomMusic(Kitchen, Playlist);

        Calls().Should().BeEmpty();
    }
}
