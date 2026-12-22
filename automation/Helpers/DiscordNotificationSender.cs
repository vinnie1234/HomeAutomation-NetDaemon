using System.Net.Http;
using System.Net.Sockets;
using Automation.Models.DiscordNotificationModels;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;

namespace Automation.Helpers;

/// <summary>
/// Sends Discord notifications through Home Assistant with retry and circuit-breaker protection.
/// </summary>
internal sealed class DiscordNotificationSender
{
    private readonly IServices _services;
    private readonly ILogger _logger;
    private readonly ResiliencePipeline _pipeline;

    public DiscordNotificationSender(IServices services, ILogger logger)
    {
        _services = services;
        _logger = logger;
        _pipeline = CreatePipeline();
    }

    public async Task SendAsync(string message, string[] target, DiscordNotificationModel? data = null)
    {
        try
        {
            await _pipeline.ExecuteAsync(async ct =>
            {
                await Task.Run(() => _services.Notify.DiscordHomeassistant(message, "", target, data), ct);
            });

            _logger.LogDebug("Discord notification sent successfully to channels: {Channels}", string.Join(", ", target));
        }
        catch (ObjectDisposedException)
        {
            // NetDaemon is stopping and has already disposed the Home Assistant context
            _logger.LogDebug("Discord notification skipped: NetDaemon is shutting down");
        }
        catch (BrokenCircuitException)
        {
            _logger.LogWarning("Discord notification blocked by circuit breaker - service may be unavailable");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Discord notification after all retry attempts");
        }
    }

    private ResiliencePipeline CreatePipeline() =>
        new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                ShouldHandle = new PredicateBuilder()
                    .Handle<HttpRequestException>()
                    .Handle<TaskCanceledException>()
                    .Handle<TimeoutException>()
                    .Handle<SocketException>(),
                MaxRetryAttempts = 2,
                Delay = TimeSpan.FromSeconds(1),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                OnRetry = args =>
                {
                    _logger.LogWarning("Discord notification retry {AttemptNumber} after {Delay}ms due to: {Exception}",
                        args.AttemptNumber, args.RetryDelay.TotalMilliseconds, args.Outcome.Exception?.Message ?? "Unknown error");
                    return ValueTask.CompletedTask;
                }
            })
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                ShouldHandle = new PredicateBuilder()
                    .Handle<HttpRequestException>()
                    .Handle<TaskCanceledException>()
                    .Handle<TimeoutException>(),
                FailureRatio = 0.6,
                SamplingDuration = TimeSpan.FromSeconds(30),
                MinimumThroughput = 3,
                BreakDuration = TimeSpan.FromMinutes(1),
                OnOpened = args =>
                {
                    _logger.LogWarning("Discord notification circuit breaker opened for {Duration} due to: {Exception}",
                        args.BreakDuration, args.Outcome.Exception?.Message ?? "Unknown error");
                    return ValueTask.CompletedTask;
                },
                OnClosed = _ =>
                {
                    _logger.LogInformation("Discord notification circuit breaker closed");
                    return ValueTask.CompletedTask;
                },
                OnHalfOpened = _ =>
                {
                    _logger.LogInformation("Discord notification circuit breaker half-open - testing service");
                    return ValueTask.CompletedTask;
                }
            })
            .Build();
}
