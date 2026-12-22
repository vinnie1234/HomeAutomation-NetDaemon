using Automation.Configuration;
using Serilog;
using Serilog.Configuration;
using Serilog.Events;

namespace Automation.CustomLogger;

public static class DiscordSinkExtensions
{
    public static LoggerConfiguration Discord(
        this LoggerSinkConfiguration loggerConfiguration,
        NetDaemonLoggingConfig? loggingConfig = null,
        IFormatProvider? formatProvider = null,
        LogEventLevel restrictedToMinimumLevel = LogEventLevel.Verbose)
    {
        return loggerConfiguration.Sink(
            new DiscordLogger(loggingConfig ?? new NetDaemonLoggingConfig(), formatProvider),
            restrictedToMinimumLevel);
    }
}