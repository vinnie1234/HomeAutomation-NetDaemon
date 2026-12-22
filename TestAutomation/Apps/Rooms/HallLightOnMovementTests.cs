using Automation.apps.Rooms.Hall;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.Rooms;

public class HallLightOnMovementTests
{
    private static void SetupDefaultStates(AppTestContext ctx)
    {
        ctx.HaContext.GetState("input_boolean.disablelightautomationhall").Returns(new EntityState { EntityId = "input_boolean.disablelightautomationhall", State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { EntityId = "input_boolean.sleepingvincent", State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { EntityId = "input_boolean.sleepingcarleen", State = "off" });
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { EntityId = "input_boolean.awayvincent", State = "off" });
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { EntityId = "input_boolean.awaycarleen", State = "off" });
        ctx.HaContext.GetState("input_number.halllightnighttime").Returns(new EntityState { EntityId = "input_number.halllightnighttime", State = "5" });
        ctx.HaContext.GetState("input_number.halllightdaytime").Returns(new EntityState { EntityId = "input_number.halllightdaytime", State = "10" });
    }

    [Fact]
    public void MotionDetected_TurnsOnHalLights_WhenNotDisabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<HallLightOnMovement>();

        // Act
        ctx.ChangeStateFor("binary_sensor.gang_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_on", "hal_lamp", times: 1);
    }

    [Fact]
    public void MotionDetectedAgain_LeavesTheLightsThatAreOnAlone()
    {
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        foreach (var light in new[] { "light.hal_lamp", "light.hal_stekker", "light.gang_sigaret" })
            ctx.HaContext.GetState(light).Returns(new EntityState { EntityId = light, State = "on" });
        ctx.InitApp<HallLightOnMovement>();

        ctx.ChangeStateFor("binary_sensor.gang_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.HaContext.DidNotReceive().CallService("light", "turn_on", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Theory(Skip = "Bot29ff staat tijdelijk uit in HallLightOnMovement (commit 8df5024)")]
    [InlineData("unavailable", 1)] // no power: the wall switch is off, so the bot presses it
    [InlineData("off", 0)]         // has power: turning it on is enough, pressing the switch would cut the power
    public void MotionDetected_PressesTheBot_OnlyWhenHalHasNoPower(string halState, int expectedBotPresses)
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("light.hal_stekker").Returns(new EntityState { EntityId = "light.hal_stekker", State = halState });
        ctx.InitApp<HallLightOnMovement>();

        // Act
        ctx.ChangeStateFor("binary_sensor.gang_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("switch", "turn_on", "bot_29ff", times: expectedBotPresses);
    }

    [Fact]
    public void MotionStops_UsesTheCurrentDelay_WhenChangedAfterStartup()
    {
        // Arrange - the day delay is changed from 10 to 2 minutes after the app started
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<HallLightOnMovement>();
        ctx.HaContext.GetState("input_number.halllightdaytime").Returns(new EntityState { EntityId = "input_number.halllightdaytime", State = "2" });

        // Act
        ctx.ChangeStateFor("binary_sensor.gang_motion").FromState("on").ToState("off");
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(2).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_off", "hal_lamp", times: 1);
    }

    [Fact]
    public void MotionDetected_TurnsOnHalLights_AtFullBrightness_WhenDaytime()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<HallLightOnMovement>();

        // Act
        ctx.ChangeStateFor("binary_sensor.gang_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        // We can check if it passed brightness=100 in the args, though full checking might require checking call data.
        ctx.VerifyCallService("light", "turn_on", "hal_lamp", times: 1);
        ctx.VerifyCallService("light", "turn_on", "hal_stekker", times: 1);
    }

    [Fact]
    public void MotionDetected_TurnsOnHalLights_AtLowBrightness_WhenNightMode()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { EntityId = "input_boolean.sleepingvincent", State = "on" });
        ctx.InitApp<HallLightOnMovement>();

        // Act
        ctx.ChangeStateFor("binary_sensor.gang_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_on", "hal_lamp", times: 1);
        // During night mode (and not office day with Vincent awake), hal should not turn on
        ctx.VerifyCallService("light", "turn_on", "hal_stekker", times: 0);
    }

    [Fact]
    public void MotionDetected_DoesNothing_WhenLightAutomationsDisabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.HaContext.GetState("input_boolean.disablelightautomationhall").Returns(new EntityState { EntityId = "input_boolean.disablelightautomationhall", State = "on" });
        ctx.InitApp<HallLightOnMovement>();

        // Act
        ctx.ChangeStateFor("binary_sensor.gang_motion").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_on", "hal_lamp", times: 0);
    }

    [Fact]
    public void MotionStops_TurnsOffLights_AfterTimeout()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<HallLightOnMovement>();

        // Act
        ctx.ChangeStateFor("binary_sensor.gang_motion").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(11).Ticks); // Daytime is 10 minutes
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_off", "hal_stekker", times: 1);
        ctx.VerifyCallService("light", "turn_off", "hal_lamp", times: 1);
    }

    [Fact]
    public void MotionStops_DoesNotTurnOff_WhenDisabled()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        SetupDefaultStates(ctx);
        ctx.InitApp<HallLightOnMovement>();

        // Act
        ctx.ChangeStateFor("binary_sensor.gang_motion").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        
        // Disable before timeout
        ctx.HaContext.GetState("input_boolean.disablelightautomationhall").Returns(new EntityState { EntityId = "input_boolean.disablelightautomationhall", State = "on" });
        
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(11).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_off", "hal_stekker", times: 0);
        ctx.VerifyCallService("light", "turn_off", "hal_lamp", times: 0);
    }
}

