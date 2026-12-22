using Automation.apps.Rooms.LivingRoom;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.Rooms;

public class TvTests
{
    private static void SetupDefaultStates(AppTestContext ctx)
    {
        ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { EntityId = "input_boolean.disablelightautomationlivingroom", State = "off" });
        ctx.HaContext.GetState("input_boolean.working").Returns(new EntityState { EntityId = "input_boolean.working", State = "off" });
        ctx.HaContext.GetState("input_select.housemodeselect").Returns(new EntityState { EntityId = "input_select.housemodeselect", State = "Day" });
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { EntityId = "input_boolean.sleepingvincent", State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { EntityId = "input_boolean.sleepingcarleen", State = "off" });
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { EntityId = "input_boolean.awayvincent", State = "off" });
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { EntityId = "input_boolean.awaycarleen", State = "off" });
    }

    /// <summary>The TV goes on and stays on until the movie scene starts.</summary>
    private static void TurnTvOn(AppTestContext ctx)
    {
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.AdvanceTimeBy(Tv.TurnOnDelay.Ticks);
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);
    }

    [Fact]
    public void TvTurnsOn_ActivatesMovieScene_WhenLightAutomationsEnabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.AdvanceTimeBy(Tv.TurnOnDelay.Ticks);
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyCallService("scene", "turn_on", "woonkamer_movie_2", times: 1);
    }

    [Fact]
    public void TvTurnsOff_DoesNotTurnOnLivingRoomLights_WhenGoingToSleep()
    {
        // Arrange - the sleep routine turns all lights off and then the TV
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { EntityId = "input_boolean.sleepingvincent", State = "on" });
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert - soundbar still off, but no living room scene
        ctx.VerifyNotCallService("scene.turn_on");
        ctx.VerifyCallService("media_player", "turn_off", "av_soundbar", times: 1);
    }

    [Fact]
    public void TvTurnsOff_FromPlaying_ActivatesTheScene()
    {
        // Arrange - the TV reports "playing" while on, so it can go straight from playing to off
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("playing").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("scene", "turn_on", "woonkamerday", times: 1);
    }

    [Fact]
    public void TvTurnsOn_TurnsOffMultipleLights()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.AdvanceTimeBy(Tv.TurnOnDelay.Ticks);
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_rechts", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_midden", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_links", times: 1);
        ctx.VerifyCallService("light", "turn_off", "lampen_keuken", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_slaapkamer", times: 1);
        ctx.VerifyCallService("light", "turn_off", "nachtkastje", times: 1);
    }

    [Fact]
    public void TvTurnsOn_KeepsTheBedroomLights_WhenWorkingAtHomeWithTheLaptopOn()
    {
        // Arrange - Vincent is home, the work switch is on and the work laptop is on (its sensors are only available then)
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.WithEntityState("input_boolean.working", "on");
        ctx.WithEntityState("sensor.werk_laptop_uptime", "3600");
        ctx.InitApp<Tv>();

        // Act
        TurnTvOn(ctx);

        // Assert - the living room goes to the movie scene, the bedroom (his office) is left alone
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_rechts", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_slaapkamer", times: 0);
        ctx.VerifyCallService("light", "turn_off", "nachtkastje", times: 0);
    }

    [Theory]
    [InlineData("unavailable", "on", "off", "off")]   // the laptop is off
    [InlineData("3600", "off", "off", "on")]          // the laptop is on, but he is not working and Carleen is away
    [InlineData("3600", "on", "on", "off")]           // working, but not at home (the laptop entities would be unavailable too)
    public void TvTurnsOn_TurnsOffTheBedroomLights_WhenNotWorkingAtHomeWithTheLaptop(string laptop, string working, string awayVincent, string awayCarleen)
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.WithEntityState("input_boolean.working", working);
        ctx.WithEntityState("input_boolean.awayvincent", awayVincent);
        ctx.WithEntityState("input_boolean.awaycarleen", awayCarleen);
        ctx.WithEntityState("sensor.werk_laptop_uptime", laptop);
        ctx.InitApp<Tv>();

        // Act
        TurnTvOn(ctx);

        // Assert
        ctx.VerifyCallService("light", "turn_off", "plafond_slaapkamer", times: 1);
        ctx.VerifyCallService("light", "turn_off", "nachtkastje", times: 1);
    }

    [Fact]
    public void TvTurnsOn_KeepsTheBedroomLights_WhenBothHomeWithTheWorkLaptopOn_EvenWhenNotWorking()
    {
        // Arrange - Vincent and Carleen are both home and the work laptop is on, even outside working hours
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.WithEntityState("input_boolean.working", "off");
        ctx.WithEntityState("sensor.werk_laptop_uptime", "3600");
        ctx.InitApp<Tv>();

        // Act
        TurnTvOn(ctx);

        // Assert
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_rechts", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_slaapkamer", times: 0);
        ctx.VerifyCallService("light", "turn_off", "nachtkastje", times: 0);
    }

    [Fact]
    public void TvTurnsOn_DoesNotTurnOnTheCastSoundbar()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.AdvanceTimeBy(Tv.TurnOnDelay.Ticks);
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert - turning on av_soundbar (Google Cast) launches a cast receiver and moves the soundbar to its Wi-Fi input
        ctx.VerifyNotCallService("media_player.turn_on");
    }

    [Fact]
    public void TvTurnsOn_DoesNotSetTheVolume()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.AdvanceTimeBy(Tv.TurnOnDelay.Ticks);
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert - the volume is set once, when the soundbar turns on (the Soundbar app)
        ctx.VerifyNotCallService("media_player.volume_set");
    }

    [Fact]
    public void TvTurnsOn_DoesNothing_WhenLightAutomationsDisabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { EntityId = "input_boolean.disablelightautomationlivingroom", State = "on" });
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.AdvanceTimeBy(Tv.TurnOnDelay.Ticks);
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyNotCallService("scene.turn_on");
        ctx.VerifyNotCallService("light.turn_off");
        ctx.VerifyNotCallService("media_player.turn_on");
    }

    [Fact]
    public void TvTurnsOff_ActivatesDayScene_WhenDayMode()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_select.housemodeselect").Returns(new EntityState { EntityId = "input_select.housemodeselect", State = "Day" });
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyCallService("scene", "turn_on", "woonkamerday", times: 1);
    }

    [Fact]
    public void TvTurnsOff_ActivatesEveningScene_WhenEveningMode()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_select.housemodeselect").Returns(new EntityState { EntityId = "input_select.housemodeselect", State = "Evening" });
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyCallService("scene", "turn_on", "woonkamerevening", times: 1);
    }

    [Fact]
    public void TvTurnsOff_ActivatesMorningScene_WhenMorningMode()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_select.housemodeselect").Returns(new EntityState { EntityId = "input_select.housemodeselect", State = "Morning" });
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyCallService("scene", "turn_on", "woonkamermorning", times: 1);
    }

    [Fact]
    public void TvTurnsOff_ActivatesNightScene_WhenNightMode()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_select.housemodeselect").Returns(new EntityState { EntityId = "input_select.housemodeselect", State = "Night" });
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyCallService("scene", "turn_on", "woonkamernight", times: 1);
    }

    [Fact]
    public void TvTurnsOff_TurnsSoundbarOff()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyCallService("media_player", "turn_off", "av_soundbar", times: 1);
    }

        [Fact]
    public void TvTurnsOff_TurnsPlafondOn_WhenWorking()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.WithEntityState("input_boolean.working", "on");
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyCallService("light", "turn_on", "plafond_slaapkamer", times: 1);
    }

    [Fact]
    public void TvTurnsOff_DoesNothing_WhenLightAutomationsDisabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { EntityId = "input_boolean.disablelightautomationlivingroom", State = "on" });
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        Thread.Sleep(50);

        // Assert
        ctx.VerifyNotCallService("scene.turn_on");
        ctx.VerifyNotCallService("media_player.turn_off");
        ctx.VerifyNotCallService("switch.turn_off");
    }

    [Fact]
    public void TvFlashesOn_ForAFewSeconds_DoesNotStartTheMovieScene()
    {
        // Arrange - the TV reported "on" for 15 seconds without anyone switching it on
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<Tv>();

        // Act
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.AdvanceTimeBy(TimeSpan.FromSeconds(15).Ticks);
        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(1).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert - the lights stay as they were
        ctx.VerifyNotCallService("light.turn_off");
        ctx.VerifyNotCallService("scene.turn_on");
    }
}
