using Automation.apps.Rooms.LivingRoom;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.Rooms;

public class GamingTests
{
    [Fact]
    public void GameSetUp_TurnsOnDevicesAndOffLights_WhenAutomationEnabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        
        ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("device_tracker.sony").Returns(new EntityState { State = "not_home" });
        
        ctx.InitApp<Gaming>();

        // Act
        ctx.ChangeStateFor("device_tracker.sony").FromState("not_home").ToState("home");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        // The LocalThings TV has no HDMI source, so no source is chosen: the PS5 wakes the TV over HDMI-CEC
        ctx.VerifyNotCallService("media_player.select_source");
        ctx.VerifyNotCallService("media_player.turn_on");
        ctx.VerifyCallService("light", "turn_off", "plafond_woonkamer");
        ctx.VerifyCallService("light", "turn_off", "plafondslaapkamer");
        ctx.VerifyCallService("light", "turn_off", "nachtkastje");
        ctx.VerifyCallService("light", "turn_off", "hue_filament_bulb_1");
        ctx.VerifyCallService("light", "turn_off", "hue_filament_bulb_2");
        ctx.VerifyNotCallService("media_player.volume_set");
    }

    [Fact]
    public void GameSetUp_DoesNothing_WhenAutomationDisabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        
        ctx.HaContext.GetState("input_boolean.disablelightautomationlivingroom").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("device_tracker.sony").Returns(new EntityState { State = "not_home" });
        
        ctx.InitApp<Gaming>();

        // Act
        ctx.ChangeStateFor("device_tracker.sony").FromState("not_home").ToState("home");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyNotCallService("media_player.turn_on");
        ctx.VerifyNotCallService("media_player.select_source");
        ctx.VerifyNotCallService("light.turn_off");
        ctx.VerifyNotCallService("media_player.volume_set");
    }
}

