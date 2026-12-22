using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Automation.Helpers;

/// <summary>What a message sent in reply to a reminder with open tasks means.</summary>
public enum TodoReplyKind
{
    /// <summary>The message is not an answer to the reminder: it is a normal message.</summary>
    NotAReply,

    /// <summary>The tasks with these numbers are done.</summary>
    Done,

    /// <summary>Nothing is done (yet).</summary>
    NothingDone,

    /// <summary>The message says "done", but several tasks are open: it is not clear which ones.</summary>
    WhichOnes,

    /// <summary>The message names a number that is not in the reminder.</summary>
    UnknownNumber
}

/// <summary>
/// The meaning of a reply to a reminder.
/// </summary>
/// <param name="Kind">What the reply says.</param>
/// <param name="Numbers">For <see cref="TodoReplyKind.Done"/> the numbers of the tasks that are done, for <see cref="TodoReplyKind.UnknownNumber"/> the numbers that do not exist.</param>
/// <param name="IsWeak">Whether the reply is only a short "ok", "ja" or a thumbs up: that can as well answer something else than the reminder.</param>
public sealed record TodoReply(TodoReplyKind Kind, List<int> Numbers, bool IsWeak);

/// <summary>
/// Reads the reply to a reminder: "klaar", "gedaan", "ok" or a thumbs up for the only open task; "1 en 3", "1,3", "1 t/m 3" or "alles gedaan"
/// for the tasks that are done, and "alles behalve 2", "2 niet" or "nog niet 2 en 4" for the tasks that are not.
/// </summary>
/// <remarks>
/// A message only counts as a reply when every word of it is a word of a reply: "klaar met werken" is a normal message and "om 5 uur thuis" too,
/// so a number in a chat sentence never ticks off a task. A message that is a reply but cannot be acted on ("klaar" with three tasks open, a
/// number that does not exist) says so, so that nothing is ticked off by guessing.
/// </remarks>
public static partial class TodoReplyParser
{
    private enum TokenKind { Number, Range, Separator, Splitter, Except, Strong, Weak, All, Negative, Filler, Unknown }

    private readonly record struct Token(TokenKind Kind, int Number = 0);

    /// <summary>The parts of a reply: the numbers named as done and as not done, and what the words say without numbers.</summary>
    private sealed record Meaning(HashSet<int> Done, HashSet<int> NotDone, bool Everything, bool Nothing, bool Affirmative);

    /// <summary>The most digits a number may have to be one (a longer one is a phone number or a time, not a task).</summary>
    private const int MaxDigits = 3;

    /// <summary>"Done" in a way that says more than "ok": it can only be about a task.</summary>
    private static readonly string[] StrongWords =
        ["done", "gedaan", "klaar", "af", "afgevinkt", "gelukt", "geregeld", "gehaald", "check", "afgerond", "voltooid"];

    /// <summary>Short agreement: it can as well be the answer to something else.</summary>
    private static readonly string[] WeakWords = ["ok", "oke", "okay", "okee", "k", "kk", "ja", "jawel", "yes", "yep", "jep", "top", "prima", "goed"];

    private static readonly string[] AllWords = ["alles", "allemaal", "alle"];

    private static readonly string[] NegativeWords = ["niet", "geen", "nee", "nope", "niets", "later", "straks", "vergeten"];

    /// <summary>The words that start the part of a message that names what is not done: "alles behalve 2", "1 t/m 3 behalve 2".</summary>
    private static readonly string[] ExceptWords = ["behalve", "zonder"];

    /// <summary>Words that are in a reply without changing what it says ("ik heb nummer 1 en 3 al gedaan").</summary>
    private static readonly string[] FillerWords =
        ["ik", "heb", "hebt", "het", "dat", "die", "deze", "dit", "is", "zijn", "al", "ook", "wel", "nu", "nog", "nummer", "nummers", "nr", "de", "en", "met", "even", "hoor", "dus"];

    private static readonly string[] StrongEmoji = ["✅", "✔", "☑"];

    private static readonly string[] WeakEmoji = ["👍", "👌", "🙌", "💪", "🤙", "🙏"];

    private static readonly string[] NegativeEmoji = ["👎", "❌", "✖"];

