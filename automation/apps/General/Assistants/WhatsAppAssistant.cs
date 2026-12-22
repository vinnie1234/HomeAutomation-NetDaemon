using System.Reactive.Concurrency;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Assist;
using Automation.Models.Messages;
using Automation.Models.Persons;
using Automation.Models.WhatsApp;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Assistants;

/// <summary>
/// Lets Vincent and Carleen control the house, and ask questions, over WhatsApp. A text message is sent
/// straight to a conversation agent; a voice note is first transcribed and then sent to a conversation
/// agent, using an Assist pipeline (its speech-to-text and conversation agent together). Gemini is tried
/// first; if it fails (an error, not just an answer it couldn't give), the Home Assistant Cloud agent is
/// used as a fallback.
///
/// Every incoming message is marked as read and makes the WhatsApp connection show as online. The last
/// <see cref="MaxHistoryTurns"/> exchanges per sender are kept, so follow-up questions ("wat vroeg ik net",
/// "zet 'm nu weer uit") have context. A message can also ask to forward the last reply to the other
/// person; a reply to a voice note is sent back as both text (with the transcript) and a voice note.
///
/// A reply to a reminder with open tasks ("klaar", "1 en 3", "alles behalve 2", a thumbs up as text or as a reaction) ticks the tasks off
/// instead of going to a conversation agent (<see cref="TodoReplyHandler"/>), and "help" answers with what can be done (<see cref="WhatsAppHelp"/>).
/// </summary>
[NetDaemonApp(Id = nameof(WhatsAppAssistant))]
public class WhatsAppAssistant : BaseApp
{
    /// <summary>The conversation agent, and the Assist pipeline for voice notes, tried first.</summary>
    private const string PrimaryAgentId = "conversation.google_ai_conversation";
    private const string PrimaryPipelineName = "Gemini";

    /// <summary>The conversation agent, and the Assist pipeline for voice notes, used when the primary one fails.</summary>
    private const string FallbackAgentId = "conversation.home_assistant";
    private const string FallbackPipelineName = "Home Assistant Cloud";

    private const string Language = "nl";

    /// <summary>The locale for text-to-speech specifically: the bare "nl" <see cref="Language"/> isn't accepted there.</summary>
    private const string TtsLanguage = "nl-NL";

    /// <summary>The sample rate PCM audio is decoded to before it is sent to Assist for speech-to-text.</summary>
    private const int SpeechToTextSampleRate = 16000;

    private const string NoResponseText = "Sorry, ik kreeg geen antwoord van de assistent.";

    /// <summary>The storage key of the per-sender conversation history.</summary>
    public const string HistoryStorageKey = "WhatsAppAssistantHistory";

    /// <summary>How many exchanges (user message + reply) are kept per sender, for context on follow-up questions.</summary>
    public const int MaxHistoryTurns = 5;

    private readonly IWhatsAppMediaClient _mediaClient;
    private readonly IAssistPipelineClient _assistPipeline;
    private readonly ITextToSpeechClient _textToSpeech;
    private readonly IDataRepository _storage;
    private readonly TodoReplyHandler _todoReplies;
    private readonly AssistantContext _context;
    private readonly ITrafficAnswers _trafficAnswers;
    private readonly IDashboardMessageService _dashboardMessages;

    /// <summary>When each sender was last sent a reply: a short "ok" after that is a reaction to the reply, not to a reminder.</summary>
    private readonly Dictionary<string, DateTimeOffset> _lastReplyAt = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="WhatsAppAssistant"/> class.
    /// </summary>
    /// <param name="ha">The Home Assistant context.</param>
    /// <param name="logger">The logger instance.</param>
    /// <param name="notify">The notification service.</param>
    /// <param name="scheduler">The scheduler.</param>
    /// <param name="mediaClient">Downloads voice notes from WhatsApp.</param>
    /// <param name="assistPipeline">Runs voice notes through Assist's speech-to-text and conversation agent.</param>
    /// <param name="textToSpeech">Generates the voice note sent back when the person sent a voice note.</param>
    /// <param name="storage">The data repository holding the conversation history.</param>
    /// <param name="config">The app configuration.</param>
    /// <param name="trafficAnswers">Answers questions about the traffic (the commute app).</param>
    public WhatsAppAssistant(
        IHaContext ha,
        ILogger<WhatsAppAssistant> logger,
        INotify notify,
        IScheduler scheduler,
        IWhatsAppMediaClient mediaClient,
        IAssistPipelineClient assistPipeline,
        ITextToSpeechClient textToSpeech,
        IDataRepository storage,
        IOptions<AppConfig> config,
        ITrafficAnswers trafficAnswers,
        IDashboardMessageService dashboardMessages)
        : base(ha, logger, notify, scheduler, config)
    {
        _mediaClient = mediaClient;
        _assistPipeline = assistPipeline;
        _textToSpeech = textToSpeech;
        _storage = storage;
        _todoReplies = new TodoReplyHandler(HaContext, storage);
        _context = new AssistantContext(HaContext, storage);
        _trafficAnswers = trafficAnswers;
        _dashboardMessages = dashboardMessages;

        // Only Vincent and Carleen may use the assistant
        var allowedSenders = new[] { Vincent.Whatsapp, Carleen.Whatsapp };
        HaContext.Events.Filter<WhatsAppMessageEvent>("new_whatsapp_message")
            .Where(e => e.Data is { Key.FromMe: false } data && allowedSenders.Contains(data.Key.RemoteJid))
            .Subscribe(e => HandleMessageAsync(e.Data!).FireAndForget(Logger));
    }

