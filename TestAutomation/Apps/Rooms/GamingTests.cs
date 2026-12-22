using Automation.apps.Rooms.LivingRoom;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.Rooms;

public class GamingTests
{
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
}