    /// <summary>
    /// Reads a message as a reply to a reminder.
    /// </summary>
    /// <param name="text">The message.</param>
    /// <param name="itemCount">How many tasks the reminder has (the numbers 1 to this are valid).</param>
    /// <param name="openCount">How many of them are still open.</param>
    /// <returns>What the message says.</returns>
    public static TodoReply Parse(string? text, int itemCount, int openCount)
    {
        var tokens = string.IsNullOrWhiteSpace(text) ? [] : Tokenize(text);
        if (tokens.Count == 0 || tokens.Any(t => t.Kind == TokenKind.Unknown)) return NotAReply;

        var meaning = Understand(SplitIntoClauses(tokens));
        var weak = IsWeak(tokens);
        var unknown = meaning.Done.Union(meaning.NotDone).Where(n => n < 1 || n > itemCount).Order().ToList();
        if (unknown.Count > 0) return new TodoReply(TodoReplyKind.UnknownNumber, unknown, weak);

        return Decide(meaning, Enumerable.Range(1, itemCount).ToList(), openCount, weak);
    }

    private static TodoReply NotAReply => new(TodoReplyKind.NotAReply, [], false);

    /// <summary>
    /// What to do with the meaning. Numbers named as done win; numbers named as not done mean that all the others are done ("2 niet");
    /// "alles" means all; and a bare "klaar" or thumbs up means the only open task, or asks which one when there are several.
    /// </summary>
    private static TodoReply Decide(Meaning meaning, List<int> all, int openCount, bool weak)
    {
        if (meaning.Done.Count > 0) return Done(meaning.Done.Except(meaning.NotDone), weak);
        if (meaning.NotDone.Count > 0 && !meaning.Nothing) return Done(all.Except(meaning.NotDone), weak);
        if (meaning.Everything && !meaning.Nothing) return Done(all, weak);
        if (meaning.Nothing) return new TodoReply(TodoReplyKind.NothingDone, [], weak);
        if (!meaning.Affirmative) return NotAReply;

        return openCount <= 1 ? Done(all, weak) : new TodoReply(TodoReplyKind.WhichOnes, [], weak);
    }

    private static TodoReply Done(IEnumerable<int> numbers, bool weak)
    {
        var list = numbers.Order().ToList();
        return new TodoReply(list.Count == 0 ? TodoReplyKind.NothingDone : TodoReplyKind.Done, list, weak);
    }

    /// <summary>Whether the reply is only a short agreement: no numbers, no "klaar", no "alles" and no "niet".</summary>
    private static bool IsWeak(List<Token> tokens) =>
        tokens.Any(t => t.Kind == TokenKind.Weak) && tokens.All(t => t.Kind is TokenKind.Weak or TokenKind.Filler or TokenKind.Separator);

    /// <summary>Puts together what the clauses say: one clause can be "1 en 3 gedaan" and the next "2 niet".</summary>
    private static Meaning Understand(List<List<Token>> clauses)
    {
        HashSet<int> done = [];
        HashSet<int> notDone = [];
        var everything = false;
        var nothing = false;
        var affirmative = false;
        foreach (var clause in clauses)
        {
            var numbers = NumbersOf(clause);
            var negative = clause.Any(t => t.Kind is TokenKind.Negative or TokenKind.Except);
            var all = clause.Any(t => t.Kind == TokenKind.All);
            affirmative |= clause.Any(t => t.Kind is TokenKind.Strong or TokenKind.Weak);

            if (numbers.Count > 0)
                (negative ? notDone : done).UnionWith(numbers);
            else if (negative)
                nothing = true;
            else if (all)
                everything = true;
        }

        return new Meaning(done, notDone, everything, nothing, affirmative);
    }

    /// <summary>The numbers in a clause, with "1 t/m 3" and "1-3" as 1, 2 and 3.</summary>
    private static List<int> NumbersOf(List<Token> clause)
    {
        var numbers = new List<int>();
        for (var i = 0; i < clause.Count; i++)
        {
            if (clause[i].Kind != TokenKind.Number) continue;

            var isRange = i + 2 < clause.Count && clause[i + 1].Kind == TokenKind.Range && clause[i + 2].Kind == TokenKind.Number;
            if (isRange && clause[i + 2].Number >= clause[i].Number)
            {
                numbers.AddRange(Enumerable.Range(clause[i].Number, clause[i + 2].Number - clause[i].Number + 1));
                i += 2;
            }
            else
            {
                numbers.Add(clause[i].Number);
            }
        }

        return numbers;
    }

