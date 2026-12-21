using System.IO;
using System.Net.Http;
using System.Reactive.Concurrency;
using Automation.apps;
using Automation.Configuration;
using Automation.Repository;
using Automation.Core;
using Automation.Helpers;
using Automation.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetDaemon.Client;
using NetDaemon.Extensions.MqttEntityManager;

namespace Automation;

internal static class AppServicesExtension
{
    public static IHostBuilder AddAppServices(this IHostBuilder hostBuilder)
    {
        return hostBuilder.ConfigureServices((_, services) =>
        {
            // The actions from the first moments, kept for the ActivityRecorder (see ActivityLog.Backlog)
            services.AddSingleton(ActivityLog.Backlog);
            services.AddSingleton<IDataRepository>(provider => new DataRepository(
                    Path.Combine(
                        Directory.GetCurrentDirectory(),
                        ".storage"),
                    provider.GetRequiredService<ILogger<DataRepository>>()))
                .AddScoped<INotify>(provider =>
                    new Notify(
                        provider.GetRequiredService<IHaContext>(),
                        provider.GetRequiredService<IDataRepository>(),
                        provider.GetRequiredService<ILogger<Notify>>(),
                        provider.GetRequiredService<IOptions<AppConfig>>()))
                .AddScoped<ICircadianLightingService>(provider =>
                    new CircadianLightingService(
                        provider.GetRequiredService<IHaContext>(),
                        provider.GetRequiredService<IOptions<AppConfiguration>>(),
                        provider.GetRequiredService<ILogger<CircadianLightingService>>()))
                .AddScoped<ILivingRoomPresenceService>(provider =>
                    new LivingRoomPresenceService(
                        provider.GetRequiredService<IHaContext>(),
                        provider.GetRequiredService<IScheduler>(),
                        provider.GetRequiredService<IOptions<AppConfiguration>>(),
                        provider.GetRequiredService<ILogger<LivingRoomPresenceService>>()))
                .AddScoped<ISpotcast>(provider => new Spotcast(provider.GetRequiredService<IHaContext>(), provider.GetRequiredService<IScheduler>()))
                .AddScoped<IEntityManager>(provider =>
                    new EntityManager(
                        provider.GetRequiredService<IMqttEntityManager>(),
                        provider.GetRequiredService<IHaContext>(),
                        provider.GetRequiredService<ILogger<EntityManager>>()))
                .AddScoped<IWhatsAppMediaClient>(provider =>
                    new WhatsAppMediaClient(provider.GetRequiredService<IHttpClientFactory>()))
                .AddScoped<IAssistPipelineClient>(provider =>
                    new AssistPipelineClient(
                        provider.GetRequiredService<ILogger<AssistPipelineClient>>(),
                        provider.GetRequiredService<IOptions<HomeAssistantConnectionOptions>>()))
                .AddSingleton<IWhatsAppVoiceNoteCache, WhatsAppVoiceNoteCache>()
                .AddSingleton<ITrafficAnswers, TrafficAnswers>()
                .AddScoped<IDashboardMessageService, DashboardMessageService>()
                .AddScoped<IAppointmentRouteClient, AppointmentRouteClient>()
                .AddScoped<ITextToSpeechClient>(provider =>
                    new TextToSpeechClient(
                        provider.GetRequiredService<IHomeAssistantRunner>(),
                        provider.GetRequiredService<IHttpClientFactory>(),
                        provider.GetRequiredService<IWhatsAppVoiceNoteCache>(),
                        provider.GetRequiredService<IOptions<AppConfig>>()));
        });
    }
}
