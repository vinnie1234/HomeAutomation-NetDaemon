using System.Text;
using System.Text.Json;
using Automation.Models.WhatsApp;

namespace Automation.Helpers;

/// <summary>What a message asks for, as far as the assistant handles it itself.</summary>
public enum MessageIntentKind
{
    /// <summary>Anything else: it goes to the conversation agent.</summary>
    Normal,

    /// <summary>The message asks to forward the last reply to the other person.</summary>
    Forward,

    /// <summary>The message asks about the traffic or a route.</summary>
    Traffic,

    /// <summary>The message wants to post a message on the Home dashboard.</summary>
    DashboardMessage,

    /// <summary>The message wants to speak an announcement over the house speakers.</summary>
    Announcement
}

/// <summary>
/// What a message asks about the traffic, as the AI understood it. A value that the message does not say is <c>onbekend</c> (or empty), and the
/// assistant then decides from where the person is and what day it is.
/// </summary>
/// <param name="Who">Whose trip it is: <c>zelf</c> (the sender), <c>vincent</c> or <c>carleen</c>.</param>
/// <param name="Direction">Which way: <c>naar_kantoor</c>, <c>naar_huis</c> or <c>onbekend</c>.</param>
/// <param name="Mode">By which means: <c>auto</c>, <c>ov</c>, <c>beide</c> or <c>onbekend</c>.</param>
/// <param name="Route">The name of a place or route the message names (for example "hockey"), or null.</param>
/// <param name="ShowRoutes">Whether the sender wants to know which routes there are.</param>
public sealed record TrafficQuestion(string Who, string Direction, string Mode, string? Route, bool ShowRoutes);

/// <summary>A dashboard message extracted from a WhatsApp message.</summary>
public sealed record DashboardMessageRequest(string Text, string Recipient, string? DurationOrEndTime);

/// <summary>A spoken announcement extracted from a WhatsApp message.</summary>
public sealed record AnnouncementRequest(string Text, string Room);

/// <summary>
/// The AI's reading of a message.
/// </summary>
/// <param name="Kind">What the message asks for.</param>
/// <param name="Traffic">For <see cref="MessageIntentKind.Traffic"/> what it asks, otherwise null.</param>
/// <param name="DashboardMessage">For <see cref="MessageIntentKind.DashboardMessage"/> what to post, otherwise null.</param>
/// <param name="Announcement">For <see cref="MessageIntentKind.Announcement"/> what to announce, otherwise null.</param>
public sealed record MessageIntent(
    MessageIntentKind Kind,
    TrafficQuestion? Traffic = null,
    DashboardMessageRequest? DashboardMessage = null,
    AnnouncementRequest? Announcement = null);

/// <summary>
/// Lets the AI read a message that is not a fixed sentence: the prompt to send to the conversation agent, and the reading of what it answers
/// (a JSON object, or, as before, the single word DOORSTUREN or NORMAAL).
/// </summary>
public static class MessageIntentReader
{
    /// <summary>The word the agent answers with for a request to forward the last reply (the answer before there were more intents).</summary>
    public const string ForwardKeyword = "DOORSTUREN";

    /// <summary>The longest part of an earlier reply that is sent along: a traffic message is long, and only its start tells what it was about.</summary>
    private const int MaxReplyLength = 300;

    /// <summary>How many earlier exchanges are sent along, so a short follow-up ("en met de trein?") can be understood.</summary>
    private const int HistoryTurns = 2;

