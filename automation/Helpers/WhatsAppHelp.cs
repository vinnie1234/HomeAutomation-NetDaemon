using System.Globalization;
using System.Text;

namespace Automation.Helpers;

/// <summary>
/// The overview of what can be done over WhatsApp that is sent when someone asks for help ("help", "wat kan je?").
/// </summary>
/// <remarks>
/// Only a message that is a request for help as a whole counts: "help mij met de lamp" is a normal message for the assistant.
/// </remarks>
public static class WhatsAppHelp
{
    /// <summary>The messages (without accents and punctuation) that ask for the overview.</summary>
    private static readonly string[] Requests =
    [
        "help", "hulp", "hulp nodig", "help me", "help mij", "info", "menu", "commandos", "opdrachten", "mogelijkheden",
        "hoe werkt dit", "hoe werkt het", "wat kan je", "wat kan jij", "wat kun je", "wat kun jij",
        "wat kan je allemaal", "wat kan jij allemaal", "wat kun je allemaal", "wat kun jij allemaal",
        "wat kan ik doen", "wat kan ik allemaal doen", "wat kan ik sturen", "wat kan ik allemaal sturen",
        "wat kan ik vragen", "wat kan ik allemaal vragen", "wat kan ik zeggen", "wat kan ik allemaal zeggen"
    ];

    /// <summary>
    /// Checks whether a message asks for the overview.
    /// </summary>
    /// <param name="text">The message.</param>
    /// <returns><c>true</c> when the whole message is a request for help.</returns>
    public static bool IsRequest(string? text) => !string.IsNullOrWhiteSpace(text) && Requests.Contains(Plain(text));

    /// <summary>
    /// The overview of what can be done over WhatsApp.
    /// </summary>
    /// <param name="otherName">The name of the other person, to whom a reply can be forwarded.</param>
    /// <returns>The message.</returns>
    public static string Text(string otherName) =>
        "*Wat kan ik via WhatsApp?*\n\n" +
        "🏠 *Het huis bedienen en vragen stellen*\n" +
        "Schrijf gewoon wat je wilt, bijvoorbeeld \"doe de woonkamerlamp aan\", of stel een vraag over het huis. " +
        "Je kunt ook een spraakbericht sturen: dan antwoord ik met tekst en met een spraakbericht. Een vervolgvraag (\"zet hem weer uit\") begrijp ik ook.\n\n" +
        "🛒 *De boodschappenlijst*\n" +
        "Begin met \"Boodschappen\", \"AH\" of \"Albert Heijn\" en noem wat erop moet, gescheiden door komma's: \"Boodschappen melk, brood, kaas\".\n\n" +
        "✅ *Taken afvinken*\n" +
        "Krijg je een bericht met wat je nog moet doen (als je ergens aankomt)? Antwoord dan:\n" +
        "• bij één taak: \"klaar\", \"gedaan\", \"oke\" of 👍\n" +
        "• bij meer taken: de nummers die gedaan zijn (\"1 en 3\"), \"alles gedaan\", of wat niet gedaan is (\"alles behalve 2\", \"2 niet\")\n\n" +
        $"↪️ *Doorsturen*\nStuur \"stuur door\" en ik stuur mijn laatste antwoord door naar {otherName}.\n\n" +
        "❓ *Dit overzicht*\nStuur \"help\".";

    /// <summary>Lowercase, without accents, apostrophes and punctuation, and with single spaces: "Wat kan je?!" is "wat kan je".</summary>
    private static string Plain(string text)
    {
        var builder = new StringBuilder();
        foreach (var rune in text.ToLowerInvariant().Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark || rune.Value is '\'' or '’') continue;
            builder.Append(Rune.IsLetterOrDigit(rune) ? rune.ToString() : " ");
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}
