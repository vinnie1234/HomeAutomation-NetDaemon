using System.Net;
using System.Net.Http;
using Automation.apps.General.Fun;
using Automation.Configuration;
using Automation.Interfaces;
using Automation.Models.COC;
using Microsoft.Extensions.Options;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class CocMonitoringTests
{
    private static IHttpClientFactory CreateFakeHttpClientFactory(HttpStatusCode statusCode = HttpStatusCode.Unauthorized)
    {
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new StubMessageHandler(statusCode)));
        return factory;
    }

    private sealed class StubMessageHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            new(statusCode);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(statusCode));
    }

    [Fact]
    public void Scheduler_TriggersAt7AM_SavesRunTime_WhenNoTweets()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        var storage = Substitute.For<IDataRepository>();
        var config = Options.Create(new AppConfig 
        { 
            Discord = new DiscordConfig { Coc = "coc_channel" },
            Twitter = new TwitterConfig { BearerToken = "fake_token" }
        });


        // We assume last run time is empty
        storage.Get<string>("COC_LAST_RUN_TIME").Returns((string?)null);
        storage.Get<List<CocModel>>("COC_TWEET_ID_LIST").Returns([]);

        ctx.InitApp<CocMonitoring>(storage, config, CreateFakeHttpClientFactory());

        // Act
        // Advance to 07:00:00 to trigger the morning schedule
        ctx.AdvanceTimeBy(TimeSpan.FromHours(7).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        // Since twitter returns 401, it shouldn't save new tweets, but it MUST save the last run time
        storage.Received().Save("COC_LAST_RUN_TIME", Arg.Is<string>(s => true));
    }

    [Fact]
    public void Scheduler_TriggersAt7AM_SkipsIfAlreadyRanAt7AM()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        var storage = Substitute.For<IDataRepository>();
        var config = Options.Create(new AppConfig 
        { 
            Discord = new DiscordConfig { Coc = "coc_channel" },
            Twitter = new TwitterConfig { BearerToken = "fake_token" }
        });

        var initialTime = new DateTime(2023, 1, 1, 6, 59, 0);
        ctx.SetCurrentTime(initialTime);

        // Set that it already ran at 7 AM today
        storage.Get<string>("COC_LAST_RUN_TIME").Returns("2023-01-01 07:15:00");
        
        ctx.InitApp<CocMonitoring>(storage, config, CreateFakeHttpClientFactory());

        // Act
        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(1).Ticks);

        // Assert
        // It shouldn't save the run time again because it's skipped
        storage.DidNotReceive().Save("COC_LAST_RUN_TIME", Arg.Any<string>());
    }
    
    [Fact]
    public void Scheduler_TriggersAt7PM_RunsIfLastRunWas7AM()
    {
        // Arrange
        var ctx = AppTestContext.NewWithScheduler();
        var storage = Substitute.For<IDataRepository>();
        var config = Options.Create(new AppConfig 
        { 
            Discord = new DiscordConfig { Coc = "coc_channel" },
            Twitter = new TwitterConfig { BearerToken = "fake_token" }
        });


        // Last run was 7 AM today
        storage.Get<string>("COC_LAST_RUN_TIME").Returns("2023-01-01 07:00:00");
        
        ctx.InitApp<CocMonitoring>(storage, config, CreateFakeHttpClientFactory());

        // Act
        ctx.AdvanceTimeBy(TimeSpan.FromHours(19).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        // Assert
        // Should run again at 19:00
        storage.Received().Save("COC_LAST_RUN_TIME", Arg.Is<string>(s => true));
    }
}




