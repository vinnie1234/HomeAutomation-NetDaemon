using Automation.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Automation.CustomLogger;

public static class CustomLoggingProvider
{
    public static IHostBuilder UseCustomLogging(this IHostBuilder builder)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json")
            .AddJsonFile("config.json", optional: true, reloadOnChange: false)
            .Build();

        var loggingConfig = configuration
            .GetSection("NetDaemonLogging")
            .Get<NetDaemonLoggingConfig>() ?? new NetDaemonLoggingConfig();

        var logger = new LoggerConfiguration()
            .ReadFrom.Configuration(configuration)
            .WriteTo.Discord(loggingConfig)
            .CreateLogger();

        return builder.UseSerilog(logger);
    }
}