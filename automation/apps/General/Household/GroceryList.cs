using System.Globalization;
using System.Reactive.Concurrency;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Automation.Configuration;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Household;

/// <summary>
/// The shopping list (<c>todo.boodschappen</c>): ticks off everything on it when "Alles gehaald" (on the list) or
/// "Alle boodschappen gedaan" (on Home) is pressed. The button on Home shows an hour after Vincent or Carleen left the supermarket
/// zone, as long as something is still open (<see cref="AskHelper"/>). Walking into the zone is handled by <see cref="TodoZoneReminders"/>.
/// </summary>
[NetDaemonApp(Id = nameof(GroceryList))]
public partial class GroceryList : BaseApp
{
    /// <summary>Pressing this button ticks off every open item of the shopping list.</summary>
    public const string DoneButton = "input_button.boodschappen_alles_gehaald";

    /// <summary>On while the button on Home should show.</summary>
    public const string AskHelper = "input_boolean.boodschappen_afvinken";

    /// <summary>How long after leaving the supermarket the button on Home shows.</summary>
    public static readonly TimeSpan ShowAfter = TimeSpan.FromHours(1);

    /// <summary>Latest AH receipt sensor (lines attribute holds purchased products).</summary>
    public const string LatestReceiptSensor = "sensor.albert_heijn_huishouden_laatste_kassabon";

    /// <summary>Only receipts bought within this window automatically tick off items on the shopping list.</summary>
    public static readonly TimeSpan ReceiptMaxAge = TimeSpan.FromHours(24);

    private static readonly string[] People = ["person.vincent_maarschalkerweerd", "person.carleen"];

