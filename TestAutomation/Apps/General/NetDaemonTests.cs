using Automation.Configuration;
using Automation.Interfaces;
using Microsoft.Extensions.Options;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class NetDaemonTests
{
    private static IOptions<AppConfig> CreateConfig()
    {
        return Options.Create(new AppConfig
        {
            Discord = new DiscordConfig { Logs = "logs_channel" }
        });
    }

    [Fact]
    public async Task InitializeAsync_ShouldRestoreKoelkastColorAndNotify_WhenStorageHasColor()
    {
        // Arrange
        using var ctx = AppTestContext.NewWithScheduler();
        var storage = Substitute.For<IDataRepository>();
        var color = new List<double> { 255, 0, 0 };
        storage.Get<IReadOnlyList<double>>("NetDaemonRestart").Returns(color);
        
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { EntityId = "input_boolean.sleepingvincent", State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { EntityId = "input_boolean.sleepingcarleen", State = "off" });
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { EntityId = "input_boolean.awayvincent", State = "off" });

        // Act
        await ctx.InitAppAsync<Automation.apps.General.System.NetDaemon>(storage, CreateConfig());
        await ctx.WaitForCallNotifyAsync("notify", "discord_homeassistant");

        // Assert
        ctx.VerifyCallService("light", "turn_on", "lamp_koelkast", times: 1);
        storage.Received().Save<IReadOnlyList<double>?>("NetDaemonRestart", null);
        
        // TODO: temporarily disabled along with the speaker announcement itself, see NetDaemon.cs - re-enable together
        // ctx.VerifyCallServiceWithData("tts", "cloud_say", null, new HomeAssistantGenerated.TtsCloudSayParameters { EntityId = "media_player.hele_huis", Message = "Het huis is opnieuw opgestart" });
        ctx.VerifyCallNotify("notify", "discord_homeassistant", times: 1);
    }

    [Fact]
    public async Task InitializeAsync_ShouldNotNotifyHouse_WhenSomeoneIsSleeping()
    {
        // Arrange
        using var ctx = AppTestContext.NewWithScheduler();
        var storage = Substitute.For<IDataRepository>();
        
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { EntityId = "input_boolean.sleepingvincent", State = "on" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { EntityId = "input_boolean.sleepingcarleen", State = "off" });
        storage.Get<IReadOnlyList<double>>("NetDaemonRestart").Returns((IReadOnlyList<double>?)null);

        // Act
        await ctx.InitAppAsync<Automation.apps.General.System.NetDaemon>(storage, CreateConfig());
        await ctx.WaitForCallNotifyAsync("notify", "discord_homeassistant");

        // Assert
        ctx.VerifyCallNotify("notify", "discord_homeassistant", times: 1); 
    }

    [Fact]
    public async Task RestartNetdaemonButton_ShouldTriggerRestartSequence()
    {
        // Arrange
        using var ctx = AppTestContext.NewWithScheduler();
        var storage = Substitute.For<IDataRepository>();
        
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { EntityId = "input_boolean.sleepingvincent", State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { EntityId = "input_boolean.sleepingcarleen", State = "off" });
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { EntityId = "input_boolean.awayvincent", State = "off" });

        await ctx.InitAppAsync<Automation.apps.General.System.NetDaemon>(storage, CreateConfig());

        ctx.HaContext.GetState("input_button.restartnetdaemon").Returns(new EntityState { EntityId = "input_button.restartnetdaemon", State = "unknown" });

        // Reset the mock to clear initialization calls
        ctx.HaContext.ClearReceivedCalls();

        // Act
        // Create state change for button press
        ctx.ChangeStateFor("input_button.restartnetdaemon").FromState("unknown").ToState("12345");
        ctx.HaContextMock.ProcessPendingOperations();
        await Task.Delay(100);

        ctx.AdvanceTimeBy(TimeSpan.FromSeconds(5).Ticks);

        // Assert
        storage.Received().Save("NetDaemonRestart", Arg.Any<object>());
        ctx.VerifyCallService("light", "turn_on", "lamp_koelkast", times: 1);
        ctx.VerifyCallServiceWithData("tts", "cloud_say", null, new HomeAssistantGenerated.TtsCloudSayParameters { EntityId = "media_player.hele_huis", Message = "Het huis wordt opnieuw opgestart" });
        ctx.VerifyCallNotify("hassio", "addon_restart", times: 1);
    }

    [Fact]
    public async Task RestartNetdaemonButton_DoesNotAnnounceThroughSpeakers_WhenVincentNotHome()
    {
        // Arrange
        using var ctx = AppTestContext.NewWithScheduler();
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { EntityId = "input_boolean.awayvincent", State = "on" });
        await ctx.InitAppAsync<Automation.apps.General.System.NetDaemon>(Substitute.For<IDataRepository>(), CreateConfig());
        ctx.HaContext.ClearReceivedCalls();

        // Act
        ctx.ChangeStateFor("input_button.restartnetdaemon").FromState("unknown").ToState("12345");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.AdvanceTimeBy(TimeSpan.FromSeconds(5).Ticks);

        // Assert - still restarts, but without the announcement
        ctx.VerifyNotCallService("tts.cloud_say");
        ctx.VerifyCallNotify("hassio", "addon_restart", times: 1);
    }
    
    [Fact]
    public async Task Dispose_ShouldNotifyDiscord()
    {
        // Arrange
        using var ctx = AppTestContext.NewWithScheduler();
        var storage = Substitute.For<IDataRepository>();
        
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { EntityId = "input_boolean.sleepingvincent", State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { EntityId = "input_boolean.sleepingcarleen", State = "off" });

        var app = await ctx.InitAppAsync<Automation.apps.General.System.NetDaemon>(storage, CreateConfig());
        // The Discord message from init is sent in the background: wait for it before clearing, so it can't arrive later
        await ctx.WaitForCallNotifyAsync("notify", "discord_homeassistant");
        ctx.HaContext.ClearReceivedCalls();

        // Act
        app.Dispose();
        await ctx.WaitForCallNotifyAsync("notify", "discord_homeassistant");

        // Assert
        ctx.VerifyCallNotify("notify", "discord_homeassistant", times: 1);
    }
}



