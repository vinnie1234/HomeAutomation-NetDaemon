using System.Runtime.CompilerServices;

namespace Automation.Extensions;

public static class TaskExtensions
{
    extension(Task task)
    {
        /// <summary>
        /// Observes a background task so unhandled exceptions are logged rather than silently lost.
        /// </summary>
        public void FireAndForget(
            ILogger logger,
            [CallerMemberName] string caller = "",
            [CallerArgumentExpression(nameof(task))] string operation = "")
        {
            if (task.IsCompletedSuccessfully) return;

            _ = ObserveAsync(task, logger, caller, operation);
        }
    }

    private static async Task ObserveAsync(Task task, ILogger logger, string caller, string operation)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            logger.LogDebug("Background task {Operation} in {Caller} was cancelled", operation, caller);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception in background task {Operation} ({Caller})", operation, caller);
        }
    }
}
