using System.Text.Json;
using Automation.apps.Rooms.LivingRoom;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.Rooms;

public class TvPauseLightTests
{
    private readonly AppTestContext _ctx = AppTestContext.NewWithScheduler();

    private void Start(string tv = "on", string hanglamp = "off")
    {
        _ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { State = "off" });
        _ctx.HaContext.GetState("input_boolean.away").Returns(new EntityState { State = "off" });
        _ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "off" });
        _ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "off" });
        _ctx.HaContext.GetState("media_player.woonkamer_samsung_tv_qe65q95tctxxh").Returns(new EntityState { State = tv });
        _ctx.HaContext.GetState("light.hanglamp").Returns(new EntityState { State = hanglamp });
        _ctx.InitApp<TvPauseLight>();
    }

    private void Cast(string from, string to)
    {
        _ctx.ChangeStateFor(TvPauseLight.CastEntity).FromState(from).ToState(to);
        _ctx.HaContextMock.ProcessPendingOperations();
    }

    private void Wait() => _ctx.AdvanceTimeBy(TvPauseLight.PauseDelay.Add(TimeSpan.FromSeconds(1)).Ticks);

    [Fact]
    public void WhenTheFilmStaysPaused_ThePendantLampGoesOn()
    {
        Start();

        Cast("playing", "paused");
        Wait();

        _ctx.VerifyCallService("light", "turn_on", "hanglamp", times: 1);
    }

    [Fact]
    public void WhenThePauseIsShort_TheLampStaysOff()
    {
        Start();

        Cast("playing", "paused");
        Cast("paused", "playing");
        Wait();

        _ctx.VerifyCallService("light", "turn_on", "hanglamp", times: 0);
    }

    [Fact]
    public void WhenTheFilmPlaysAgain_ThePendantLampGoesOut()
    {
        Start();
        Cast("playing", "paused");
        Wait();

        Cast("paused", "playing");

        _ctx.VerifyCallService("light", "turn_off", "hanglamp", times: 1);
    }

    [Fact]
    public void WhenTheFilmPlays_ThePendantLampAlwaysGoesOut_EvenWhenItWasOnBefore()
    {
        Start(hanglamp: "on");
        Cast("playing", "paused");
        Wait();

        Cast("paused", "playing");

        _ctx.VerifyCallService("light", "turn_on", "hanglamp", times: 0);
        _ctx.VerifyCallService("light", "turn_off", "hanglamp", times: 1);
    }

    [Fact]
    public void WhenTheTvIsOff_NothingHappens()
    {
        Start(tv: "off");

        Cast("playing", "paused");
        Wait();

        _ctx.VerifyCallService("light", "turn_on", "hanglamp", times: 0);
    }

    private void ChangeWithAttributes(string entityId, string from, string to, object attributes)
    {
        var attrs = JsonSerializer.SerializeToElement(attributes);
        _ctx.ChangeStateFor(entityId)
            .FromHassState(new EntityState { EntityId = entityId, State = from, AttributesJson = attrs })
            .ToHassState(new EntityState { EntityId = entityId, State = to, AttributesJson = attrs });
        _ctx.HaContextMock.ProcessPendingOperations();
    }

    [Theory]
    [InlineData("media_player.tv_in_woonkamer_3", "com.netflix.ninja", "Netflix")]
    [InlineData("media_player.google_tv_streamer", "com.disney.disneyplus", "Disney+")]
    [InlineData("media_player.android_tv_woonkamer", "com.google.android.youtube.tv", "YouTube")]
    public void WhenGoogleTvStreamingAppPausesAndPlays_ThePendantLampSwitches(string entityId, string appId, string appName)
    {
        Start();

        ChangeWithAttributes(entityId, "playing", "paused", new { app_id = appId, app_name = appName });
        Wait();

        _ctx.VerifyCallService("light", "turn_on", "hanglamp", times: 1);

        ChangeWithAttributes(entityId, "paused", "playing", new { app_id = appId, app_name = appName });

        _ctx.VerifyCallService("light", "turn_off", "hanglamp", times: 1);
    }

    [Fact]
    public void WhenSpotifyOrMusicPlaysOnGoogleTv_NothingHappens()
    {
        Start();

        ChangeWithAttributes(
            TvPauseLight.CastEntity,
            "playing",
            "paused",
            new { app_id = "com.spotify.tv.android", app_name = "Spotify", media_content_type = "music" });
        Wait();

        _ctx.VerifyCallService("light", "turn_on", "hanglamp", times: 0);
    }

    [Fact]
    public void WhenSpotcastOrMusicAssistantPauses_NothingHappens()
    {
        Start();

        _ctx.ChangeStateFor("media_player.tv_in_woonkamer_1111083559_spotcast").FromState("playing").ToState("paused");
        ChangeWithAttributes(
            "media_player.woonkamer_tv_in_woonkamer_2",
            "playing",
            "paused",
            new { mass_player_type = "player", app_id = "music_assistant" });
        Wait();

        _ctx.VerifyCallService("light", "turn_on", "hanglamp", times: 0);
    }

    [Fact]
    public void WhenOnlyPlaybackPositionUpdates_LampIsNotTurnedOffAgain()
    {
        Start();

        ChangeWithAttributes(
            "media_player.tv_in_woonkamer_3",
            "playing",
            "playing",
            new { app_id = "com.netflix.ninja", media_position = 42 });

        _ctx.VerifyCallService("light", "turn_off", "hanglamp", times: 0);
    }
}