    private async Task HandleMessageAsync(WhatsAppMessageEvent message)
    {
        try
        {
            AcknowledgeMessage(message);

            switch (message)
            {
                case { Type: "conversation", Message.Conversation: { } text } when !string.IsNullOrWhiteSpace(text):
                    await ProcessUserMessageAsync(message.Key.RemoteJid, text, isVoice: false);
                    break;

                case { Type: "audioMessage", Message.AudioMessage: { } audio }:
                    await HandleAudioMessageAsync(message.Key.RemoteJid, audio);
                    break;

                case { Type: "reactionMessage", Message.ReactionMessage.Text: { Length: > 0 } emoji }:
                    TryReplyToTodoReminder(message.Key.RemoteJid, emoji);
                    break;

                default:
                    Logger.LogDebug("Ignoring WhatsApp message of type {Type} from {Sender}: not text or a voice note", message.Type, message.Key.RemoteJid);
                    break;
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error handling a WhatsApp message from {Sender}", message.Key.RemoteJid);
            Reply(message.Key.RemoteJid, "Er is iets misgegaan bij het verwerken van je bericht.");
        }
    }

    /// <summary>Marks the message as read and makes the WhatsApp connection show as online to the sender.</summary>
    private void AcknowledgeMessage(WhatsAppMessageEvent message)
    {
        Services.Whatsapp.ReadMessages(clientId: message.ClientId, body: new
        {
            keys = new { id = message.Key.Id, remoteJid = message.Key.RemoteJid, fromMe = message.Key.FromMe }
        });
        Services.Whatsapp.SendPresenceUpdate(clientId: message.ClientId, type: "available", to: message.Key.RemoteJid);
    }

    /// <summary>Decrypts and transcribes a voice note, then processes the transcript like a typed message.</summary>
    private async Task HandleAudioMessageAsync(string sender, WhatsAppAudioMessage audio)
    {
        var encrypted = await _mediaClient.DownloadAsync(audio.Url, CancellationToken.None);
        var ogg = WhatsAppMediaDecryptor.Decrypt(encrypted, audio.MediaKey, WhatsAppMediaDecryptor.MediaKind.Audio);
        var decoded = OpusAudioDecoder.DecodeToPcm16(ogg, SpeechToTextSampleRate);
        if (decoded.SkippedPacketCount > 0)
            Logger.LogWarning("Skipped {Skipped} of {Total} audio packets while decoding a voice note from {Sender}: they could not be decoded",
                decoded.SkippedPacketCount, decoded.AudioPacketCount, sender);
        var pcm = decoded.Pcm;

        var result = await TryRunPipelineAsync(PrimaryPipelineName, pcm);
        if (result is null)
        {
            Logger.LogWarning("The primary Assist pipeline {Pipeline} failed; falling back to {FallbackPipeline}", PrimaryPipelineName, FallbackPipelineName);
            result = await TryRunPipelineAsync(FallbackPipelineName, pcm);
        }

        if (result is null || string.IsNullOrWhiteSpace(result.Transcript))
        {
            Reply(sender, "Ik kon je spraakbericht niet verstaan.");
            return;
        }

        await ProcessUserMessageAsync(sender, result.Transcript, isVoice: true);
    }

    /// <summary>
    /// Handles one user message, whether typed or transcribed from a voice note. The AI first reads what the message wants (so it needs no fixed
    /// sentence): forward the last reply, or an answer about the traffic. Anything else goes to the conversation agent, with who is asking, the
    /// situation and the recent history for context. The reply is saved in that history. A voice note also gets a spoken reply.
    /// </summary>
    private async Task ProcessUserMessageAsync(string sender, string userText, bool isVoice)
    {
        // "Klaar" or "1 en 3" after a reminder with open tasks ticks them off
        if (TryReplyToTodoReminder(sender, userText)) return;

        // "Help" gives the overview of what can be done over WhatsApp
        if (WhatsAppHelp.IsRequest(userText))
        {
            Reply(sender, WhatsAppHelp.Text(GetPersons(sender).OtherName));
            return;
        }

        // "Boodschappen melk" or "AH melk, brood" goes straight onto the shopping list
        if (Household.GroceryList.ParseMessage(userText) is { } groceries)
        {
            foreach (var item in groceries)
                Entities.Todo.Boodschappen.AddItem(item);
            Logger.LogInformation("Added {Count} item(s) to the shopping list from WhatsApp", groceries.Count);
            Reply(sender, $"🛒 Op de boodschappenlijst gezet: {string.Join(", ", groceries)}");
            return;
        }

        var history = GetHistory(sender);
        var asker = AskerOf(sender);

        var intent = await ReadIntentAsync(userText, asker, history);
        if (intent.Kind == MessageIntentKind.Forward)
        {
            ForwardLastReply(sender, history);
            return;
        }

        if (intent.Traffic is { } question && await TryAnswerTrafficAsync(sender, userText, asker, question)) return;

        if (intent.Kind == MessageIntentKind.DashboardMessage && intent.DashboardMessage is { } dashboardRequest)
        {
            HandleDashboardMessageIntent(sender, userText, asker.Name, dashboardRequest);
            return;
        }

        if (intent.Kind == MessageIntentKind.Announcement && intent.Announcement is { } announcementRequest)
        {
            HandleAnnouncementIntent(sender, userText, asker.Name, announcementRequest);
            return;
        }

        var contextualText = BuildContextualText(BuildBackground(asker), userText, history);
        var speech = await TryProcessTextAsync(contextualText, PrimaryAgentId);
        if (speech is null)
        {
            Logger.LogWarning("The primary conversation agent {AgentId} failed; falling back to {FallbackAgentId}", PrimaryAgentId, FallbackAgentId);

            // The fallback is Home Assistant's built-in agent: a sentence matcher, not an LLM. It cannot make
            // sense of the "Eerdere berichten..." context prefix (that would just make it fail to match any
            // intent), so it gets the plain message instead; it also has no conversation memory of its own.
            speech = await TryProcessTextAsync(userText, FallbackAgentId);
        }

        var answer = speech ?? NoResponseText;
        AddTurn(sender, userText, answer);

        if (isVoice)
        {
            Reply(sender, $"Jij zei: \"{userText}\"\n\n{answer}");
            await ReplyWithVoiceAsync(sender, answer);
        }
        else
        {
            Reply(sender, answer);
        }
    }

    /// <summary>
    /// Lets the AI read what a message wants, since the wording is not fixed. "Stuur door" is clear on its own (and is what the travel messages say).
    /// When the agent fails the message is a normal one.
    /// </summary>
    private async Task<MessageIntent> ReadIntentAsync(string userText, AssistantPerson asker, IReadOnlyList<WhatsAppConversationTurn> history)
    {
        var plainForward = global::System.Text.RegularExpressions.Regex.IsMatch(userText.Trim(), @"^stuur\s*door[.!]*$", global::System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (plainForward) return new MessageIntent(MessageIntentKind.Forward);

        var reply = await TryProcessTextAsync(MessageIntentReader.Prompt(userText, asker.Name, history), PrimaryAgentId);
        return MessageIntentReader.Read(reply);
    }

    /// <summary>Forwards the last reply to the other person.</summary>
    private void ForwardLastReply(string sender, IReadOnlyList<WhatsAppConversationTurn> history)
    {
        var lastReply = history.Count > 0 ? history[^1].AssistantReply : null;
        if (lastReply is null)
        {
            Reply(sender, "Er is nog geen eerder antwoord dat ik kan doorsturen.");
            return;
        }

        var (senderName, otherName, otherJid) = GetPersons(sender);
        Services.Whatsapp.SendMessage(clientId: "default", to: otherJid, message: WhatsAppMessage.Text($"Doorgestuurd van {senderName}:\n\n{lastReply}"));
        Reply(sender, $"Ik heb het laatste antwoord doorgestuurd naar {otherName}.");
    }

    /// <summary>
    /// Answers a question about the traffic: the message with the traffic of the route that fits where the person is, or a question about which
    /// route is meant. The answer is also the last reply, so "stuur door" forwards it and a follow-up ("en met de trein?") is understood.
    /// </summary>
    /// <returns><c>false</c> when nothing can answer (the commute app is not there), so the message goes on as a normal one.</returns>
    private async Task<bool> TryAnswerTrafficAsync(string sender, string userText, AssistantPerson asker, TrafficQuestion question)
    {
        var answer = await _trafficAnswers.AnswerAsync(TrafficRequests.From(question, asker));
        if (answer is null) return false;

        AddTurn(sender, userText, answer);
        Reply(sender, answer);
        return true;
    }

    private void HandleDashboardMessageIntent(string sender, string userText, string senderName, DashboardMessageRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            const string askText = "Wat wil je dat ik op het dashboard zet?";
            AddTurn(sender, userText, askText);
            Reply(sender, askText);
            return;
        }

        var now = Scheduler.Now;
        var result = _dashboardMessages.PostMessage(senderName, request.Text, request.Recipient, request.DurationOrEndTime, now);
        if (!result.Success || result.Message is not { } item)
        {
            var err = $"Ik kon het bericht niet op het dashboard zetten: {result.Error ?? "onbekende fout"}.";
            AddTurn(sender, userText, err);
            Reply(sender, err);
            return;
        }

        var recipientLabel = item.Recipient == DashboardMessageRecipients.General ? "algemeen" : $"voor {item.Recipient}";
        var expiryText = DashboardMessagePlanner.FormatTimestampShort(item.ExpiresAt, now);
        var reply = $"📌 Op het dashboard gezet ({recipientLabel}, tot {expiryText}):\n\"{item.Text}\"";
        AddTurn(sender, userText, reply);
        Reply(sender, reply);
    }

    private void HandleAnnouncementIntent(string sender, string userText, string senderName, AnnouncementRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            const string askText = "Wat wil je dat ik omroep?";
            AddTurn(sender, userText, askText);
            Reply(sender, askText);
            return;
        }

        var result = _dashboardMessages.Announce(senderName, request.Text, request.Room);
        string reply;
        if (!result.Success)
        {
            reply = result.Error == "Er slaapt iemand"
                ? "😴 Ik heb niet omgeroepen omdat er iemand slaapt."
                : $"Ik kon het bericht niet omroepen: {result.Error ?? "onbekende fout"}.";
        }
        else
        {
            var placeLabel = result.RoomName == DashboardMessagePlanner.WholeHouseRoomName
                ? "door het hele huis"
                : $"in {result.RoomName.ToLowerInvariant()}";
            reply = $"📢 Omgeroepen {placeLabel}:\n\"{request.Text.Trim()}\"";
        }

        AddTurn(sender, userText, reply);
        Reply(sender, reply);
    }

