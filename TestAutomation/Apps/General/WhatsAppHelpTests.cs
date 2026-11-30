using Automation.Helpers;
using FluentAssertions;
using Xunit;

namespace TestAutomation.Apps.General;

public class WhatsAppHelpTests
{
    [Theory]
    [InlineData("help")]
    [InlineData("Help")]
    [InlineData("HELP!")]
    [InlineData("/help")]
    [InlineData("  help  ")]
    [InlineData("hulp")]
    [InlineData("Hulp nodig?")]
    [InlineData("help me")]
    [InlineData("info")]
    [InlineData("menu")]
    [InlineData("commando's")]
    [InlineData("commandos")]
    [InlineData("mogelijkheden")]
    [InlineData("hoe werkt dit?")]
    [InlineData("Wat kan je?")]
    [InlineData("wat kun jij allemaal?")]
    [InlineData("Wat kan ik doen?")]
    [InlineData("wat kan ik allemaal sturen")]
    [InlineData("wat kan ik vragen?!")]
    public void AskingForHelp_IsARequestForTheOverview(string text)
    {
        WhatsAppHelp.IsRequest(text).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("?")]
    [InlineData("help mij met de lamp")]
    [InlineData("kun je me helpen met de boodschappen")]
    [InlineData("doe de woonkamerlamp aan")]
    [InlineData("wat kan ik koken vanavond")]
    [InlineData("wat kan je me vertellen over het weer")]
    [InlineData("klaar")]
    [InlineData("info over de wasmachine")]
    [InlineData("Boodschappen help")]
    public void ANormalMessage_IsNotARequestForTheOverview(string? text)
    {
        WhatsAppHelp.IsRequest(text).Should().BeFalse();
    }

    [Fact]
    public void TheOverview_NamesWhatCanBeDone_AndTheOtherPersonForForwarding()
    {
        var text = WhatsAppHelp.Text("Carleen");

        text.Should().Contain("Boodschappen melk, brood, kaas").And.Contain("klaar").And.Contain("alles behalve 2")
            .And.Contain("stuur door").And.Contain("Carleen").And.Contain("spraakbericht").And.Contain("help");
    }

    [Fact]
    public void TheOverview_ExplainsThatTheNumberTellsWhoYouAre_AndAsksAboutWorkAndTheOtherPerson()
    {
        var text = WhatsAppHelp.Text("Carleen");

        text.Should().Contain("Aan je nummer weet ik wie je bent").And.Contain("Hoe laat moet ik morgen werken?").And.Contain("Waar is Carleen?");
    }

    [Fact]
    public void TheOverview_ExplainsTheTrafficInYourOwnWords_TheChoiceOfRoute_AndHowToAskForAnother()
    {
        var text = WhatsAppHelp.Text("Carleen");

        text.Should().Contain("Hoe is het verkeer?").And.Contain("En met de trein?").And.Contain("de weg naar huis").And.Contain("de weg naar kantoor")
            .And.Contain("Hoe komt Carleen thuis?").And.Contain("met de auto").And.Contain("welke routes zijn er?").And.Contain("dan vraag ik het je");
    }

    [Fact]
    public void TheOverview_IsFitForAWhatsAppMessage()
    {
        // WhatsApp takes 4096 characters in a message, and the overview should be read in one go
        WhatsAppHelp.Text("Vincent").Length.Should().BeLessThan(3000);
    }
}
