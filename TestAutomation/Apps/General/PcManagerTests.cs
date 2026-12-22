using NSubstitute;
using Automation.apps.General.Work;
using NetDaemon.HassModel.Entities;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class PcManagerTests 
{
    [Fact]
    public void PcManager_ShouldInitializeWithoutErrors()
    {
        // Arrange
        using var ctx = AppTestContext.NewWithScheduler();

        // Act
        var app = ctx.InitApp<PcManager>();

        // Assert
        Assert.NotNull(app);
    }

    [Fact]
    public void StartPcButton_ShouldTurnOnAndOffLightsAndTV()
    {
        // Arrange
        using var ctx = AppTestContext.NewWithScheduler();
        ctx.HaContext.GetState("input_button.start_pc").Returns(new EntityState { EntityId = "input_button.start_pc", State = "unknown" });
        ctx.InitApp<PcManager>();

        // Act
        ctx.ChangeStateFor("input_button.start_pc").FromState("unknown").ToState("123456");
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        ctx.VerifyCallService("light", "turn_on", "stekker_bureau", times: 1);
        ctx.VerifyCallService("light", "turn_off", "nachtkastje", times: 1);
        ctx.VerifyCallService("light", "turn_on", "plafond_slaapkamer", times: 1);
        ctx.VerifyCallService("media_player", "turn_off", "woonkamer_samsung_tv_qe65q95tctxxh", times: 1);
    }
}