    /// <summary>Gets the sender's own name, and the other person's name and WhatsApp ID.</summary>
    private (string SenderName, string OtherName, string OtherJid) GetPersons(string sender) =>
        sender == Vincent.Whatsapp ? ("Vincent", "Carleen", Carleen.Whatsapp) : ("Carleen", "Vincent", Vincent.Whatsapp);

    /// <summary>Gets who sent a message: the WhatsApp number says it.</summary>
    private AssistantPerson AskerOf(string sender) => sender == Vincent.Whatsapp ? AssistantPeople.Vincent : AssistantPeople.Carleen;

    /// <summary>
    /// What the agent needs to know about the situation (who is asking, the time, where each of them is and when they work). Without it
    /// the message is answered all the same.
    /// </summary>
    private string BuildBackground(AssistantPerson asker)
    {
        try
        {
            return _context.Build(asker, Scheduler.Now);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not build the background for {Person}", asker.Name);
            return "";
        }
    }

    /// <summary>Puts the background and the recent conversation history, if any, in front of the message, so the agent has context for follow-up questions.</summary>
    private static string BuildContextualText(string background, string userText, IReadOnlyList<WhatsAppConversationTurn> history)
    {
        var intro = background.Length == 0 ? "" : $"{background}\n\n";
        if (history.Count == 0) return background.Length == 0 ? userText : $"{intro}Nieuw bericht van jou: {userText}";

        var transcript = string.Join("\n", history.SelectMany(turn => new[] { $"Jij: {turn.UserMessage}", $"Assistent: {turn.AssistantReply}" }));
        return $"{intro}Eerdere berichten in dit gesprek:\n{transcript}\n\nNieuw bericht van jou: {userText}";
    }

