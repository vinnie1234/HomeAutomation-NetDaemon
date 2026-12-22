namespace Automation.Configuration;

/// <summary>
/// NetDaemon logging webhook configuration, bound from config.json.
/// </summary>
public class NetDaemonLoggingConfig
{
    public string Debug { get; set; } = "";
    public string Information { get; set; } = "";
    public string Warning { get; set; } = "";
    public string Error { get; set; } = "";
    public string Exception { get; set; } = "";
}
