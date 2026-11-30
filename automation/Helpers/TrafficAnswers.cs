using Automation.Interfaces;
using Automation.Models.Traffic;

namespace Automation.Helpers;

/// <summary>
/// The link between the WhatsApp assistant and the commute app: apps do not know each other, so the commute app registers what answers a
/// question about the traffic here, and the assistant asks.
/// </summary>
public sealed class TrafficAnswers : ITrafficAnswers
{
    private volatile Func<TrafficRequest, Task<string?>>? _answerer;

    /// <inheritdoc />
    public Task<string?> AnswerAsync(TrafficRequest request) => _answerer?.Invoke(request) ?? Task.FromResult<string?>(null);

    /// <inheritdoc />
    public void Register(Func<TrafficRequest, Task<string?>> answerer) => _answerer = answerer;
}