    /// <summary>
    /// Builds the prompt that asks the agent what a message wants.
    /// </summary>
    /// <param name="userText">The message.</param>
    /// <param name="askerName">The name of the sender.</param>
    /// <param name="history">The earlier exchanges with this sender.</param>
    /// <returns>The prompt.</returns>
    public static string Prompt(string userText, string askerName, IReadOnlyList<WhatsAppConversationTurn> history)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine($"Je beoordeelt een WhatsApp-bericht van {askerName} aan de huisassistent van Vincent en Carleen. Bepaal wat het bericht vraagt.");
        prompt.AppendLine("Antwoord ALLEEN met één JSON-object, zonder uitleg en zonder opmaak, in dit formaat:");
        prompt.AppendLine("{\"intent\":\"normaal|doorsturen|verkeer|dashboard_bericht|omroepen\",\"wie\":\"zelf|vincent|carleen\",\"richting\":\"naar_kantoor|naar_huis|onbekend\",\"vervoer\":\"auto|ov|beide|onbekend\",\"route\":\"\",\"routes_tonen\":false,\"bericht\":\"\",\"voor_wie\":\"algemeen|vincent|carleen\",\"duur\":\"\",\"ruimte\":\"hele_huis|woonkamer|keuken|badkamer|gang|slaapkamer\"}");
        prompt.AppendLine();
        prompt.AppendLine("intent:");
        prompt.AppendLine("- doorsturen: het bericht vraagt om je vorige antwoord door te sturen of door te geven aan de partner.");
        prompt.AppendLine("- verkeer: het bericht vraagt naar het verkeer, files, de reistijd, de route, wanneer iemand ergens aankomt, of de trein of bus (OV), naar of van kantoor, huis of een andere plek. " +
                          "Ook kort of indirect (\"hoe is het verkeer?\", \"hoe laat ben ik thuis?\", \"en met de trein?\", \"hoe komt Carleen thuis?\", \"welke routes heb je?\"). Gebruik de eerdere berichten om een korte vervolgvraag te begrijpen.");
        prompt.AppendLine("- dashboard_bericht: het bericht vraagt om een melding of boodschap op het dashboard (Home) te zetten of te tonen (\"zet op het dashboard: ...\", \"dashboardbericht voor Carleen: ...\").");
        prompt.AppendLine("- omroepen: het bericht vraagt om iets hardop om te roepen of uit te spreken via een speaker in huis (\"roep om: ...\", \"zeg in de woonkamer: ...\").");
        prompt.AppendLine("- normaal: al het andere (het huis bedienen, een vraag, een gesprek).");
        prompt.AppendLine($"Bij verkeer: wie = over wiens reis het gaat (zelf = {askerName}; \"mijn vrouw\", \"mijn man\", \"zij\" of een naam is de partner of die naam); " +
                          "richting = alleen als het bericht die noemt (naar kantoor of werk, naar huis), anders onbekend; " +
                          "vervoer = auto bij auto, rijden of file, ov bij trein, bus of OV, beide bij allebei, anders onbekend; " +
                          "route = de naam van een plek of route als het bericht er een noemt (bijvoorbeeld hockey), anders leeg; " +
                          "routes_tonen = true als de afzender wil weten welke routes er zijn.");
        prompt.AppendLine("Bij dashboard_bericht: bericht = alleen de boodschap die op het dashboard moet staan; voor_wie = algemeen, vincent of carleen; duur = hoelang of tot hoelaat (bijvoorbeeld \"2 uur\", \"30 minuten\", \"tot 20:00\"), anders leeg.");
        prompt.AppendLine("Bij omroepen: bericht = alleen wat er omgeroepen moet worden; ruimte = hele_huis als er geen ruimte genoemd wordt, anders woonkamer, keuken, badkamer, gang of slaapkamer.");
        AppendHistory(prompt, askerName, history);
        prompt.AppendLine($"Bericht van {askerName}: \"{userText}\"");
        prompt.Append($"Antwoord ALLEEN met het woord NORMAAL als je het niet kunt bepalen.");
        return prompt.ToString();
    }

    /// <summary>
    /// Reads the answer of the agent.
    /// </summary>
    /// <param name="reply">What the agent answered, or null when it did not.</param>
    /// <returns>What the message asks for; a normal message when the answer cannot be read.</returns>
    public static MessageIntent Read(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return new MessageIntent(MessageIntentKind.Normal);

        var json = JsonObjectIn(reply);
        if (json is null)
            return new MessageIntent(reply.Contains(ForwardKeyword, StringComparison.OrdinalIgnoreCase) ? MessageIntentKind.Forward : MessageIntentKind.Normal);

        return Text(json.Value, "intent")?.ToLowerInvariant() switch
        {
            "doorsturen" or "forward" => new MessageIntent(MessageIntentKind.Forward),
            "verkeer" or "traffic" => new MessageIntent(MessageIntentKind.Traffic, ReadTraffic(json.Value)),
            "dashboard_bericht" or "dashboard" => new MessageIntent(MessageIntentKind.DashboardMessage, DashboardMessage: ReadDashboardMessage(json.Value)),
            "omroepen" or "omroep" or "announce" => new MessageIntent(MessageIntentKind.Announcement, Announcement: ReadAnnouncement(json.Value)),
            _ => new MessageIntent(MessageIntentKind.Normal)
        };
    }

    private static TrafficQuestion ReadTraffic(JsonElement json) => new(
        OneOf(Text(json, "wie"), "zelf", "vincent", "carleen"),
        OneOf(Text(json, "richting"), "onbekend", "naar_kantoor", "naar_huis"),
        OneOf(Text(json, "vervoer"), "onbekend", "auto", "ov", "beide"),
        Text(json, "route") is { Length: > 0 } route && !route.Equals("null", StringComparison.OrdinalIgnoreCase) ? route : null,
        json.TryGetProperty("routes_tonen", out var show) && show.ValueKind == JsonValueKind.True);

    private static DashboardMessageRequest ReadDashboardMessage(JsonElement json)
    {
        var text = Text(json, "bericht") ?? "";
        var recipient = DashboardMessagePlanner.NormalizeRecipient(Text(json, "voor_wie"));
        var duration = Text(json, "duur");
        if (string.IsNullOrWhiteSpace(duration) || duration.Equals("null", StringComparison.OrdinalIgnoreCase))
            duration = null;
        return new DashboardMessageRequest(text.Trim(), recipient, duration?.Trim());
    }

    private static AnnouncementRequest ReadAnnouncement(JsonElement json)
    {
        var text = Text(json, "bericht") ?? "";
        var room = DashboardMessagePlanner.ResolveRoom(Text(json, "ruimte")).Name;
        return new AnnouncementRequest(text.Trim(), room);
    }

    /// <summary>The value if it is one of the allowed ones (in any case), otherwise the first one.</summary>
    private static string OneOf(string? value, params string[] allowed) =>
        allowed.FirstOrDefault(a => string.Equals(a, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? allowed[0];

    private static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The first JSON object in the answer: the agent may put it in a code block or say something around it.</summary>
    private static JsonElement? JsonObjectIn(string reply)
    {
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return null;

        try
        {
            using var document = JsonDocument.Parse(reply[start..(end + 1)]);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void AppendHistory(StringBuilder prompt, string askerName, IReadOnlyList<WhatsAppConversationTurn> history)
    {
        if (history.Count == 0) return;

        prompt.AppendLine();
        prompt.AppendLine("Eerdere berichten in dit gesprek:");
        foreach (var turn in history.TakeLast(HistoryTurns))
        {
            prompt.AppendLine($"{askerName}: {turn.UserMessage}");
            prompt.AppendLine($"Assistent: {Shorten(turn.AssistantReply)}");
        }

        prompt.AppendLine();
    }

    private static string Shorten(string text) => text.Length <= MaxReplyLength ? text : text[..MaxReplyLength] + "…";
}
