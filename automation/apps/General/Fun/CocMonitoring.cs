using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Models.COC;
using Automation.Models.DiscordNotificationModels;
using Automation.Models.Twitter;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Fun;

[NetDaemonApp(Id = nameof(CocMonitoring))]
public class CocMonitoring : BaseApp
{
    private readonly IHttpClientFactory _httpClientFactory;

    public CocMonitoring(
        IHaContext haContext,
        ILogger<CocMonitoring> logger,
        INotify notify,
        IScheduler scheduler,
        IDataRepository dataRepository,
        IOptions<AppConfig> config,
        IHttpClientFactory httpClientFactory)
        : base(haContext, logger, notify, scheduler, config)
    {
        _httpClientFactory = httpClientFactory;
        var discordChannel = AppConfig.Discord.Coc;
        var bearerToken = AppConfig.Twitter.BearerToken;

        Scheduler.RunDaily(TimeSpan.Parse("07:00:00", new CultureInfo("nl-Nl")),
            () => GetTweets(bearerToken, discordChannel, dataRepository));
        Scheduler.RunDaily(TimeSpan.Parse("19:00:00", new CultureInfo("nl-Nl")),
            () => GetTweets(bearerToken, discordChannel, dataRepository));
    }

    private void GetTweets(string bearerToken, string discordChannel, IDataRepository dataRepository)
    {
        var lastRunTime = dataRepository.Get<string>("COC_LAST_RUN_TIME");
        var now = Scheduler.NowNl();

        if (!string.IsNullOrEmpty(lastRunTime) && DateTime.TryParse(lastRunTime, out var lastRun) && lastRun.Date == now.Date)
        {
            var currentHour = now.Hour;
            switch (lastRun.Hour)
            {
                case 7 when currentHour < 19:
                    Logger.LogDebug("GetTweets already executed today at 07:00, skipping until 19:00");
                    return;
                case 19:
                    Logger.LogDebug("GetTweets already executed today at 19:00, skipping until tomorrow");
                    return;
            }
        }

        // Only allow execution around the scheduled 07:00 or 19:00 windows
        var currentTime = now.TimeOfDay;
        if (!(currentTime >= TimeSpan.FromHours(5) && currentTime < TimeSpan.FromHours(8)) &&
            !(currentTime >= TimeSpan.FromHours(17) && currentTime < TimeSpan.FromHours(20)))
        {
            Logger.LogWarning("GetTweets can only run between 05:00-08:00 or 17:00-20:00, current time: {Time}", now.ToString("HH:mm:ss"));
            return;
        }

        const string twitterUserId = "1671940215013867529";
        var idListModel = dataRepository.Get<List<CocModel>>("COC_TWEET_ID_LIST") ?? [];

        try
        {
            var client = _httpClientFactory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.twitter.com/2/users/{twitterUserId}/tweets");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

            using var response = client.Send(request);
            if (response.IsSuccessStatusCode)
            {
                var content = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!string.IsNullOrEmpty(content))
                {
                    var twitterModel = JsonSerializer.Deserialize<TweetResponse>(content);
                    if (twitterModel?.Data != null)
                        foreach (var tweet in twitterModel.Data)
                            if (tweet.Id != null && idListModel.All(x => x.Id != tweet.Id))
                            {
                                SendToDiscord(discordChannel, tweet);
                                idListModel.Add(new CocModel
                                {
                                    Id = tweet.Id,
                                    InertDate = now.DateTime
                                });
                            }
                }
                dataRepository.Save("COC_TWEET_ID_LIST", idListModel);
            }
            else
            {
                Logger.LogWarning("Twitter API returned {StatusCode} while checking COC tweets", response.StatusCode);
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to fetch COC tweets from Twitter API");
        }

        dataRepository.Save("COC_LAST_RUN_TIME", now.ToString("yyyy-MM-dd HH:mm:ss"));
    }


    private void SendToDiscord(string discordChannel, Tweet tweet)
    {
        if (tweet.Text != null)
        {
            var url = UrlExtractor.ExtractUrls(tweet.Text);
            
            var discordModel = new DiscordNotificationModel
            {
                Embed = new Embed
                {
                    Title = "New Tweet",
                    Url = url.FirstOrDefault(),
                    Thumbnail = new Location("https://www.pngitem.com/pimgs/m/32-325072_logo-coc-png-clash-of-clans-logo-transparent.png"),
                    Description = tweet.Text
                },
                Urls = [.. url]
            };

            Notify.NotifyDiscord("", [discordChannel], discordModel);
        }
    }
}
