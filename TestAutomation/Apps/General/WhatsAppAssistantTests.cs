using System.Reactive.Subjects;
using System.Text.Json;
using Automation.apps.General.Assistants;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Assist;
using Automation.Models.Persons;
using Automation.Models.Todo;
using Automation.Models.Traffic;
using Automation.Repository;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetDaemon.HassModel;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class WhatsAppAssistantTests : IDisposable
{
    private const string Vincent = "184829706502256@lid";
    private const string Carleen = "109508881846453@lid";
    private const string Stranger = "999999999999999@lid";
    private const string GeminiAgentId = "conversation.google_ai_conversation";
    private const string HomeAssistantCloudAgentId = "conversation.home_assistant";

    /// <summary>Marks the classification prompt <see cref="WhatsAppAssistant.IsForwardRequestAsync"/> sends, so it can be mocked separately from the normal conversation call.</summary>
    private const string ClassificationMarker = "Antwoord ALLEEN met het woord";

    private readonly AppTestContext _ctx = AppTestContext.New();
    private readonly IWhatsAppMediaClient _mediaClient = Substitute.For<IWhatsAppMediaClient>();
    private readonly IAssistPipelineClient _assistPipeline = Substitute.For<IAssistPipelineClient>();
    private readonly ITextToSpeechClient _textToSpeech = Substitute.For<ITextToSpeechClient>();
    private readonly Subject<Event> _events = new();
    private readonly string _storagePath = Path.Combine(Path.GetTempPath(), $"WhatsAppAssistantTests_{Guid.NewGuid():N}");
    private readonly IDataRepository _storage;
    private readonly ITrafficAnswers _traffic = Substitute.For<ITrafficAnswers>();
    private readonly IDashboardMessageService _dashboardMessages = Substitute.For<IDashboardMessageService>();

    public WhatsAppAssistantTests()
    {
        Directory.CreateDirectory(_storagePath);
        _storage = new DataRepository(_storagePath, Substitute.For<ILogger>());
    }

    public void Dispose() => Directory.Delete(_storagePath, recursive: true);

    private void CreateApp()
    {
        _ctx.HaContext.Events.Returns(_events);
        var config = Options.Create(new AppConfig { Whatsapp = new WhatsAppConfig { Vincent = Vincent, Carleen = Carleen } });
        _ctx.InitApp<WhatsAppAssistant>(_mediaClient, _assistPipeline, _textToSpeech, _storage, config, _traffic, _dashboardMessages);
    }

    private void SendEvent(string remoteJid, bool fromMe, string type, object message) =>
        _events.OnNext(new Event
        {
            EventType = "new_whatsapp_message",
            DataElement = JsonSerializer.SerializeToElement(new
            {
                clientId = "default",
                type,
                key = new { remoteJid, fromMe, id = "ABC" },
                pushName = "Test",
                message
            })
        });

    /// <summary>Mocks a normal (non-classification) conversation.process reply for an agent.</summary>
    private void MockConversationResponse(string agentId, string speech, string responseType = "action_done") =>
        _ctx.HaContext.CallServiceWithResponseAsync("conversation", "process", null,
                Arg.Is<object>(d => GetProperty(d, "agent_id") == agentId && !IsClassificationPrompt(d)))
            .Returns(JsonSerializer.SerializeToElement(new { response = new { response_type = responseType, speech = new { plain = new { speech } } } }));

    private void MockConversationThrows(string agentId) =>
        _ctx.HaContext.CallServiceWithResponseAsync("conversation", "process", null,
                Arg.Is<object>(d => GetProperty(d, "agent_id") == agentId))
            .Returns(Task.FromException<JsonElement?>(new HttpRequestException("boom")));

    /// <summary>Mocks the "is this a forward request" classification call that precedes every message.</summary>
    private void MockClassification(string reply) =>
        _ctx.HaContext.CallServiceWithResponseAsync("conversation", "process", null,
                Arg.Is<object>(d => GetProperty(d, "agent_id") == GeminiAgentId && IsClassificationPrompt(d)))
            .Returns(JsonSerializer.SerializeToElement(new { response = new { response_type = "action_done", speech = new { plain = new { speech = reply } } } }));

    private static bool IsClassificationPrompt(object? data) => GetProperty(data, "text")?.Contains(ClassificationMarker) == true;

    [Fact]
    public void TextMessage_FromVincent_IsAnsweredByGemini()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "De woonkamerlamp staat aan");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe de woonkamerlamp aan" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Vincent && GetProperty(GetValue(d, "message"), "Text") == "De woonkamerlamp staat aan"));
        _ctx.HaContext.DidNotReceive().CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => GetProperty(d, "agent_id") == HomeAssistantCloudAgentId));
    }

    [Fact]
    public void ShoppingMessage_AddsTheProductsToTheShoppingList_AndIsNotSentToTheAssistant()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "Boodschappen AH: melk, brood" });
        _ctx.HaContextMock.ProcessPendingOperations();

        foreach (var item in new[] { "Melk", "Brood" })
            _ctx.HaContext.Received(1).CallService("todo", "add_item",
                Arg.Is<ServiceTarget?>(t => t!.EntityIds!.Single() == "todo.boodschappen"), Arg.Is<object?>(d => GetProperty(d, "item") == item));
        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Carleen && GetProperty(GetValue(d, "message"), "Text")!.Contains("Melk, Brood")));
        _ctx.HaContext.DidNotReceive().CallServiceWithResponseAsync("conversation", "process", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Fact]
    public void TextMessage_FromCarleen_IsAlsoHandled()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "Ok");

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "hoe laat is het" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null, Arg.Is<object>(d => GetProperty(d, "to") == Carleen));
    }

    [Fact]
    public void TextMessage_WhenGeminiThrows_FallsBackToHomeAssistantCloud()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationThrows(GeminiAgentId);
        MockConversationResponse(HomeAssistantCloudAgentId, "De woonkamerlamp staat aan");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe de woonkamerlamp aan" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(GetValue(d, "message"), "Text") == "De woonkamerlamp staat aan"));
    }

    [Fact]
    public void TextMessage_WhenGeminiReportsAnError_FallsBackToHomeAssistantCloud()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "Er ging iets mis", responseType: "error");
        MockConversationResponse(HomeAssistantCloudAgentId, "De woonkamerlamp staat aan");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe de woonkamerlamp aan" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(GetValue(d, "message"), "Text") == "De woonkamerlamp staat aan"));
    }

    [Fact]
    public void TextMessage_WhenGeminiJustDoesNotKnowTheAnswer_DoesNotFallBack()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        // A normal (non-error) response that just isn't helpful is still Gemini's real answer, not a failure
        MockConversationResponse(GeminiAgentId, "Sorry, ik snap het niet", responseType: "query_answer");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe iets onmogelijks" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(GetValue(d, "message"), "Text") == "Sorry, ik snap het niet"));
        _ctx.HaContext.DidNotReceive().CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => GetProperty(d, "agent_id") == HomeAssistantCloudAgentId));
    }

    [Fact]
    public void TextMessage_WhenBothAgentsFail_RepliesThatNoAnswerWasReceived()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationThrows(GeminiAgentId);
        MockConversationThrows(HomeAssistantCloudAgentId);

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe de woonkamerlamp aan" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(GetValue(d, "message"), "Text") == "Sorry, ik kreeg geen antwoord van de assistent."));
    }

    [Fact]
    public void TextMessage_FromAnUnknownSender_IsIgnored()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        SendEvent(Stranger, fromMe: false, type: "conversation", message: new { conversation = "doe de deur open" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.DidNotReceiveWithAnyArgs().CallServiceWithResponseAsync(null!, null!);
        _ctx.HaContext.DidNotReceive().CallService("whatsapp", "send_message", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Fact]
    public void TextMessage_SentByTheAssistantItself_IsIgnored()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        // fromMe: true is the assistant's own reply echoed back; must not be treated as an incoming command
        SendEvent(Vincent, fromMe: true, type: "conversation", message: new { conversation = "De woonkamerlamp staat aan" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.DidNotReceiveWithAnyArgs().CallServiceWithResponseAsync(null!, null!);
    }

    [Fact]
    public void VoiceNote_FromVincent_IsTranscribedByGeminiAndAnsweredWithBoth()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        var mediaKey = new byte[32];
        var voiceNote = BuildEncryptedVoiceNote(mediaKey);
        _mediaClient.DownloadAsync("https://example.test/voice.enc", Arg.Any<CancellationToken>()).Returns(voiceNote);
        _assistPipeline.RunSpeechToIntentAsync("Gemini", Arg.Any<byte[]>(), 16000, Arg.Any<CancellationToken>())
            .Returns(new AssistPipelineResult { Success = true, Transcript = "doe de woonkamerlamp aan" });
        // The transcript is sent to the conversation agent itself (with history/forward handling), not the pipeline's own answer
        MockConversationResponse(GeminiAgentId, "De woonkamerlamp staat aan");

        SendEvent(Vincent, fromMe: false, type: "audioMessage", message: new
        {
            audioMessage = new
            {
                url = "https://example.test/voice.enc",
                mimetype = "audio/ogg; codecs=opus",
                mediaKey = Convert.ToBase64String(mediaKey),
                ptt = true,
                seconds = 2
            }
        });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Vincent &&
                                 GetProperty(GetValue(d, "message"), "Text") == "Jij zei: \"doe de woonkamerlamp aan\"\n\nDe woonkamerlamp staat aan"));
        // The decoded audio actually reached the pipeline at the expected sample rate, decrypted and decoded correctly
        _assistPipeline.Received(1).RunSpeechToIntentAsync("Gemini", Arg.Is<byte[]>(pcm => pcm.Length > 0), 16000, Arg.Any<CancellationToken>());
        _assistPipeline.DidNotReceive().RunSpeechToIntentAsync("Home Assistant Cloud", Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void VoiceNote_WhenGeminiPipelineFails_FallsBackToHomeAssistantCloud()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        var mediaKey = new byte[32];
        _mediaClient.DownloadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(BuildEncryptedVoiceNote(mediaKey));
        _assistPipeline.RunSpeechToIntentAsync("Gemini", Arg.Any<byte[]>(), 16000, Arg.Any<CancellationToken>())
            .Returns(new AssistPipelineResult { Success = false, Error = "quota exceeded" });
        _assistPipeline.RunSpeechToIntentAsync("Home Assistant Cloud", Arg.Any<byte[]>(), 16000, Arg.Any<CancellationToken>())
            .Returns(new AssistPipelineResult { Success = true, Transcript = "hoe laat is het" });
        MockConversationResponse(GeminiAgentId, "Het is 14:00");

        SendEvent(Vincent, fromMe: false, type: "audioMessage", message: new
        {
            audioMessage = new { url = "https://example.test/voice.enc", mimetype = "audio/ogg", mediaKey = Convert.ToBase64String(mediaKey), ptt = true, seconds = 1 }
        });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(GetValue(d, "message"), "Text") == "Jij zei: \"hoe laat is het\"\n\nHet is 14:00"));
    }

    [Fact]
    public void VoiceNote_WhenBothPipelinesFail_RepliesThatItCouldNotBeUnderstood()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        var mediaKey = new byte[32];
        _mediaClient.DownloadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(BuildEncryptedVoiceNote(mediaKey));
        _assistPipeline.RunSpeechToIntentAsync(Arg.Any<string>(), Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new AssistPipelineResult { Success = false, Error = "No text recognized" });

        SendEvent(Vincent, fromMe: false, type: "audioMessage", message: new
        {
            audioMessage = new { url = "https://example.test/voice.enc", mimetype = "audio/ogg", mediaKey = Convert.ToBase64String(mediaKey), ptt = true, seconds = 1 }
        });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(GetValue(d, "message"), "Text") == "Ik kon je spraakbericht niet verstaan."));
    }

    [Fact]
    public void WhenDownloadingTheVoiceNoteThrows_RepliesWithAGenericError()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        _mediaClient.DownloadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<byte[]>(new HttpRequestException("boom")));

        SendEvent(Vincent, fromMe: false, type: "audioMessage", message: new
        {
            audioMessage = new { url = "https://example.test/voice.enc", mimetype = "audio/ogg", mediaKey = Convert.ToBase64String(new byte[32]), ptt = true, seconds = 1 }
        });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(GetValue(d, "message"), "Text") == "Er is iets misgegaan bij het verwerken van je bericht."));
    }

    [Fact]
    public void UnknownMessageType_IsIgnored()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        SendEvent(Vincent, fromMe: false, type: "imageMessage", message: new { });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.DidNotReceive().CallService("whatsapp", "send_message", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Fact]
    public void IncomingMessage_IsMarkedAsReadAndMakesTheConnectionAvailable()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "Ok");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "hoe laat is het" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "read_messages", null, Arg.Is<object>(d => IsReadMessagesForVincentsMessage(d)));
        _ctx.HaContext.Received(1).CallService("whatsapp", "send_presence_update", null,
            Arg.Is<object>(d => GetProperty(d, "clientId") == "default" && GetProperty(d, "type") == "available" && GetProperty(d, "to") == Vincent));
    }

    private static bool IsReadMessagesForVincentsMessage(object d)
    {
        var keys = GetValue(GetValue(d, "body"), "keys");
        return GetProperty(d, "clientId") == "default" && keys is { } k &&
               k.GetProperty("id").GetString() == "ABC" &&
               k.GetProperty("remoteJid").GetString() == Vincent &&
               !k.GetProperty("fromMe").GetBoolean();
    }

    [Fact]
    public void FollowUpQuestion_IncludesRecentHistoryAsContext()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "De woonkamerlamp staat aan");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe de woonkamerlamp aan" });
        _ctx.HaContextMock.ProcessPendingOperations();

        MockConversationResponse(GeminiAgentId, "De woonkamerlamp staat nu uit");
        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "wil je het nu weer uitzetten" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => GetProperty(d, "agent_id") == GeminiAgentId && !IsClassificationPrompt(d) &&
                                 GetProperty(d, "text")!.Contains("doe de woonkamerlamp aan") &&
                                 GetProperty(d, "text")!.Contains("De woonkamerlamp staat aan") &&
                                 GetProperty(d, "text")!.Contains("wil je het nu weer uitzetten")));
    }

    [Fact]
    public void FollowUpQuestion_WhenGeminiFails_FallsBackWithThePlainMessageInsteadOfTheHistoryPrefixedOne()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "De woonkamerlamp staat aan");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe de woonkamerlamp aan" });
        _ctx.HaContextMock.ProcessPendingOperations();

        // Gemini fails on the follow-up; the fallback is Home Assistant's built-in sentence-matching agent,
        // which cannot handle the "Eerdere berichten..." context prefix, so it must get the plain message
        MockConversationThrows(GeminiAgentId);
        MockConversationResponse(HomeAssistantCloudAgentId, "De woonkamerlamp staat nu uit");
        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "zet de woonkamerlamp weer uit" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => GetProperty(d, "agent_id") == HomeAssistantCloudAgentId && GetProperty(d, "text") == "zet de woonkamerlamp weer uit"));
        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(GetValue(d, "message"), "Text") == "De woonkamerlamp staat nu uit"));
    }

    [Fact]
    public void History_IsCappedAtTheLastFiveTurns()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        for (var i = 1; i <= 6; i++)
        {
            MockConversationResponse(GeminiAgentId, $"antwoord{i}");
            SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = $"bericht{i}" });
            _ctx.HaContextMock.ProcessPendingOperations();
        }

        MockConversationResponse(GeminiAgentId, "antwoord7");
        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "bericht7" });
        _ctx.HaContextMock.ProcessPendingOperations();

        // Only the last 5 turns (2-6) remain; the first one dropped out
        _ctx.HaContext.Received(1).CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => GetProperty(d, "agent_id") == GeminiAgentId &&
                                 GetProperty(d, "text")!.Contains("bericht7") &&
                                 GetProperty(d, "text")!.Contains("bericht2") &&
                                 !GetProperty(d, "text")!.Contains("bericht1")));
    }

    [Fact]
    public void ForwardRequest_SendsTheLastReplyToTheOtherPersonAndConfirms()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "De woonkamerlamp staat aan");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe de woonkamerlamp aan" });
        _ctx.HaContextMock.ProcessPendingOperations();

        MockClassification("DOORSTUREN");
        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "stuur dit antwoord ook naar carleen" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Carleen && GetProperty(GetValue(d, "message"), "Text")!.Contains("De woonkamerlamp staat aan")));
        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Vincent && GetProperty(GetValue(d, "message"), "Text") == "Ik heb het laatste antwoord doorgestuurd naar Carleen."));
        // The forward request itself was never sent to the conversation agent as a normal question
        _ctx.HaContext.DidNotReceive().CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => GetProperty(d, "text") == "stuur dit antwoord ook naar carleen"));
    }

    [Fact]
    public void ForwardRequest_WithNoPriorReply_SaysThereIsNothingToForward()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification("DOORSTUREN");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "stuur dat net ook naar carleen" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Vincent && GetProperty(GetValue(d, "message"), "Text") == "Er is nog geen eerder antwoord dat ik kan doorsturen."));
        _ctx.HaContext.DidNotReceive().CallService("whatsapp", "send_message", null, Arg.Is<object>(d => GetProperty(d, "to") == Carleen));
    }

    [Fact]
    public void VoiceNote_AlsoSendsASpokenReply()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        var mediaKey = new byte[32];
        _mediaClient.DownloadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(BuildEncryptedVoiceNote(mediaKey));
        _assistPipeline.RunSpeechToIntentAsync("Gemini", Arg.Any<byte[]>(), 16000, Arg.Any<CancellationToken>())
            .Returns(new AssistPipelineResult { Success = true, Transcript = "hoe laat is het" });
        MockConversationResponse(GeminiAgentId, "Het is 14:00");
        _textToSpeech.GetSpeechUrlAsync("Het is 14:00", "nl-NL", Arg.Any<CancellationToken>()).Returns("https://ha.example/tts_proxy/abc.mp3");

        SendEvent(Vincent, fromMe: false, type: "audioMessage", message: new
        {
            audioMessage = new { url = "https://example.test/voice.enc", mimetype = "audio/ogg", mediaKey = Convert.ToBase64String(mediaKey), ptt = true, seconds = 1 }
        });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Vincent &&
                                 GetValue(GetValue(d, "message"), "Audio")!.Value.GetProperty("url").GetString() == "https://ha.example/tts_proxy/abc.mp3" &&
                                 GetValue(GetValue(d, "message"), "Audio")!.Value.GetProperty("ptt").GetBoolean()));
    }

    [Fact]
    public void VoiceNote_WhenTextToSpeechFails_StillSendsTheTextReply()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        var mediaKey = new byte[32];
        _mediaClient.DownloadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(BuildEncryptedVoiceNote(mediaKey));
        _assistPipeline.RunSpeechToIntentAsync("Gemini", Arg.Any<byte[]>(), 16000, Arg.Any<CancellationToken>())
            .Returns(new AssistPipelineResult { Success = true, Transcript = "hoe laat is het" });
        MockConversationResponse(GeminiAgentId, "Het is 14:00");
        _textToSpeech.GetSpeechUrlAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<string>(new HttpRequestException("boom")));

        SendEvent(Vincent, fromMe: false, type: "audioMessage", message: new
        {
            audioMessage = new { url = "https://example.test/voice.enc", mimetype = "audio/ogg", mediaKey = Convert.ToBase64String(mediaKey), ptt = true, seconds = 1 }
        });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(GetValue(d, "message"), "Text") == "Jij zei: \"hoe laat is het\"\n\nHet is 14:00"));
        _ctx.HaContext.DidNotReceive().CallService("whatsapp", "send_message", null, Arg.Is<object>(d => HasAudioBody(d)));
    }

    private static bool HasAudioBody(object d) => GetValue(d, "message")!.Value.TryGetProperty("Audio", out _);

    /// <summary>Builds a short, real Ogg Opus voice note, encrypted the same way WhatsApp encrypts media.</summary>
    private static byte[] BuildEncryptedVoiceNote(byte[] mediaKey)
    {
        var pcm = OggOpusTestFile.Silence(sampleRate: 16000, durationSeconds: 0.1);
        var ogg = OggOpusTestFile.Encode(pcm, sampleRate: 16000);
        return WhatsAppMediaTestEncryptor.Encrypt(ogg, mediaKey, Automation.Helpers.WhatsAppMediaDecryptor.MediaKind.Audio);
    }

    // ---- a reply to a reminder with open tasks ticks them off

    /// <summary>The reminder a person got, as TodoZoneReminders keeps it: these tasks (list, name), numbered from 1, sent just now.</summary>
    private void ReminderFor(string person, params (string List, string Summary)[] tasks) =>
        PendingTodoReminders.Keep(_storage, person, new TodoReminder
        {
            SentAt = _ctx.Scheduler.Now,
            Items = [.. tasks.Select((t, i) => new TodoReminderItem { Number = i + 1, List = t.List, Summary = t.Summary, Uid = $"uid-{t.Summary.ToLowerInvariant()}" })]
        }, _ctx.Scheduler.Now);

    private void VerifyTickedOff(string list, string uid, int times = 1) =>
        _ctx.HaContext.Received(times).CallService("todo", "update_item", Arg.Is<ServiceTarget?>(t => t!.EntityIds!.Single() == list),
            Arg.Is<object?>(d => GetProperty(d, "item") == uid && GetProperty(d, "status") == "completed"));

    private void VerifyReplied(string to, string textPart) =>
        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == to && GetProperty(GetValue(d, "message"), "Text")!.Contains(textPart)));

    private void VerifyAssistantNotAsked() =>
        _ctx.HaContext.DidNotReceive().CallServiceWithResponseAsync("conversation", "process", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());

    [Theory]
    [InlineData("klaar")]
    [InlineData("Done")]
    [InlineData("Oke")]
    [InlineData("gedaan")]
    [InlineData("👍")]
    public void ReplyingToAReminderWithOneTask_TicksItOff_AndIsNotSentToTheAssistant(string text)
    {
        CreateApp();
        ReminderFor(Vincent, ("todo.boodschappen", "Melk"));

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = text });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyTickedOff("todo.boodschappen", "uid-melk");
        VerifyReplied(Vincent, "✅ Afgevinkt: Melk");
        VerifyAssistantNotAsked();
    }

    [Fact]
    public void ReplyingWithTheNumbersThatAreDone_TicksOffThoseTasks()
    {
        CreateApp();
        ReminderFor(Carleen, ("todo.boodschappen", "Melk"), ("todo.boodschappen", "Brood"), ("todo.carleen", "Wasmand"));

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "1 en 3" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyTickedOff("todo.boodschappen", "uid-melk");
        VerifyTickedOff("todo.carleen", "uid-wasmand");
        VerifyTickedOff("todo.boodschappen", "uid-brood", times: 0);
        VerifyReplied(Carleen, "Nog open:\n2. Brood");
    }

    [Fact]
    public void ReplyingWithWhatIsNotDone_TicksOffTheOthers()
    {
        CreateApp();
        ReminderFor(Vincent, ("todo.boodschappen", "Melk"), ("todo.boodschappen", "Brood"), ("todo.boodschappen", "Kaas"));

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "alles behalve 2" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyTickedOff("todo.boodschappen", "uid-melk");
        VerifyTickedOff("todo.boodschappen", "uid-kaas");
        VerifyTickedOff("todo.boodschappen", "uid-brood", times: 0);
    }

    [Fact]
    public void AThumbsUpAsAReaction_TicksOffTheOnlyTask()
    {
        CreateApp();
        ReminderFor(Vincent, ("todo.vincent", "Printer ophalen"));

        SendEvent(Vincent, fromMe: false, type: "reactionMessage",
            message: new { reactionMessage = new { key = new { remoteJid = Vincent, fromMe = true, id = "XYZ" }, text = "👍" } });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyTickedOff("todo.vincent", "uid-printer ophalen");
        VerifyReplied(Vincent, "✅ Afgevinkt: Printer ophalen");
    }

    [Fact]
    public void AThumbsUpAsAReaction_WithSeveralTasksOpen_AsksWhichOnes()
    {
        CreateApp();
        ReminderFor(Vincent, ("todo.vincent", "Printer ophalen"), ("todo.vincent", "Bellen"));

        SendEvent(Vincent, fromMe: false, type: "reactionMessage",
            message: new { reactionMessage = new { key = new { remoteJid = Vincent, fromMe = true, id = "XYZ" }, text = "👍" } });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyReplied(Vincent, "Welke zijn gedaan?");
        _ctx.HaContext.DidNotReceive().CallService("todo", "update_item", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Fact]
    public void AReactionWithoutAReminder_IsIgnored()
    {
        CreateApp();

        SendEvent(Vincent, fromMe: false, type: "reactionMessage", message: new { reactionMessage = new { text = "👍" } });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.DidNotReceive().CallService("whatsapp", "send_message", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
        VerifyAssistantNotAsked();
    }

    // ---- the traffic: the AI reads the message, the commute app answers

    private static string TrafficJson(string who = "zelf", string direction = "onbekend", string mode = "onbekend", string route = "", bool show = false) =>
        $$"""{"intent":"verkeer","wie":"{{who}}","richting":"{{direction}}","vervoer":"{{mode}}","route":"{{route}}","routes_tonen":{{(show ? "true" : "false")}}}""";

    private void TheCommuteAppAnswers(string answer) =>
        _traffic.AnswerAsync(Arg.Any<TrafficRequest>()).Returns(Task.FromResult<string?>(answer));

    private TrafficRequest TheQuestionThatWasAsked() => (TrafficRequest)_traffic.ReceivedCalls().Single(c => c.GetMethodInfo().Name == "AnswerAsync").GetArguments()[0]!;

    [Fact]
    public void ATrafficQuestion_IsAnsweredWithTheMessageOfTheCommuteApp_AndNotSentToTheConversationAgent()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification(TrafficJson());
        TheCommuteAppAnswers("🏠 *Naar huis*\n⏱️ Reistijd: 31 min");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "hoe is het verkeer?" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyReplied(Vincent, "Reistijd: 31 min");
        _ctx.HaContext.DidNotReceive().CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => !IsClassificationPrompt(d)));
    }

    [Fact]
    public void TheQuestion_HasTheAskerFromTheNumber_AndWhatTheAiUnderstood()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification(TrafficJson(who: "vincent", direction: "naar_huis", mode: "ov", route: "hockey"));
        TheCommuteAppAnswers("antwoord");

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "hoe komt Vincent met de trein naar huis" });
        _ctx.HaContextMock.ProcessPendingOperations();

        var question = TheQuestionThatWasAsked();
        question.Asker.Should().Be(AssistantPeople.Carleen);
        question.Subject.Should().Be(AssistantPeople.Vincent);
        question.Direction.Should().Be(CommuteDirection.ToHome);
        question.Mode.Should().Be(TrafficMode.Transit);
        question.Route.Should().Be("hockey");
    }

    [Fact]
    public void WithoutSayingWho_TheQuestionIsAboutTheAsker()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification(TrafficJson());
        TheCommuteAppAnswers("antwoord");

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "hoe is het verkeer" });
        _ctx.HaContextMock.ProcessPendingOperations();

        var question = TheQuestionThatWasAsked();
        question.Asker.Should().Be(AssistantPeople.Carleen);
        question.Subject.Should().Be(AssistantPeople.Carleen);
        question.Direction.Should().BeNull();
        question.Mode.Should().Be(TrafficMode.Default);
    }

    [Fact]
    public void AskingForTheRoutes_IsPassedOn()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification(TrafficJson(show: true));
        TheCommuteAppAnswers("Dit zijn de routes van Vincent");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "welke routes kan ik opvragen?" });
        _ctx.HaContextMock.ProcessPendingOperations();

        TheQuestionThatWasAsked().ShowRoutes.Should().BeTrue();
        VerifyReplied(Vincent, "Dit zijn de routes van Vincent");
    }

    [Fact]
    public void TheClassificationPrompt_HasTheMessageAndWhoSentIt()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification("NORMAAL");
        MockConversationResponse(GeminiAgentId, "ok");

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "hoe laat ben ik thuis?" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => IsClassificationPrompt(d) && GetProperty(d, "text")!.Contains("Bericht van Carleen: \"hoe laat ben ik thuis?\"")));
    }

    [Fact]
    public void ATrafficAnswer_IsTheLastReply_SoStuurDoorForwardsIt()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification(TrafficJson());
        TheCommuteAppAnswers("🏠 *Naar huis*\n⏱️ Reistijd: 31 min");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "hoe is het verkeer?" });
        _ctx.HaContextMock.ProcessPendingOperations();
        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "stuur door" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Carleen && GetProperty(GetValue(d, "message"), "Text")!.Contains("Doorgestuurd van Vincent") &&
                                 GetProperty(GetValue(d, "message"), "Text")!.Contains("Reistijd: 31 min")));
    }

    [Fact]
    public void WhenNothingAnswersTheTraffic_TheMessageGoesToTheConversationAgent()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification(TrafficJson());
        _traffic.AnswerAsync(Arg.Any<TrafficRequest>()).Returns(Task.FromResult<string?>(null));
        MockConversationResponse(GeminiAgentId, "Ik weet het niet precies");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "hoe is het verkeer?" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyReplied(Vincent, "Ik weet het niet precies");
    }

    [Fact]
    public void WhenTheAiCannotBeReached_AMessageAboutTheTrafficIsAnAnswerOfTheNormalAgent()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationThrows(GeminiAgentId);
        MockConversationResponse(HomeAssistantCloudAgentId, "Daar kan ik niets mee");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "hoe is het verkeer?" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _traffic.DidNotReceive().AnswerAsync(Arg.Any<TrafficRequest>());
        VerifyReplied(Vincent, "Daar kan ik niets mee");
    }

    // ---- who is asking: the number tells, so "ik" is that person

    private void WorkWeek(string person, string tomorrow)
    {
        // The test clock starts on Saturday 1 January 2000: tomorrow is a Sunday
        _ctx.HaContext.GetState($"input_select.werkdag_{person}_zondag").Returns(new EntityState { State = tomorrow });
        _ctx.HaContext.GetState($"input_select.werkdag_{person}_zaterdag").Returns(new EntityState { State = "Vrij" });
    }

    [Fact]
    public void TheConversationAgentGetsToKnowWhoIsAsking_SoIkIsThatPerson()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        WorkWeek("vincent", "Thuis");
        MockConversationResponse(GeminiAgentId, "Je werkt morgen van 08:30 tot 17:00.");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "Hoe laat moet ik morgen werken?" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => GetProperty(d, "agent_id") == GeminiAgentId && !IsClassificationPrompt(d)
                                 && GetProperty(d, "text")!.Contains("Je praat via WhatsApp met Vincent")
                                 && GetProperty(d, "text")!.Contains("Morgen (zondag) werkt Vincent thuis van 08:30 tot 17:00.")
                                 && GetProperty(d, "text")!.Contains("Hoe laat moet ik morgen werken?")));
    }

    [Fact]
    public void ForCarleen_TheAgentIsToldThatIkIsCarleen()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        WorkWeek("carleen", "Vrij");
        MockConversationResponse(GeminiAgentId, "Je hebt morgen vrij.");

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "Moet ik morgen werken?" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => GetProperty(d, "agent_id") == GeminiAgentId && !IsClassificationPrompt(d)
                                 && GetProperty(d, "text")!.Contains("Je praat via WhatsApp met Carleen")
                                 && GetProperty(d, "text")!.Contains("Morgen (zondag) is Carleen vrij.")));
    }

    [Fact]
    public void TheFallbackAgent_StillGetsThePlainMessage()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationThrows(GeminiAgentId);
        MockConversationResponse(HomeAssistantCloudAgentId, "Het licht is uit");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe het licht uit" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallServiceWithResponseAsync("conversation", "process", null,
            Arg.Is<object>(d => GetProperty(d, "agent_id") == HomeAssistantCloudAgentId && GetProperty(d, "text") == "doe het licht uit"));
    }

    // ---- help: what can be done over WhatsApp

    [Theory]
    [InlineData("help")]
    [InlineData("Wat kan je?")]
    public void AskingForHelp_AnswersWithTheOverview_AndIsNotSentToTheAssistant(string text)
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = text });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyReplied(Vincent, "*Wat kan ik via WhatsApp?*");
        VerifyReplied(Vincent, "naar Carleen");
        VerifyAssistantNotAsked();
    }

    [Fact]
    public void TheOverviewForCarleen_NamesVincentForForwarding()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "help" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyReplied(Carleen, "naar Vincent");
    }

    [Fact]
    public void AskingForHelp_WhileAReminderIsOpen_StillAnswersWithTheOverview_AndTicksNothingOff()
    {
        CreateApp();
        ReminderFor(Vincent, ("todo.boodschappen", "Melk"));
        _ctx.HaContextMock.ProcessPendingOperations();

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "help" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyReplied(Vincent, "*Wat kan ik via WhatsApp?*");
        _ctx.HaContext.DidNotReceive().CallService("todo", "update_item", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Fact]
    public void HelpWithAQuestion_IsAskedToTheAssistant()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "Natuurlijk, wat wil je weten?");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "help mij met de lamp" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyReplied(Vincent, "Natuurlijk, wat wil je weten?");
    }

    [Fact]
    public void WithoutAReminder_KlaarGoesToTheAssistantAsBefore()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "Waar ben je klaar mee?");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "klaar" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyReplied(Vincent, "Waar ben je klaar mee?");
        _ctx.HaContext.DidNotReceive().CallService("todo", "update_item", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Fact]
    public void ANormalMessage_WhileAReminderIsOpen_GoesToTheAssistant()
    {
        CreateApp();
        ReminderFor(Vincent, ("todo.boodschappen", "Melk"));
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "Het is half drie");

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "hoe laat is het" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyReplied(Vincent, "Het is half drie");
        _ctx.HaContext.DidNotReceive().CallService("todo", "update_item", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Fact]
    public void TheReminderOfVincent_CannotBeAnsweredByCarleen()
    {
        CreateApp();
        ReminderFor(Vincent, ("todo.boodschappen", "Melk"));
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "Waar ben je klaar mee?");

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "klaar" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.DidNotReceive().CallService("todo", "update_item", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
        VerifyReplied(Carleen, "Waar ben je klaar mee?");
    }

    [Fact]
    public void AShortOk_AfterAnAnswerOfTheAssistant_IsAnAnswerToThatAnswer_NotToTheReminder()
    {
        CreateApp();
        ReminderFor(Vincent, ("todo.boodschappen", "Melk"));
        _ctx.AdvanceTimeBy(TimeSpan.FromMinutes(5).Ticks);
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "De woonkamerlamp staat aan");
        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe de woonkamerlamp aan" });
        _ctx.HaContextMock.ProcessPendingOperations();
        _ctx.AdvanceTimeBy(TimeSpan.FromMinutes(1).Ticks);

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "ok" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.DidNotReceive().CallService("todo", "update_item", Arg.Any<ServiceTarget?>(), Arg.Any<object?>());
    }

    [Fact]
    public void AClearReply_AfterAnAnswerOfTheAssistant_StillTicksOff()
    {
        CreateApp();
        ReminderFor(Vincent, ("todo.boodschappen", "Melk"), ("todo.boodschappen", "Brood"));
        _ctx.AdvanceTimeBy(TimeSpan.FromMinutes(5).Ticks);
        _ctx.HaContextMock.ProcessPendingOperations();
        MockConversationResponse(GeminiAgentId, "De woonkamerlamp staat aan");
        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "doe de woonkamerlamp aan" });
        _ctx.HaContextMock.ProcessPendingOperations();
        _ctx.AdvanceTimeBy(TimeSpan.FromMinutes(1).Ticks);

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "1 en 2" });
        _ctx.HaContextMock.ProcessPendingOperations();

        VerifyTickedOff("todo.boodschappen", "uid-melk");
        VerifyTickedOff("todo.boodschappen", "uid-brood");
    }

    [Fact]
    public void DashboardMessageIntent_PostsMessageAndRepliesConfirmation()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification("""{"intent":"dashboard_bericht","bericht":"Ik ben om 18:00 thuis","voor_wie":"carleen","duur":"2 uur"}""");
        var now = _ctx.Scheduler.Now;
        var item = new Automation.Models.Messages.DashboardMessageItem
        {
            Id = "abc123",
            Text = "Ik ben om 18:00 thuis",
            Sender = "Vincent",
            Recipient = "Carleen",
            CreatedAt = now,
            ExpiresAt = now.AddHours(2),
            Status = "actief"
        };
        _dashboardMessages.PostMessage("Vincent", "Ik ben om 18:00 thuis", "Carleen", "2 uur", Arg.Any<DateTimeOffset>())
            .Returns(new Automation.Models.Messages.DashboardMessageResult(true, item));

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "Zet op het dashboard voor Carleen voor 2 uur: Ik ben om 18:00 thuis" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _dashboardMessages.Received(1).PostMessage("Vincent", "Ik ben om 18:00 thuis", "Carleen", "2 uur", Arg.Any<DateTimeOffset>());
        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Vincent && GetProperty(GetValue(d, "message"), "Text")!.Contains("Op het dashboard gezet")));
    }

    [Fact]
    public void AnnouncementIntent_WholeHouseDefault_AnnouncesAndReplies()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification("""{"intent":"omroepen","bericht":"Het eten is klaar","ruimte":"hele_huis"}""");
        _dashboardMessages.Announce("Carleen", "Het eten is klaar", "Hele huis")
            .Returns(new Automation.Models.Messages.AnnouncementResult(true, "Hele huis", "media_player.hele_huis", "Carleen zegt: Het eten is klaar"));

        SendEvent(Carleen, fromMe: false, type: "conversation", message: new { conversation = "Roep om: het eten is klaar" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _dashboardMessages.Received(1).Announce("Carleen", "Het eten is klaar", "Hele huis");
        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Carleen && GetProperty(GetValue(d, "message"), "Text")!.Contains("Omgeroepen door het hele huis")));
    }

    [Fact]
    public void AnnouncementIntent_SpecificRoomWhenSleeping_RepliesSleepNotice()
    {
        CreateApp();
        _ctx.HaContextMock.ProcessPendingOperations();
        MockClassification("""{"intent":"omroepen","bericht":"Wakker worden","ruimte":"woonkamer"}""");
        _dashboardMessages.Announce("Vincent", "Wakker worden", "Woonkamer")
            .Returns(new Automation.Models.Messages.AnnouncementResult(false, "Woonkamer", "media_player.woonkamer", "Wakker worden", "Er slaapt iemand"));

        SendEvent(Vincent, fromMe: false, type: "conversation", message: new { conversation = "Roep in de woonkamer om: wakker worden" });
        _ctx.HaContextMock.ProcessPendingOperations();

        _ctx.HaContext.Received(1).CallService("whatsapp", "send_message", null,
            Arg.Is<object>(d => GetProperty(d, "to") == Vincent && GetProperty(GetValue(d, "message"), "Text")!.Contains("iemand slaapt")));
    }

    private static string? GetProperty(object? obj, string name)
    {
        var json = JsonSerializer.SerializeToElement(obj);
        return json.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    private static JsonElement? GetValue(object? obj, string name)
    {
        var json = JsonSerializer.SerializeToElement(obj);
        return json.TryGetProperty(name, out var value) ? value : null;
    }
}
