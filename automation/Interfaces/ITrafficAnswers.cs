using Automation.Models.Traffic;

namespace Automation.Interfaces;

/// <summary>
/// Answers a question about the traffic. The commute app (<c>CommuteReport</c>) knows the routes and reads the traffic, and registers itself here;
/// the WhatsApp assistant asks.
/// </summary>
public interface ITrafficAnswers
{
    /// <summary>
    /// Answers a question.
    /// </summary>
    /// <param name="request">The question.</param>
    /// <returns>The message to send back (the traffic, or a question about which route), or null when nothing is there to answer.</returns>
    Task<string?> AnswerAsync(TrafficRequest request);

    /// <summary>
    /// Makes the commute app the one that answers.
    /// </summary>
    /// <param name="answerer">What answers a question.</param>
    void Register(Func<TrafficRequest, Task<string?>> answerer);
}
