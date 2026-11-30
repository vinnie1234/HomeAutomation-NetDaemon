using System.Text.Json.Serialization;

namespace Automation.Models.WhatsApp;

/// <summary>
/// An emoji reaction to a message (the <c>reactionMessage</c> of a WhatsApp message, in the shape WhatsApp Web uses).
/// </summary>
public record WhatsAppReactionMessage
{
    /// <summary>Gets the emoji of the reaction; empty when a reaction is taken away.</summary>
    [JsonPropertyName("text")]
    public string? Text { get; init; }
}
