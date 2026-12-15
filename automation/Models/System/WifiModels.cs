using System.Text.Json.Serialization;
using NetDaemon.Client.HomeAssistant.Model;

namespace Automation.Models.System;

/// <summary>
/// WebSocket command for querying the Home Assistant Supervisor API.
/// </summary>
public sealed record SupervisorApiCommand : CommandMessage
{
    public SupervisorApiCommand(string endpoint, string method = "get", object? data = null)
    {
        Type = "supervisor/api";
        Endpoint = endpoint;
        Method = method;
        Data = data;
    }

    [JsonPropertyName("endpoint")]
    public string Endpoint { get; init; }

    [JsonPropertyName("method")]
    public string Method { get; init; }

    [JsonPropertyName("data")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Data { get; init; }
}

/// <summary>Summary entry of a Home Assistant add-on from <c>/addons</c>.</summary>
public sealed record SupervisorAddonSummary(string Slug, string Name, string State);

/// <summary>Detailed add-on info from <c>/addons/{slug}/info</c>.</summary>
public sealed record SupervisorAddonInfo(
    string Slug,
    string Name,
    string State,
    string? Hostname,
    string? IpAddress,
    int IngressPort,
    string? IngressEntry = null);

/// <summary>Raw WLAN entry returned by ASUS Router Studio <c>/api/snapshot</c>.</summary>
public sealed record RouterStudioWlan
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("band")]
    public string Band { get; init; } = "2.4GHz";

    [JsonPropertyName("slot")]
    public int Slot { get; init; }

    [JsonPropertyName("ssid")]
    public string Ssid { get; init; } = "";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }

    [JsonPropertyName("is_guest")]
    public bool IsGuest { get; init; }

    [JsonPropertyName("hidden")]
    public bool Hidden { get; init; }

    [JsonPropertyName("auth_mode")]
    public string AuthMode { get; init; } = "WPA2/WPA3-Personal";

    [JsonPropertyName("password")]
    public string? Password { get; init; }

    [JsonPropertyName("clients_count")]
    public int ClientsCount { get; init; }
}

/// <summary>Connection metadata block returned by ASUS Router Studio <c>/api/snapshot</c>.</summary>
public sealed record RouterStudioConnection
{
    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "live";

    [JsonPropertyName("connected")]
    public bool Connected { get; init; } = true;

    [JsonPropertyName("last_updated")]
    public string? LastUpdated { get; init; }
}

/// <summary>Subset of <c>RouterSnapshot</c> needed to publish WiFi QR data.</summary>
public sealed record RouterStudioSnapshot
{
    [JsonPropertyName("connection")]
    public RouterStudioConnection? Connection { get; init; }

    [JsonPropertyName("wlans")]
    public IReadOnlyList<RouterStudioWlan> Wlans { get; init; } = [];
}

/// <summary>Deduplicated WiFi network published to <c>sensor.wifi_netwerken</c>.</summary>
public sealed record DashboardWifiNetwork(
    string Id,
    string Naam,
    string Ssid,
    string Wachtwoord,
    string Beveiliging,
    string QrType,
    bool Gast,
    bool Aan,
    bool Verborgen,
    IReadOnlyList<string> Banden,
    int Apparaten);
