using Automation.Helpers;
using Automation.Models.WhatsApp;
using FluentAssertions;
using Xunit;

namespace TestAutomation.Apps.General;

public class MessageIntentTests
{
    private static MessageIntent Read(string? reply) => MessageIntentReader.Read(reply);

    // ---- reading what the agent answers

    [Fact]
    public void ATrafficQuestion_IsReadWithAllItsParts()
    {
        var intent = Read("""{"intent":"verkeer","wie":"carleen","richting":"naar_huis","vervoer":"ov","route":"hockey","routes_tonen":false}""");

        intent.Kind.Should().Be(MessageIntentKind.Traffic);
        intent.Traffic.Should().Be(new TrafficQuestion("carleen", "naar_huis", "ov", "hockey", false));
    }

    [Fact]
    public void WhatTheMessageDoesNotSay_IsLeftOpen()
    {
        var intent = Read("""{"intent":"verkeer"}""");

        intent.Traffic.Should().Be(new TrafficQuestion("zelf", "onbekend", "onbekend", null, false));
    }

    [Theory]
    [InlineData("""{"intent":"verkeer","route":""}""")]
    [InlineData("""{"intent":"verkeer","route":"null"}""")]
    [InlineData("""{"intent":"verkeer","route":null}""")]
    public void AnEmptyRoute_IsNoRoute(string reply)
    {
        Read(reply).Traffic!.Route.Should().BeNull();
    }

    [Fact]
    public void AskingForTheRoutes_IsReadAsAWish_ToSeeThem()
    {
        Read("""{"intent":"verkeer","routes_tonen":true}""").Traffic!.ShowRoutes.Should().BeTrue();
    }

    [Theory]
    [InlineData("""{"intent":"VERKEER","wie":"Vincent","richting":"Naar_Kantoor","vervoer":"AUTO"}""", "vincent", "naar_kantoor", "auto")]
    [InlineData("""{"intent":"verkeer","wie":"iemand anders","richting":"zuid","vervoer":"fiets"}""", "zelf", "onbekend", "onbekend")]
    public void ACaseOrAValueThatIsNotAllowed_IsMadeRightOrLeftOpen(string reply, string who, string direction, string mode)
    {
        var traffic = Read(reply).Traffic!;

        (traffic.Who, traffic.Direction, traffic.Mode).Should().Be((who, direction, mode));
    }

    [Theory]
    [InlineData("""{"intent":"doorsturen"}""")]
    [InlineData("DOORSTUREN")]
    [InlineData("  doorsturen. ")]
    [InlineData("Dat is een verzoek om DOORSTUREN.")]
    public void ARequestToForward_IsReadAsForward(string reply)
    {
        Read(reply).Kind.Should().Be(MessageIntentKind.Forward);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("NORMAAL")]
    [InlineData("Ik weet het niet")]
    [InlineData("""{"intent":"normaal"}""")]
    [InlineData("""{"intent":"iets anders"}""")]
    [InlineData("""{"intent": verkeer""")]
    [InlineData("{}")]
    public void EverythingElse_IsANormalMessage(string? reply)
    {
        Read(reply).Kind.Should().Be(MessageIntentKind.Normal);
    }

    [Fact]
    public void TheJsonCanBeInACodeBlockOrHaveTextAround()
    {
        var reply = "Natuurlijk!\n```json\n{\"intent\":\"verkeer\",\"wie\":\"zelf\",\"vervoer\":\"auto\"}\n```\nSucces.";

        var intent = Read(reply);

        intent.Kind.Should().Be(MessageIntentKind.Traffic);
        intent.Traffic!.Mode.Should().Be("auto");
    }

    // ---- the prompt

    [Fact]
    public void ThePrompt_HasTheMessageTheSenderAndTheWayToAnswer()
    {
        var prompt = MessageIntentReader.Prompt("hoe is het verkeer naar huis?", "Vincent", []);

        prompt.Should().Contain("Bericht van Vincent: \"hoe is het verkeer naar huis?\"").And.Contain("JSON").And.Contain("verkeer").And.Contain("doorsturen")
            .And.Contain("Antwoord ALLEEN met het woord NORMAAL");
    }

    [Fact]
    public void ThePrompt_TellsWhoTheSenderIs_SoMijnVrouwCanBeResolved()
    {
        MessageIntentReader.Prompt("hoe komt mijn vrouw thuis", "Vincent", []).Should().Contain("zelf = Vincent");
        MessageIntentReader.Prompt("hoe komt mijn man thuis", "Carleen", []).Should().Contain("zelf = Carleen");
    }

    [Fact]
    public void ThePrompt_HasTheLastTwoExchanges_SoAFollowUpIsUnderstood_AndShortensALongReply()
    {
        var history = new List<WhatsAppConversationTurn>
        {
            new() { UserMessage = "oud bericht", AssistantReply = "oud antwoord" },
            new() { UserMessage = "hoe is het verkeer", AssistantReply = "🏠 *Naar huis*\n" + new string('x', 600) },
            new() { UserMessage = "en met de trein?", AssistantReply = "🚆 *Naar huis met het OV*" }
        };

        var prompt = MessageIntentReader.Prompt("en voor Carleen?", "Vincent", history);

        prompt.Should().Contain("hoe is het verkeer").And.Contain("en met de trein?").And.Contain("Naar huis met het OV").And.NotContain("oud bericht");
        prompt.Should().NotContain(new string('x', 400));
        prompt.Should().Contain("…");
    }

    [Fact]
    public void ADashboardMessage_IsReadWithTextRecipientAndDuration()
    {
        var intent = Read("""{"intent":"dashboard_bericht","bericht":"Ik ben om 18:00 thuis","voor_wie":"carleen","duur":"2 uur"}""");

        intent.Kind.Should().Be(MessageIntentKind.DashboardMessage);
        intent.DashboardMessage.Should().Be(new DashboardMessageRequest("Ik ben om 18:00 thuis", "Carleen", "2 uur"));
    }

    [Fact]
    public void AnAnnouncement_DefaultsToWholeHouseAndMapsRoom()
    {
        var whole = Read("""{"intent":"omroepen","bericht":"Eten is klaar","ruimte":""}""");
        var kitchen = Read("""{"intent":"omroepen","bericht":"Koffie is klaar","ruimte":"keuken"}""");

        whole.Kind.Should().Be(MessageIntentKind.Announcement);
        whole.Announcement.Should().Be(new AnnouncementRequest("Eten is klaar", "Hele huis"));
        kitchen.Kind.Should().Be(MessageIntentKind.Announcement);
        kitchen.Announcement.Should().Be(new AnnouncementRequest("Koffie is klaar", "Keuken"));
    }
}