    /// <summary>
    /// Sends text to a conversation agent.
    /// </summary>
    /// <returns>The agent's reply, or <c>null</c> when the call failed or the agent itself reported an error
    /// (as opposed to a normal answer that just didn't help, which is not treated as a failure).</returns>
    private async Task<string?> TryProcessTextAsync(string text, string agentId)
    {
        try
        {
            var response = await Services.Conversation.ProcessAsync(text, language: Language, agentId: agentId);
            return ExtractResult(response) is (var speech, false) ? speech : null;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Conversation agent {AgentId} threw an exception", agentId);
            return null;
        }
    }

    /// <summary>Runs a voice note through an Assist pipeline.</summary>
    /// <returns>The result, or <c>null</c> when the pipeline failed (an exception, or an unsuccessful run).</returns>
    private async Task<AssistPipelineResult?> TryRunPipelineAsync(string pipelineName, byte[] pcm)
    {
        try
        {
            var result = await _assistPipeline.RunSpeechToIntentAsync(pipelineName, pcm, SpeechToTextSampleRate, CancellationToken.None);
            if (!result.Success)
                Logger.LogWarning("Assist pipeline {Pipeline} did not succeed: {Error}", pipelineName, result.Error);
            return result.Success ? result : null;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Assist pipeline {Pipeline} threw an exception", pipelineName);
            return null;
        }
    }