    private static readonly HashSet<string> NoiseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ah", "biologisch", "excellent", "terra", "bonus", "de", "het", "een", "en", "van", "met",
        "per", "voor", "los", "vers", "st", "stuks", "pak", "zak"
    };

    private static Regex? SizeRegexInstance;
    private static Regex SizeRegex() => SizeRegexInstance ??= new(
        @"\b\d+([.,]\d+)?\s*(x|g|gr|gram|kg|ml|cl|l|ltr|liter|st|stuks)?\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static Regex? NonWordRegexInstance;
    private static Regex NonWordRegex() => NonWordRegexInstance ??= new(@"[^a-z0-9 ]+", RegexOptions.Compiled);

    private readonly Dictionary<string, IDisposable> _waiting = [];
    private string? _lastReceiptId;

    public GroceryList(
        IHaContext ha,
        ILogger<GroceryList> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config)
        : base(ha, logger, notify, scheduler, config)
    {
        Entities.InputButton.BoodschappenAllesGehaald.StateChanges().Where(x => DateTimeOffset.TryParse(x.New?.State, out _))
            .Subscribe(_ => CompleteAllAsync().FireAndForget(Logger));

        foreach (var person in People)
        {
            var id = person;
            new Entity(HaContext, id).StateChanges().Where(x => x.Old?.State != x.New?.State).Subscribe(x => Moved(id, x.Old?.State, x.New?.State));
        }

        // Nothing left to do: the button goes away by itself
        Entities.Todo.Boodschappen.StateChanges().Where(x => x.New?.State == "0")
            .Subscribe(_ => Entities.InputBoolean.BoodschappenAfvinken.TurnOff());

        // Seed the already-present receipt id so restarts never re-process an older receipt
        _lastReceiptId = TryReadReceiptId(HaContext.Entity(LatestReceiptSensor).EntityState?.AttributesJson);
        HaContext.Entity(LatestReceiptSensor).StateAllChanges()
            .Subscribe(x => OnReceiptChangedAsync(x.New?.AttributesJson).FireAndForget(Logger));
    }

    /// <summary>The words that start a WhatsApp message for the shopping list: "Boodschappen melk", "AH: melk, brood".</summary>
    private static Regex? MessageRegexInstance;
    private static Regex MessageRegex() => MessageRegexInstance ??= new(@"^\s*(?:(?:boodschappenlijstje|boodschappenlijst|boodschappen|boodschap|albert\s*heijn|supermarkt|winkel|lijstje|ah)\b[\s,:;.\-–]*)+(?<rest>.+?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline);

    /// <summary>A message that is probably a chat sentence and not a list of products: a question, or very long.</summary>
    private const int MaxWordsPerItem = 6;

    /// <summary>
    /// The products in a WhatsApp message that starts with a shopping word ("Boodschappen", "AH", "Albert Heijn", "supermarkt", ...),
    /// split on commas, semicolons and new lines, or null when the message is not for the shopping list.
    /// </summary>
    public static List<string>? ParseMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('?')) return null;
        var match = MessageRegex().Match(text);
        if (!match.Success) return null;

        var items = match.Groups["rest"].Value
            .Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(i => i.Trim(' ', '.', '!'))
            .Where(i => i.Length > 0)
            .Select(i => char.ToUpper(i[0], global::System.Globalization.CultureInfo.GetCultureInfo("nl-NL")) + i[1..])
            .ToList();
        return items.Count == 0 || items.Any(i => i.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MaxWordsPerItem) ? null : items;
    }

    private static bool IsSupermarket(string? state) =>
        string.Equals(state?.Trim(), TodoZoneReminders.GroceryZone, StringComparison.OrdinalIgnoreCase);

    /// <summary>Leaving the supermarket starts the hour; going back in before it has passed stops it.</summary>
    private void Moved(string person, string? oldState, string? newState)
    {
        if (IsSupermarket(newState))
        {
            Cancel(person);
            return;
        }
        if (!IsSupermarket(oldState)) return;

        Cancel(person);
        _waiting[person] = Scheduler.Schedule(ShowAfter, () => AskAsync(person).FireAndForget(Logger));
    }

    private void Cancel(string person)
    {
        if (_waiting.Remove(person, out var pending)) pending.Dispose();
    }

    private async Task AskAsync(string person)
    {
        try
        {
            _waiting.Remove(person);
            if ((await OpenItemsAsync()).Count == 0) return;
            Entities.InputBoolean.BoodschappenAfvinken.TurnOn();
            Logger.LogInformation("An hour after the supermarket ({Person}): the button for the shopping list is shown", person);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not show the button for the shopping list");
        }
    }

    private async Task CompleteAllAsync()
    {
        try
        {
            var items = await OpenItemsAsync();
            foreach (var item in items)
                HaContext.CallService("todo", "update_item", ServiceTarget.FromEntity(TodoZoneReminders.GroceryList),
                    new Dictionary<string, object> { ["item"] = item.Id, ["status"] = "completed" });
            Entities.InputBoolean.BoodschappenAfvinken.TurnOff();
            Logger.LogInformation("Shopping list: {Count} item(s) ticked off", items.Count);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not tick off the shopping list");
        }
    }

    /// <summary>
    /// Automatically ticks off open items on the shopping list when a recent AH receipt arrives containing matching products.
    /// </summary>
    private async Task OnReceiptChangedAsync(JsonElement? attributes)
    {
        try
        {
            var id = TryReadReceiptId(attributes);
            if (string.IsNullOrEmpty(id) || string.Equals(id, _lastReceiptId, StringComparison.Ordinal))
                return;
            _lastReceiptId = id;

            if (attributes is not { ValueKind: JsonValueKind.Object } attrs) return;
            if (!attrs.TryGetProperty("date", out var dateEl) || dateEl.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(dateEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var receiptTime))
                return;

            var age = Scheduler.Now - receiptTime;
            if (age > ReceiptMaxAge || age < -TimeSpan.FromMinutes(15))
                return;

            if (!attrs.TryGetProperty("lines", out var linesEl) || linesEl.ValueKind != JsonValueKind.Array)
                return;

            var purchased = new List<string>();
            foreach (var line in linesEl.EnumerateArray())
            {
                var product = line.TryGetProperty("product", out var prodEl) ? prodEl.GetString() : null;
                var amount = line.TryGetProperty("amount", out var amtEl) && amtEl.TryGetDouble(out var d) ? d : 0;
                var category = line.TryGetProperty("category", out var catEl) ? catEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(product) || amount <= 0
                    || string.Equals(category, "Statiegeld", StringComparison.OrdinalIgnoreCase))
                    continue;
                purchased.Add(product);
            }
            if (purchased.Count == 0) return;

            var open = await OpenItemsAsync();
            if (open.Count == 0) return;

            var matched = open.Where(item => purchased.Any(line => MatchesReceiptLine(item.Summary, line))).ToList();
            if (matched.Count == 0) return;

            foreach (var item in matched)
                HaContext.CallService("todo", "update_item", ServiceTarget.FromEntity(TodoZoneReminders.GroceryList),
                    new Dictionary<string, object> { ["item"] = item.Id, ["status"] = "completed" });

            if (matched.Count == open.Count)
                Entities.InputBoolean.BoodschappenAfvinken.TurnOff();

            Logger.LogInformation("AH receipt {ReceiptId}: automatically ticked off {Count} item(s): {Items}",
                id, matched.Count, string.Join(", ", matched.Select(m => m.Summary)));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not auto-tick off shopping list from AH receipt");
        }
    }

    private static string? TryReadReceiptId(JsonElement? attributes) =>
        attributes is { ValueKind: JsonValueKind.Object } attrs
        && attrs.TryGetProperty("id", out var idEl)
        && idEl.ValueKind == JsonValueKind.String
            ? idEl.GetString()
            : null;

    /// <summary>
    /// True when an item on the shopping list matches a product line on an AH receipt (e.g. "Witte bollen" ↔ "WITTE BOLLEN",
    /// "Melk" ↔ "AH VOL MELK", or "AH Biologisch Witte landbollen" ↔ "WITTE BOLLEN").
    /// </summary>
    public static bool MatchesReceiptLine(string? todoSummary, string? receiptLine)
    {
        var todoWords = ProductTokens(todoSummary);
        var lineWords = ProductTokens(receiptLine);
        if (todoWords.Count == 0 || lineWords.Count == 0) return false;

        // Require exact word match when both sides only have a single word (so "Paprikapoeder" does not match "PAPRIKA")
        var allowPartial = todoWords.Count >= 2 || lineWords.Count >= 2;
        if (todoWords.All(w => lineWords.Any(lw => TokenMatches(w, lw, allowPartial))))
            return true;

        // Also allow matching when the user added a full AH catalog name ("AH Biologisch Witte landbollen") and the receipt uses ≥2 short words ("WITTE BOLLEN")
        return lineWords.Count >= 2 && lineWords.All(lw => todoWords.Any(w => TokenMatches(lw, w, allowPartial: true)));
    }

    private static List<string> ProductTokens(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var normalized = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        }
        var cleaned = NonWordRegex().Replace(SizeRegex().Replace(sb.ToString(), " "), " ");
        return cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 2 && !NoiseWords.Contains(w))
            .Distinct()
            .ToList();
    }

    private static bool TokenMatches(string a, string b, bool allowPartial)
    {
        if (a == b) return true;
        if (!allowPartial) return false;
        if (a.Length >= 4 && b.Length >= 4 && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal)))
            return true;
        return (a.Length >= 5 && b.Contains(a, StringComparison.Ordinal))
            || (b.Length >= 5 && a.Contains(b, StringComparison.Ordinal));
    }

    /// <summary>The ids (or the names when there is no id) and summaries of the items not done yet.</summary>
    private async Task<List<(string Id, string Summary)>> OpenItemsAsync()
    {
        const string list = TodoZoneReminders.GroceryList;
        var response = await HaContext.CallServiceWithResponseAsync("todo", "get_items", ServiceTarget.FromEntity(list),
            new Dictionary<string, object> { ["status"] = "needs_action" });
        var items = new List<(string Id, string Summary)>();
        if (response is { } root && root.TryGetProperty(list, out var entity) && entity.TryGetProperty("items", out var array))
            foreach (var item in array.EnumerateArray())
            {
                var summary = item.TryGetProperty("summary", out var sumEl) ? sumEl.GetString() : null;
                var uid = item.TryGetProperty("uid", out var uidEl) ? uidEl.GetString() : null;
                var id = uid is { Length: > 0 } ? uid : summary;
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(summary)) items.Add((id, summary));
            }
        return items;
    }
}
