using Automation.apps.Rooms.LivingRoom;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.Rooms;

public class GamingTests
{
    private static void SetupDefaultStates(AppTestContext ctx, string playStationState = "off")
    {
        ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { EntityId = "input_boolean.disablelightautomationlivingroom", State = "off" });
        ctx.HaContext.GetState("input_boolean.working").Returns(new EntityState { EntityId = "input_boolean.working", State = "off" });
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { EntityId = "input_boolean.awayvincent", State = "off" });
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { EntityId = "input_boolean.awaycarleen", State = "off" });
        ctx.HaContext.GetState("media_player.playstation_5").Returns(new EntityState { EntityId = "media_player.playstation_5", State = playStationState });
    }

    [Theory]
    [InlineData("off", "on")]
    [InlineData("off", "playing")]
    [InlineData("standby", "playing")]
    public void GameSetUp_TurnsOffLights_WhenPlayStationStartsPlaying(string oldState, string newState)
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();

        ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("media_player.playstation_5").Returns(new EntityState { State = oldState });

        ctx.InitApp<Gaming>();

        // Act
        ctx.ChangeStateFor("media_player.playstation_5").FromState(oldState).ToState(newState);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyNotCallService("media_player.select_source");
        ctx.VerifyNotCallService("media_player.turn_on");
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_rechts");
        ctx.VerifyCallService("light", "turn_off", "plafond_slaapkamer");
        ctx.VerifyCallService("light", "turn_off", "nachtkastje");
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_midden");
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_links");
        ctx.VerifyNotCallService("media_player.volume_set");
    }

    [Fact]
    public void GameSetUp_IgnoresLanTrackerFlaps_AndUnavailableTransitions()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("device_tracker.playstation_5_lan").Returns(new EntityState { State = "not_home" });
        ctx.HaContext.GetState("media_player.playstation_5").Returns(new EntityState { State = "unavailable" });

        ctx.InitApp<Gaming>();

        // Act
        ctx.ChangeStateFor("device_tracker.playstation_5_lan").FromState("not_home").ToState("home");
        ctx.ChangeStateFor("media_player.playstation_5").FromState("unavailable").ToState("on");
        ctx.ChangeStateFor("media_player.playstation_5").FromState("on").ToState("playing");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyNotCallService("light.turn_off");
    }

    [Fact]
    public void GameSetUp_DoesNothing_WhenAutomationDisabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();

        ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("media_player.playstation_5").Returns(new EntityState { State = "off" });

        ctx.InitApp<Gaming>();

        // Act
        ctx.ChangeStateFor("media_player.playstation_5").FromState("off").ToState("playing");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyNotCallService("media_player.turn_on");
        ctx.VerifyNotCallService("media_player.select_source");
        ctx.VerifyNotCallService("light.turn_off");
        ctx.VerifyNotCallService("media_player.volume_set");
    }

    [Fact]
    public void GameSetUp_KeepsTheBedroomLights_WhenWorkingAtHomeWithTheLaptopOn()
    {
        // Arrange - Vincent is home, the work switch is on and the work laptop is on (its sensors are only available then)
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.WithEntityState("input_boolean.working", "on");
        ctx.WithEntityState("sensor.werk_laptop_uptime", "3600");
        ctx.InitApp<Gaming>();

        // Act
        ctx.ChangeStateFor("media_player.playstation_5").FromState("off").ToState("playing");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert - living room lights go off, bedroom lights stay as they are
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_rechts", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_midden", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_links", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_slaapkamer", times: 0);
        ctx.VerifyCallService("light", "turn_off", "nachtkastje", times: 0);
    }

    [Theory]
    [InlineData("unavailable", "on", "off", "off")]   // the laptop is off
    [InlineData("3600", "off", "off", "on")]          // the laptop is on, but he is not working and Carleen is away
    [InlineData("3600", "on", "on", "off")]           // working, but not at home (the laptop entities would be unavailable too)
    public void GameSetUp_TurnsOffTheBedroomLights_WhenNotWorkingAtHomeWithTheLaptop(string laptop, string working, string awayVincent, string awayCarleen)
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.WithEntityState("input_boolean.working", working);
        ctx.WithEntityState("input_boolean.awayvincent", awayVincent);
        ctx.WithEntityState("input_boolean.awaycarleen", awayCarleen);
        ctx.WithEntityState("sensor.werk_laptop_uptime", laptop);
        ctx.InitApp<Gaming>();

        // Act
        ctx.ChangeStateFor("media_player.playstation_5").FromState("off").ToState("playing");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_off", "plafond_slaapkamer", times: 1);
        ctx.VerifyCallService("light", "turn_off", "nachtkastje", times: 1);
    }

    [Fact]
    public void GameSetUp_KeepsTheBedroomLights_WhenBothHomeWithTheWorkLaptopOn_EvenWhenNotWorking()
    {
        // Arrange - Vincent and Carleen are both home and the work laptop is on, even outside working hours
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.WithEntityState("input_boolean.working", "off");
        ctx.WithEntityState("sensor.werk_laptop_uptime", "3600");
        ctx.InitApp<Gaming>();

        // Act
        ctx.ChangeStateFor("media_player.playstation_5").FromState("off").ToState("playing");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_rechts", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_midden", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer_links", times: 1);
        ctx.VerifyCallService("light", "turn_off", "plafond_slaapkamer", times: 0);
        ctx.VerifyCallService("light", "turn_off", "nachtkastje", times: 0);
    }
}