    /// <summary>Generates a spoken version of the reply and sends it as a WhatsApp voice note.</summary>
    private async Task ReplyWithVoiceAsync(string sender, string answer)
    {
        try
        {
            var url = await _textToSpeech.GetSpeechUrlAsync(answer, TtsLanguage, CancellationToken.None);
            Services.Whatsapp.SendMessage(clientId: "default", to: sender, message: WhatsAppMessage.Voice(url));
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not generate a spoken reply for {Sender}", sender);
        }
    }

    /// <summary>Answers a message that is a reply to the last reminder of its sender (ticking off the tasks it names).</summary>
    /// <returns><c>true</c> when the message was a reply to a reminder and has been answered.</returns>
    private bool TryReplyToTodoReminder(string sender, string text)
    {
        DateTimeOffset? lastReplyAt = _lastReplyAt.TryGetValue(sender, out var at) ? at : null;
        var answer = _todoReplies.Handle(sender, text, Scheduler.Now, lastReplyAt);
        if (answer is null) return false;

        Reply(sender, answer);
        return true;
    }

    private void Reply(string to, string text)
    {
        _lastReplyAt[to] = Scheduler.Now;
        Services.Whatsapp.SendMessage(clientId: "default", to: to, message: WhatsAppMessage.Text(text));
    }

    /// <summary>Extracts the plain-text reply from a <c>conversation.process</c> response, and whether the agent reported an error.</summary>
    private static (string? Speech, bool IsError) ExtractResult(JsonElement? response)
    {
        if (response is not { } element) return (null, true);
        var result = element.GetProperty("response");
        var isError = result.GetProperty("response_type").GetString() == "error";
        var speech = result.GetProperty("speech").GetProperty("plain").GetProperty("speech").GetString();
        return (speech, isError);
    }

    private List<WhatsAppConversationTurn> GetHistory(string sender) =>
        GetAllHistory().GetValueOrDefault(sender) ?? [];

    /// <summary>Appends an exchange to a sender's history, trimmed to the last <see cref="MaxHistoryTurns"/>.</summary>
    private void AddTurn(string sender, string userMessage, string assistantReply)
    {
        var all = GetAllHistory();
        var history = all.GetValueOrDefault(sender) ?? [];

        history.Add(new WhatsAppConversationTurn { UserMessage = userMessage, AssistantReply = assistantReply });
        if (history.Count > MaxHistoryTurns) history.RemoveAt(0);

        all[sender] = history;
        _storage.Save(HistoryStorageKey, all);
    }

    private Dictionary<string, List<WhatsAppConversationTurn>> GetAllHistory() =>
        _storage.Get<Dictionary<string, List<WhatsAppConversationTurn>>>(HistoryStorageKey) ?? [];
}
