using System.Collections.Concurrent;
using Automation.Configuration;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;
using Discord;
using Discord.Webhook;
using Color = Discord.Color;

namespace Automation.CustomLogger;

/// <summary>
/// Sends Serilog events to Discord webhooks, caching one client per URL to avoid socket exhaustion.
/// </summary>
public sealed class DiscordLogger(
    NetDaemonLoggingConfig config,
    IFormatProvider? formatProvider = null) : ILogEventSink, IDisposable
{
    private const int MaxPendingMessages = 50;

    private readonly ConcurrentDictionary<string, DiscordWebhookClient> _webhookClients = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private int _pendingMessages;
    private volatile bool _disposed;

    public void Emit(LogEvent logEvent)
    {
        if (_disposed) return;

        var url = GetWebhookUrl(logEvent.Exception != null ? null : logEvent.Level);
        if (string.IsNullOrWhiteSpace(url)) return;

        // During a burst of errors Discord rate limits the webhook: drop overflow rather than queuing unbounded work
        if (Interlocked.Increment(ref _pendingMessages) > MaxPendingMessages)
        {
            Interlocked.Decrement(ref _pendingMessages);
            return;
        }

        _ = SendQueuedAsync(logEvent);
    }

    private async Task SendQueuedAsync(LogEvent logEvent)
    {
        try
        {
            // Serialize sends per sink so events arrive in order and don't all hit the rate limit at once
            await _sendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                await SendMessageAsync(logEvent).ConfigureAwait(false);
            }
            finally
            {
                if (!_disposed)
                    _sendLock.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            // Host is shutting down and disposed the sink while a queued log was starting
        }
        catch (Exception ex)
        {
            SelfLog.WriteLine("Unexpected error in DiscordLogger background send: {0}", ex.Message);
        }
        finally
        {
            Interlocked.Decrement(ref _pendingMessages);
        }
    }

    private DiscordWebhookClient GetOrCreateClient(string webhookUrl) =>
        _webhookClients.GetOrAdd(webhookUrl, url => new DiscordWebhookClient(url));

    private async Task SendMessageAsync(LogEvent logEvent)
    {
        var embedBuilder = new EmbedBuilder();

        try
        {
            if (logEvent.Exception != null)
            {
                var webHook = GetOrCreateClient(GetWebhookUrl());
                embedBuilder.Color = Color.DarkRed;
                embedBuilder.WithTitle(":o: Exception");
                embedBuilder.AddField("Type:", $"```{logEvent.Exception.GetType().FullName}```");
                embedBuilder.AddField("Message:", FormatMessage(logEvent.Exception.Message, 240));
                embedBuilder.AddField("StackTrace:", FormatMessage(logEvent.Exception.StackTrace ?? string.Empty, EmbedFieldBuilder.MaxFieldValueLength));

                await webHook.SendMessageAsync(null, false, [embedBuilder.Build()]).ConfigureAwait(false);
            }
            else
            {
                var webHook = GetOrCreateClient(GetWebhookUrl(logEvent.Level));
                var message = FormatMessage(logEvent.RenderMessage(formatProvider), 240);

                ApplyEmbedLevel(logEvent.Level, embedBuilder);
                embedBuilder.Description = message;

                await webHook.SendMessageAsync(null, false, [embedBuilder.Build()]).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            try
            {
                var fallbackUrl = GetWebhookUrl();
                if (!string.IsNullOrWhiteSpace(fallbackUrl))
                    await GetOrCreateClient(fallbackUrl).SendMessageAsync($"ooo snap, {ex.Message}").ConfigureAwait(false);
            }
            catch (Exception fallbackEx)
            {
                // Discord itself is unreachable: report it to Serilog's own diagnostics instead of losing it
                SelfLog.WriteLine("Could not send log event to Discord: {0}; fallback failed too: {1}", ex.Message, fallbackEx.Message);
            }
        }
    }

    private static void ApplyEmbedLevel(LogEventLevel level, EmbedBuilder embed)
    {
        (embed.Title, embed.Color) = level switch
        {
            LogEventLevel.Verbose     => (":loud_sound: Verbose", Color.LightGrey),
            LogEventLevel.Debug       => (":mag: Debug", Color.LightGrey),
            LogEventLevel.Information => (":information_source: Information", new Color(0, 186, 255)),
            LogEventLevel.Warning     => (":warning: Warning", new Color(255, 204, 0)),
            LogEventLevel.Error       => (":x: Error", new Color(255, 0, 0)),
            LogEventLevel.Fatal       => (":skull_crossbones: Fatal", Color.DarkRed),
            _                         => throw new ArgumentOutOfRangeException(nameof(level), level, null)
        };
    }

    /// <summary>
    /// Formats a message as a code block of at most <paramref name="maxLength"/> characters
    /// (Discord rejects embed field values longer than 1024 characters).
    /// </summary>
    private static string FormatMessage(string message, int maxLength)
    {
        const string codeBlock = "```";
        const string truncated = " ...";

        if (string.IsNullOrWhiteSpace(message))
            return message;

        var maxContentLength = maxLength - 2 * codeBlock.Length;
        if (message.Length > maxContentLength)
            message = $"{message[..(maxContentLength - truncated.Length)]}{truncated}";

        return $"{codeBlock}{message}{codeBlock}";
    }

    private string GetWebhookUrl(LogEventLevel? level = null) =>
        level switch
        {
            LogEventLevel.Verbose     => config.Debug,
            LogEventLevel.Debug       => config.Debug,
            LogEventLevel.Information => config.Information,
            LogEventLevel.Warning     => config.Warning,
            LogEventLevel.Error       => config.Error,
            LogEventLevel.Fatal       => config.Exception,
            null                      => config.Exception,
            _                         => throw new ArgumentOutOfRangeException(nameof(level), level, null)
        };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var client in _webhookClients.Values) client.Dispose();
        _webhookClients.Clear();
        _sendLock.Dispose();
    }
}