    /// <summary>
    /// Cuts the message into clauses at "maar", at "behalve" (which starts the clause with what is not done) and at a comma that follows a word
    /// ("1 en 3 gedaan, 2 niet"). A comma after a number stays in the clause, because that is a list of numbers ("1,3").
    /// </summary>
    private static List<List<Token>> SplitIntoClauses(List<Token> tokens)
    {
        var clauses = new List<List<Token>> { new() };
        foreach (var token in tokens)
        {
            var previous = clauses[^1].Count > 0 ? clauses[^1][^1] : (Token?)null;
            if (token.Kind is TokenKind.Splitter or TokenKind.Except || (token.Kind == TokenKind.Separator && previous is { Kind: not TokenKind.Number }))
                clauses.Add([]);
            if (token.Kind is not (TokenKind.Separator or TokenKind.Splitter))
                clauses[^1].Add(token);
        }

        return clauses.Where(c => c.Count > 0).ToList();
    }

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var word = new StringBuilder();
        Span<char> utf16 = stackalloc char[2];
        foreach (var rune in Normalize(text).EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
            {
                word.Append(utf16[..rune.EncodeToUtf16(utf16)]);
                continue;
            }

            FlushWord(word, tokens);
            if (rune.Value is ',' or ';')
                tokens.Add(new Token(TokenKind.Separator));
            else if (Rune.IsSymbol(rune))
                tokens.Add(new Token(EmojiKind(rune.ToString())));
        }

        FlushWord(word, tokens);
        return tokens;
    }

    private static void FlushWord(StringBuilder word, List<Token> tokens)
    {
        if (word.Length == 0) return;

        var text = word.ToString();
        word.Clear();
        tokens.Add(text.All(char.IsAsciiDigit) ? NumberToken(text) : new Token(WordKind(text)));
    }

    private static Token NumberToken(string digits) =>
        digits.Length <= MaxDigits ? new Token(TokenKind.Number, int.Parse(digits, CultureInfo.InvariantCulture)) : new Token(TokenKind.Unknown);

    private static TokenKind WordKind(string word) => word switch
    {
        "tm" or "tot" => TokenKind.Range,
        "maar" => TokenKind.Splitter,
        _ when ExceptWords.Contains(word) => TokenKind.Except,
        _ when StrongWords.Contains(word) => TokenKind.Strong,
        _ when WeakWords.Contains(word) => TokenKind.Weak,
        _ when AllWords.Contains(word) => TokenKind.All,
        _ when NegativeWords.Contains(word) => TokenKind.Negative,
        _ when FillerWords.Contains(word) => TokenKind.Filler,
        _ => TokenKind.Unknown
    };

    private static TokenKind EmojiKind(string emoji) => emoji switch
    {
        _ when StrongEmoji.Contains(emoji) => TokenKind.Strong,
        _ when WeakEmoji.Contains(emoji) => TokenKind.Weak,
        _ when NegativeEmoji.Contains(emoji) => TokenKind.Negative,
        _ => TokenKind.Unknown
    };

    /// <summary>
    /// Lowercase, without accents (oké), skin tones and the variation selector of an emoji, and with "&amp;", "+", "t/m" and "1-3" written
    /// as words, so the tokens are only letters, digits, commas and emoji.
    /// </summary>
    private static string Normalize(string text)
    {
        var builder = new StringBuilder();
        Span<char> utf16 = stackalloc char[2];
        foreach (var rune in text.ToLowerInvariant().Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.ModifierSymbol))
                builder.Append(utf16[..rune.EncodeToUtf16(utf16)]);
        }

        var plain = builder.ToString().Replace("&", " en ").Replace("+", " en ").Replace("t/m", " tm ");
        return RangeDash().Replace(plain, " tm ");
    }

    [GeneratedRegex(@"(?<=\d)\s*-\s*(?=\d)")]
    private static partial Regex RangeDash();
}
