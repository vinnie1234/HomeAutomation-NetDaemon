using Automation.Extensions;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace TestAutomation.Extensions;

public class TaskExtensionsTests
{
    [Fact]
    public async Task FireAndForget_WhenTaskFaults_LogsErrorInsteadOfGoingUnobserved()
    {
        var logger = Substitute.For<ILogger>();
        var exception = new InvalidOperationException("boom");

        Task.FromException(exception).FireAndForget(logger);
        await Task.Delay(50);

        logger.Received().Log(
            LogLevel.Error,
            Arg.Any<EventId>(),
            Arg.Any<object>(),
            exception,
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public void FireAndForget_WhenTaskCompletedSuccessfully_DoesNotLogError()
    {
        var logger = Substitute.For<ILogger>();

        Task.CompletedTask.FireAndForget(logger);

        logger.DidNotReceive().Log(
            LogLevel.Error,
            Arg.Any<EventId>(),
            Arg.Any<object>(),
            Arg.Any<Exception?>(),
            Arg.Any<Func<object, Exception?, string>>());
    }
}
