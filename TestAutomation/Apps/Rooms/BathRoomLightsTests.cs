using System.Reactive.Subjects;
using System.Text.Json;
using Automation.apps.Rooms.BathRoom;
using Automation.Configuration;
using Automation.Interfaces;
using Automation.Models;
using HomeAssistantGenerated;
using Microsoft.Extensions.Options;
using NetDaemon.HassModel;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.Rooms;

public class BathRoomLightsTests
{
    private static void SetupDefaultStates(AppTestContext ctx)
    {
        ctx.HaContext.GetState("input_boolean.disablelightautomationbathroom").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.douchen").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_select.housemodeselect").Returns(new EntityState { State = "Day" });
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_number.bathroomlightnighttime").Returns(new EntityState { State = "2" });
        ctx.HaContext.GetState("input_number.bathroomlightdaytime").Returns(new EntityState { State = "5" });
        ctx.HaContext.GetState("binary_sensor.badkamer_motion").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("sensor.tandenborstel_vincent_toothbrush_state").Returns(new EntityState { State = "idle" });
        
        // For IsOfficeDay
        ctx.HaContext.GetState("input_boolean.vrij_vincent").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.guest").Returns(new EntityState { State = "off" });
    }

    [Fact]
    public void MotionOn_TurnsOnLights_WhenAutomationEnabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        var spotcast = Substitute.For<ISpotcast>();
        var config = Options.Create(new AppConfig { SpotifyRadioNlUrl = "spotify:radio" });

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act
        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_on", "plafond_badkamer");
        ctx.VerifyCallService("light", "turn_on", "badkamer_spiegel");
    }

    [Fact]
    public void MotionOnAgain_LeavesTheLightsThatAreOnAlone()
    {
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        foreach (var light in new[] { "light.plafond_badkamer", "light.badkamer_spiegel" })
            ctx.HaContext.GetState(light).Returns(new EntityState { EntityId = light, State = "on" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.HaContext.DidNotReceive().CallService("light", "turn_on", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Fact]
    public void MotionOn_WhileShowering_DoesNotDimTheLights()
    {
        // Carleen still sleeps (night brightness), Vincent is showering: moving in the shower keeps the lights at 100%
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("input_boolean.douchen").Returns(new EntityState { State = "on" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.HaContext.DidNotReceive().CallService("light", "turn_on",
            Arg.Is<ServiceTarget>(t => t.EntityIds!.Contains("light.plafond_badkamer")), Arg.Any<object?>());
    }

    [Fact]
    public void OfficeMorning_LightsWorkAsDuringTheDay_WhileTheOtherStillSleeps()
    {
        // Friday 23 October 2026, 07:30 (UTC+2): Vincent's office day, he is up; Carleen still sleeps
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.SetCurrentTime(new DateTime(2026, 10, 23, 5, 30, 0, DateTimeKind.Utc));
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("input_select.werkdag_vincent_vrijdag").Returns(new EntityState { State = "Kantoor" });
        ctx.HaContext.GetState("input_datetime.opstaan_kantoor_vincent").Returns(new EntityState { State = "07:15:00" });
        ctx.HaContext.GetState("input_boolean.onvacation").Returns(new EntityState { State = "off" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("on").ToState("off");
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(3).Ticks);
        ctx.VerifyCallService("light", "turn_off", "plafond_badkamer", times: 0);

        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(3).Ticks);
        ctx.VerifyCallService("light", "turn_off", "plafond_badkamer");
    }

    [Fact]
    public void HomeWorkDay_LightsWorkAsDuringTheDay_WhileCarleenStillSleeps()
    {
        // Tuesday 10 November 2026, 09:50 (UTC+1): Vincent works at home and is up (wake-up 08:15); Carleen sleeps
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.SetCurrentTime(new DateTime(2026, 11, 10, 8, 50, 0, DateTimeKind.Utc));
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("input_select.werkdag_vincent_dinsdag").Returns(new EntityState { State = "Thuis" });
        ctx.HaContext.GetState("input_datetime.opstaan_thuiswerk_vincent").Returns(new EntityState { State = "08:15:00" });
        ctx.HaContext.GetState("input_boolean.onvacation").Returns(new EntityState { State = "off" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Not the night brightness (the default of the circadian service for night mode is lower than 20%)
        ctx.HaContext.DidNotReceive().CallService("light", "turn_on", Arg.Any<ServiceTarget?>(),
            Arg.Is<object>(d => JsonSerializer.Serialize(d, (JsonSerializerOptions?)null).Contains("\"brightness_pct\":5,")));
    }

    [Fact]
    public void BeforeTheWakeUpTime_ItIsStillNight_EvenOnAnOfficeDay()
    {
        // Friday 07:00, wake-up time 07:15: Vincent is already up, but Carleen still sleeps, so night times still apply
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.SetCurrentTime(new DateTime(2026, 10, 23, 5, 0, 0, DateTimeKind.Utc));
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("input_select.werkdag_vincent_vrijdag").Returns(new EntityState { State = "Kantoor" });
        ctx.HaContext.GetState("input_datetime.opstaan_kantoor_vincent").Returns(new EntityState { State = "07:15:00" });
        ctx.HaContext.GetState("input_boolean.onvacation").Returns(new EntityState { State = "off" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("on").ToState("off");
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(3).Ticks);

        ctx.VerifyCallService("light", "turn_off", "plafond_badkamer");
    }

    [Fact]
    public void MotionOn_DoesNothing_WhenAutomationDisabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.disablelightautomationbathroom").Returns(new EntityState { State = "on" });
        
        var spotcast = Substitute.For<ISpotcast>();
        var config = Options.Create(new AppConfig());

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act
        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyNotCallService("light.turn_on");
    }

    [Fact]
    public void MotionOff_TurnsOffLights_DuringDaytime()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        
        var spotcast = Substitute.For<ISpotcast>();
        var config = Options.Create(new AppConfig());

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act - motion goes off and stays off for 5 minutes (bathroomlightdaytime)
        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("on").ToState("off");
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(5).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_off", "plafond_badkamer");
        ctx.VerifyCallService("light", "turn_off", "badkamer_spiegel");
    }

    [Fact]
    public void MotionOff_TurnsOffLights_DuringNighttime()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_select.housemodeselect").Returns(new EntityState { State = "Night" });
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "on" }); // IsNightMode = true
        
        var spotcast = Substitute.For<ISpotcast>();
        var config = Options.Create(new AppConfig());

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act - motion goes off and stays off for 2 minutes (bathroomlightnighttime)
        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("on").ToState("off");
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(2).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_off", "plafond_badkamer");
        ctx.VerifyCallService("light", "turn_off", "badkamer_spiegel");
    }

    [Fact]
    public void Douchen_TurnsOn_ActivatesDouchingAutomation()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        
        var spotcast = Substitute.For<ISpotcast>();
        // Carleen is home (default), so SpotifyDoucheUrl is used
        var config = Options.Create(new AppConfig { SpotifyRadioNlUrl = "spotify:radio", SpotifyDoucheUrl = "spotify:douche" });

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act
        ctx.ChangeStateFor("input_boolean.douchen").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("media_player", "volume_set", "badkamer_speaker_cast");
        spotcast.Received(1).PlayRoomMusic(Arg.Any<MediaPlayerEntity>(), "spotify:douche");
        ctx.VerifyCallService("light", "turn_on", "badkamer_spiegel");
        ctx.VerifyCallService("light", "turn_on", "plafond_badkamer");
        // The rollerblind is not moved for now
        ctx.VerifyCallService("cover", "open_cover", "rollerblind_0003", times: 0);
        ctx.VerifyCallServiceWithData("tts", "cloud_say", null, new TtsCloudSayParameters { EntityId = "media_player.hele_huis", Message = "Tijd om te douchen" }); 
    }
    
    [Fact]
    public void Douchen_TurnsOn_DuringNightMode_DoesNotPlayMusic()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        var spotcast = Substitute.For<ISpotcast>();
        var config = Options.Create(new AppConfig());
        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");
        ctx.ChangeStateFor("input_boolean.douchen").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        spotcast.DidNotReceive().PlayRoomMusic(Arg.Any<MediaPlayerEntity>(), Arg.Any<string>());
        ctx.VerifyCallService("light", "turn_on", "badkamer_spiegel");
    }

    [Fact]
    public void Douchen_TurnsOff_CompletesDouchingSequence()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("media_player.badkamer_speaker_cast").Returns(new EntityState { State = "playing" });

        var spotcast = Substitute.For<ISpotcast>();
        var config = Options.Create(new AppConfig());

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act
        ctx.ChangeStateFor("input_boolean.douchen").FromState("on").ToState("off");
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(3).Ticks); // To trigger lights turning off
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        // The rollerblind is not moved for now
        ctx.VerifyCallService("cover", "close_cover", "rollerblind_0003", times: 0);
        ctx.VerifyCallService("media_player", "media_pause", "badkamer_speaker_cast");
        ctx.VerifyCallServiceWithData("tts", "cloud_say", null, new TtsCloudSayParameters { EntityId = "media_player.hele_huis", Message = "Klaar met douchen" });
        
        // After 3 minutes
        ctx.VerifyCallService("light", "turn_off", "badkamer_spiegel");
        ctx.VerifyCallService("light", "turn_off", "plafond_badkamer");
    }

    [Fact]
    public void Douchen_RemainsOnFor1Hour_StopsMediaAndTurnsOff()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.douchen").Returns(new EntityState { State = "on" }); // Remains on
        ctx.HaContext.GetState("media_player.badkamer_speaker_cast").Returns(new EntityState { State = "playing" });

        var spotcast = Substitute.For<ISpotcast>();
        var config = Options.Create(new AppConfig());

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act
        ctx.ChangeStateFor("input_boolean.douchen").FromState("off").ToState("on"); // Start douching
        ctx.AdvanceTimeBy(TimeSpan.FromHours(1).Ticks); // 1 hour passes
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("media_player", "media_stop", "badkamer_speaker_cast");
        ctx.VerifyCallService("input_boolean", "turn_off", "douchen");
        // We know it notifies but let's just assume we hit the logic.
    }

    [Fact]
    public void Douchen_SecondShowerWithinAnHour_IsNotEndedByTheFirstShowersTimer()
    {
        // Arrange - shower 1 from 0:00 to 0:20, shower 2 starts at 0:50
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.douchen").Returns(new EntityState { State = "on" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        ctx.ChangeStateFor("input_boolean.douchen").FromState("off").ToState("on");
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(20).Ticks);
        ctx.ChangeStateFor("input_boolean.douchen").FromState("on").ToState("off");
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(30).Ticks);
        ctx.ChangeStateFor("input_boolean.douchen").FromState("off").ToState("on");
        ctx.HaContext.ClearReceivedCalls();

        // Act - 1:00, when the first shower's timer would have fired
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(10).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert - the second shower is not turned off
        ctx.VerifyNotCallService("input_boolean.turn_off");
    }

    [Fact]
    public void MotionOff_TurnsOffLights_WhileSomeoneSleeps_OutsideNightMode()
    {
        // Arrange - Carleen still sleeps but the house mode is already Morning
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_select.housemodeselect").Returns(new EntityState { State = "Morning" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "on" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        // Act - motion stops; the night delay is 2 minutes
        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("on").ToState("off");
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(2).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_off", "plafond_badkamer");
    }

    [Fact]
    public void Toothbrush_TurnsOn_PlaysMusic_WhenNotNightModeAndNotDouching()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        
        var spotcast = Substitute.For<ISpotcast>();
        // Carleen is home (default), so SpotifyDoucheUrl is used for toothbrush too
        var config = Options.Create(new AppConfig { SpotifyRadioNlUrl = "spotify:radio", SpotifyDoucheUrl = "spotify:douche" });

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act
        ctx.ChangeStateFor("sensor.tandenborstel_vincent_toothbrush_state").FromState("idle").ToState("running");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("media_player", "volume_set", "badkamer_speaker_cast");
        spotcast.Received(1).PlayRoomMusic(Arg.Any<MediaPlayerEntity>(), "spotify:douche");
        ctx.VerifyCallService("media_player", "media_play", "badkamer_speaker_cast");
    }

    [Fact]
    public void Toothbrush_TurnsOff_StopsMusicAndTurnsOnBedroomLight_After30Seconds()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("media_player.badkamer_speaker_cast").Returns(new EntityState { State = "playing" });

        var spotcast = Substitute.For<ISpotcast>();
        var config = Options.Create(new AppConfig());

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act
        ctx.ChangeStateFor("sensor.tandenborstel_vincent_toothbrush_state").FromState("running").ToState("idle");
        ctx.AdvanceTimeBy(TimeSpan.FromSeconds(30).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("media_player", "media_stop", "badkamer_speaker_cast");
        ctx.VerifyCallService("light", "turn_on", "slaapkamer");
    }

    [Fact]
    public void Toothbrush_TurnsOff_DoesNotStopSpeaker_WhenNothingIsPlaying()
    {
        // Arrange - a Cast speaker fails "media_stop" when nothing is playing
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("media_player.badkamer_speaker_cast").Returns(new EntityState { State = "idle" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        // Act
        ctx.ChangeStateFor("sensor.tandenborstel_vincent_toothbrush_state").FromState("running").ToState("idle");
        ctx.AdvanceTimeBy(TimeSpan.FromSeconds(30).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert - still turns on the bedroom light, but doesn't send a stop to the idle speaker
        ctx.VerifyNotCallService("media_player.media_stop");
        ctx.VerifyCallService("light", "turn_on", "slaapkamer");
    }

    [Theory]
    [InlineData("input_boolean.sleepingcarleen")]
    [InlineData("input_boolean.sleepingvincent")]
    public void Toothbrush_TurnsOff_DoesNotTurnOnBedroomLight_WhenSomeoneSleeps(string sleepingEntity)
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState(sleepingEntity).Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("media_player.badkamer_speaker_cast").Returns(new EntityState { State = "playing" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        // Act
        ctx.ChangeStateFor("sensor.tandenborstel_vincent_toothbrush_state").FromState("running").ToState("idle");
        ctx.AdvanceTimeBy(TimeSpan.FromSeconds(30).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert - speaker stops, bedroom light stays off
        ctx.VerifyCallService("media_player", "media_stop", "badkamer_speaker_cast");
        ctx.VerifyNotCallService("light.turn_on");
    }

    [Fact]
    public void MotionOn_DoesNotTurnOnLights_WhenOnVacationWithoutHouseSitter()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.onvacation").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("input_boolean.away").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("person.timo").Returns(new EntityState { State = "not_home" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        // Act
        ctx.ChangeStateFor("binary_sensor.badkamer_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyNotCallService("light.turn_on");
    }

    [Fact]
    public void Toothbrush_TurnsOn_DoesNothing_WhenVincentNotHome()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { State = "on" });
        var spotcast = Substitute.For<ISpotcast>();
        ctx.InitApp<BathRoomLights>(spotcast, Options.Create(new AppConfig()));

        // Act
        ctx.ChangeStateFor("sensor.tandenborstel_vincent_toothbrush_state").FromState("idle").ToState("running");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        spotcast.DidNotReceiveWithAnyArgs().PlayRoomMusic(null!, null!);
        ctx.VerifyNotCallService("media_player.volume_set");
    }

    [Fact]
    public void Toothbrush_TurnsOff_DoesNothing_WhenVincentNotHome()
    {
        // Arrange - only Carleen is home
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { State = "on" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        // Act
        ctx.ChangeStateFor("sensor.tandenborstel_vincent_toothbrush_state").FromState("running").ToState("idle");
        ctx.AdvanceTimeBy(TimeSpan.FromSeconds(30).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyNotCallService("media_player.media_stop");
        ctx.VerifyNotCallService("light.turn_on");
    }

    [Fact]
    public void HueSwitch_Button1_TurnsOffLights()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        var spotcast = Substitute.For<ISpotcast>();
        var config = Options.Create(new AppConfig());

        ctx.InitApp<BathRoomLights>(spotcast, config);

        // Act
        var eventSubject = new Subject<Event>();
        ctx.HaContextMock.HaContext.Events.Returns(eventSubject);

        var eventModel = new EventModel { DeviceId = "3dcab87acc97379282b359fdf3557a52", Type = "initial_press", Subtype = 1 };
        var jsonElement = JsonSerializer.SerializeToElement(eventModel);
        
        // Let's re-init because Events subscription happens in constructor
        ctx.InitApp<BathRoomLights>(spotcast, config);
        
        eventSubject.OnNext(new Event
        {
            EventType = "hue_event",
            DataElement = jsonElement
        });

        // Assert
        ctx.VerifyCallService("light", "turn_off", "badkamer_spiegel");
        ctx.VerifyCallService("light", "turn_off", "plafond_badkamer");
    }

    [Fact]
    public void Midnight_ResetsShowerAlertMute_WhenMutedForToday()
    {
        // Arrange - Monday 2026-11-09 23:55 CET (22:55 UTC)
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.SetCurrentTime(new DateTime(2026, 11, 9, 22, 55, 0, DateTimeKind.Utc));
        ctx.HaContext.GetState("input_boolean.douchen_melding_vandaag_uit").Returns(
            new EntityState { EntityId = "input_boolean.douchen_melding_vandaag_uit", State = "on" });
        ctx.InitApp<BathRoomLights>(Substitute.For<ISpotcast>(), Options.Create(new AppConfig()));

        // Act - advance past 00:00 CET
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(6).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("input_boolean", "turn_off", "douchen_melding_vandaag_uit", times: 1);
    }
}




