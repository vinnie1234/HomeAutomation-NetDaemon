using System.ComponentModel.DataAnnotations;

namespace Automation.Configuration;

/// <summary>
/// Strongly-typed root mapping of config.json.
/// Registered as IOptions&lt;AppConfig&gt; via DI.
/// </summary>
public class AppConfig
{
    public string SnowyFeeder { get; set; } = "";
    public string SnowyFountain { get; set; } = "";

    [Required]
    [Url]
    public string BaseUrlHomeAssistant { get; set; } = "";

    [Url]
    public string SpotifyRadioNlUrl { get; set; } = "";
    [Url]
    public string SpotifyDoucheUrl { get; set; } = "";
    [Url]
    public string SpotifyKeukenUrl { get; set; } = "";
    /// <summary>Optional: the Christmas playlist for the Kerstmuziek button (no button without it).</summary>
    [Url]
    public string? SpotifyKerstUrl { get; set; }
    /// <summary>Optional explicit base URL for ASUS Router Studio (used when Supervisor discovery is skipped or overridden).</summary>
    public string? RouterStudioUrl { get; set; }
    public DiscordConfig Discord { get; set; } = new();
    public RoombaConfig Roomba { get; set; } = new();
    public TwitterConfig Twitter { get; set; } = new();
    public NetDaemonLoggingConfig NetDaemonLogging { get; set; } = new();
    public WhatsAppConfig Whatsapp { get; set; } = new();
}
