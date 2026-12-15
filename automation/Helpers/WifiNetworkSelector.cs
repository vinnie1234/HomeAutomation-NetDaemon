using System.Text.Json;
using Automation.Models.System;

namespace Automation.Helpers;

/// <summary>
/// Selects, deduplicates and orders the target WiFi networks from ASUS Router Studio
/// (<c>Het Kraaiennest</c> and <c>Beunhazen</c>), and builds candidate Supervisor/LAN URLs.
/// </summary>
public static class WifiNetworkSelector
{
    private static readonly string[] BandOrder = ["2.4GHz", "5GHz", "6GHz"];

    /// <summary>
    /// Selects <c>Het Kraaiennest</c> (main network) and <c>Beunhazen</c> (guest network) from raw router WLANs.
    /// When the same SSID shares the same password across bands (e.g. 2.4GHz + 5GHz), they are combined into one tile.
    /// </summary>
    public static IReadOnlyList<DashboardWifiNetwork> SelectTargetNetworks(IReadOnlyList<RouterStudioWlan> wlans)
    {
        if (wlans.Count == 0) return [];

        var mainKraaiennest = wlans
            .Where(w => !string.IsNullOrWhiteSpace(w.Ssid)
                        && w.Ssid.Contains("kraaiennest", StringComparison.OrdinalIgnoreCase)
                        && !w.IsGuest
                        && !w.Ssid.Contains("iot", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // Fallback if Kraaiennest was marked differently (still skip IOT if non-IOT exists)
        if (mainKraaiennest.Count == 0)
        {
            var anyKraaiennest = wlans
                .Where(w => !string.IsNullOrWhiteSpace(w.Ssid) && w.Ssid.Contains("kraaiennest", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var nonIot = anyKraaiennest.Where(w => !w.Ssid.Contains("iot", StringComparison.OrdinalIgnoreCase)).ToList();
            mainKraaiennest = nonIot.Count > 0 ? nonIot : anyKraaiennest;
        }

        var beunhazen = wlans
            .Where(w => !string.IsNullOrWhiteSpace(w.Ssid) && w.Ssid.Contains("beunhazen", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var selected = new List<DashboardWifiNetwork>();
        selected.AddRange(GroupEntries(mainKraaiennest, displayFallback: "Het Kraaiennest"));
        selected.AddRange(GroupEntries(beunhazen, displayFallback: "Beunhazen"));
        return selected;
    }

    private static IEnumerable<DashboardWifiNetwork> GroupEntries(IReadOnlyList<RouterStudioWlan> entries, string displayFallback)
    {
        if (entries.Count == 0) yield break;

        var groups = entries
            .GroupBy(w => (
                Ssid: w.Ssid.Trim(),
                Password: w.Password ?? "",
                w.IsGuest))
            .ToList();

        foreach (var group in groups)
        {
            var first = group.First();
            var bands = group
                .Select(w => w.Band)
                .Where(b => !string.IsNullOrWhiteSpace(b))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(BandRank)
                .ToArray();

            var ssid = string.IsNullOrWhiteSpace(group.Key.Ssid) ? displayFallback : group.Key.Ssid;
            var password = group.Key.Password;
            var multiGroup = groups.Count > 1 && bands.Length == 1;
            var naam = multiGroup ? $"{ssid} ({bands[0]})" : ssid;
            var slugBase = Slugify(multiGroup ? $"{ssid}-{bands[0]}" : ssid);

            yield return new DashboardWifiNetwork(
                Id: slugBase,
                Naam: naam,
                Ssid: ssid,
                Wachtwoord: password,
                Beveiliging: first.AuthMode,
                QrType: string.IsNullOrEmpty(password) ? "nopass" : "WPA",
                Gast: group.Any(w => w.IsGuest),
                Aan: group.Any(w => w.Enabled),
                Verborgen: group.All(w => w.Hidden),
                Banden: bands,
                Apparaten: group.Max(w => w.ClientsCount));
        }
    }

    private static int BandRank(string band)
    {
        var idx = Array.FindIndex(BandOrder, b => b.Equals(band, StringComparison.OrdinalIgnoreCase));
        return idx >= 0 ? idx : BandOrder.Length;
    }

    private static string Slugify(string value)
    {
        var chars = value.Trim().ToLowerInvariant()
            .Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-')
            .ToArray();
        return string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Known add-on slugs for ASUS Router Studio when Supervisor API discovery is unavailable.</summary>
    public static readonly string[] FallbackAddonSlugs = ["700d6870_asusrouter_ui", "local_asusrouter_ui"];

    /// <summary>
    /// Builds an ordered, deduplicated list of base URLs where ASUS Router Studio may be reachable.
    /// Supervisor Ingress routed through local Home Assistant URLs comes first when <c>IngressEntry</c> is present.
    /// </summary>
    public static IReadOnlyList<string> BuildCandidateBaseUrls(
        string? configuredUrl,
        SupervisorAddonInfo? addonInfo,
        string? haBaseUrl,
        int defaultPort = 8099,
        string? localHaBaseUrl = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var urls = new List<string>();

        void Add(string? raw)
        {
            var trimmed = raw?.Trim().TrimEnd('/');
            if (!string.IsNullOrEmpty(trimmed) && Uri.TryCreate(trimmed, UriKind.Absolute, out _) && seen.Add(trimmed))
                urls.Add(trimmed);
        }

        Add(configuredUrl);

        if (addonInfo is not null && !string.IsNullOrWhiteSpace(addonInfo.IngressEntry))
        {
            var entry = addonInfo.IngressEntry.Trim().TrimEnd('/');
            if (!entry.StartsWith('/')) entry = "/" + entry;
            if (!string.IsNullOrWhiteSpace(localHaBaseUrl))
            {
                Add($"{localHaBaseUrl.Trim().TrimEnd('/')}{entry}");
                if (Uri.TryCreate(localHaBaseUrl, UriKind.Absolute, out var localUri)
                    && localUri.Host.Equals("supervisor", StringComparison.OrdinalIgnoreCase))
                {
                    Add($"http://supervisor/core{entry}");
                    Add($"http://homeassistant:8123{entry}");
                }
            }
            if (!string.IsNullOrWhiteSpace(haBaseUrl))
                Add($"{haBaseUrl.Trim().TrimEnd('/')}{entry}");
        }

        if (addonInfo is not null)
        {
            var port = addonInfo.IngressPort > 0 ? addonInfo.IngressPort : defaultPort;
            if (!string.IsNullOrWhiteSpace(addonInfo.IpAddress))
                Add($"http://{addonInfo.IpAddress.Trim()}:{port}");

            if (!string.IsNullOrWhiteSpace(addonInfo.Hostname))
            {
                Add($"http://{addonInfo.Hostname.Trim()}:{port}");
                Add($"http://{addonInfo.Hostname.Trim().Replace('_', '-')}:{port}");
            }

            if (!string.IsNullOrWhiteSpace(addonInfo.Slug))
                Add($"http://{addonInfo.Slug.Trim().Replace('_', '-')}:{port}");
        }
        else
        {
            foreach (var slug in FallbackAddonSlugs)
                Add($"http://{slug.Replace('_', '-')}:{defaultPort}");
        }

        if (!string.IsNullOrWhiteSpace(localHaBaseUrl)
            && Uri.TryCreate(localHaBaseUrl, UriKind.Absolute, out var lUri)
            && !lUri.Host.Equals("supervisor", StringComparison.OrdinalIgnoreCase))
            Add($"http://{lUri.Host}:{defaultPort}");

        if (!string.IsNullOrWhiteSpace(haBaseUrl)
            && Uri.TryCreate(haBaseUrl, UriKind.Absolute, out var haUri)
            && haUri.Scheme == Uri.UriSchemeHttp
            && !haUri.Host.EndsWith(".ui.nabu.casa", StringComparison.OrdinalIgnoreCase))
            Add($"http://{haUri.Host}:{defaultPort}");

        return urls;
    }

    /// <summary>Parses a Supervisor <c>/addons</c> response payload (handles both direct and <c>data</c>-wrapped JSON).</summary>
    public static IReadOnlyList<SupervisorAddonSummary> ParseAddonList(JsonElement root)
    {
        var container = UnwrapData(root);
        if (container.ValueKind != JsonValueKind.Object || !container.TryGetProperty("addons", out var addons) || addons.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<SupervisorAddonSummary>();
        foreach (var item in addons.EnumerateArray())
        {
            var slug = GetString(item, "slug");
            if (string.IsNullOrEmpty(slug)) continue;
            list.Add(new SupervisorAddonSummary(
                Slug: slug,
                Name: GetString(item, "name") ?? "",
                State: GetString(item, "state") ?? ""));
        }
        return list;
    }

    /// <summary>Parses a Supervisor <c>/addons/{slug}/info</c> response payload (handles both direct and <c>data</c>-wrapped JSON).</summary>
    public static SupervisorAddonInfo? ParseAddonInfo(JsonElement root)
    {
        var obj = UnwrapData(root);
        if (obj.ValueKind != JsonValueKind.Object) return null;

        var slug = GetString(obj, "slug") ?? "";
        var name = GetString(obj, "name") ?? "";
        var state = GetString(obj, "state") ?? "";
        var hostname = GetString(obj, "hostname");
        var ip = GetString(obj, "ip_address");
        var port = obj.TryGetProperty("ingress_port", out var p) && p.TryGetInt32(out var portVal) ? portVal : 8099;
        var ingressEntry = GetString(obj, "ingress_entry");

        if (string.IsNullOrEmpty(slug) && string.IsNullOrEmpty(ip) && string.IsNullOrEmpty(hostname) && string.IsNullOrEmpty(ingressEntry))
            return null;

        return new SupervisorAddonInfo(slug, name, state, hostname, ip, port, ingressEntry);
    }

    /// <summary>Parses a Supervisor <c>/ingress/session</c> response payload.</summary>
    public static string? ParseIngressSession(JsonElement root)
    {
        var obj = UnwrapData(root);
        return obj.ValueKind == JsonValueKind.Object ? GetString(obj, "session") : null;
    }

    /// <summary>Finds the ASUS Router Studio add-on from Supervisor add-on summaries.</summary>
    public static SupervisorAddonSummary? FindRouterStudioAddon(IReadOnlyList<SupervisorAddonSummary> addons) =>
        addons.FirstOrDefault(a => a.Slug.EndsWith("asusrouter_ui", StringComparison.OrdinalIgnoreCase)
                                || a.Slug.EndsWith("asusrouter-ui", StringComparison.OrdinalIgnoreCase)
                                || a.Name.Contains("ASUS Router Studio", StringComparison.OrdinalIgnoreCase));

    private static JsonElement UnwrapData(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            ? data
            : root;

    private static string? GetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
}
