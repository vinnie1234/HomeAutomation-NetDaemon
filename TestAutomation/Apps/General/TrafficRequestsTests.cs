using Automation.Helpers;
using Automation.Models.Traffic;
using FluentAssertions;
using Xunit;

namespace TestAutomation.Apps.General;

public class TrafficRequestsTests
{
    [Fact]
    public void WhatTheAiUnderstood_BecomesAQuestionAboutTheRightPerson()
    {
        var request = TrafficRequests.From(new TrafficQuestion("carleen", "naar_huis", "ov", "hockey", false), AssistantPeople.Vincent);

        request.Asker.Should().Be(AssistantPeople.Vincent);
        request.Subject.Should().Be(AssistantPeople.Carleen);
        request.Direction.Should().Be(CommuteDirection.ToHome);
        request.Mode.Should().Be(TrafficMode.Transit);
        request.Route.Should().Be("hockey");
        request.ShowRoutes.Should().BeFalse();
    }

    [Theory]
    [InlineData("zelf")]
    [InlineData("onbekend")]
    [InlineData("")]
    public void WithoutAnotherPerson_TheQuestionIsAboutTheAsker(string who)
    {
        TrafficRequests.From(new TrafficQuestion(who, "onbekend", "onbekend", null, false), AssistantPeople.Carleen).Subject.Should().Be(AssistantPeople.Carleen);
    }

    [Theory]
    [InlineData("naar_kantoor", CommuteDirection.ToWork)]
    [InlineData("naar_huis", CommuteDirection.ToHome)]
    public void ADirection_IsTranslated(string direction, CommuteDirection expected)
    {
        TrafficRequests.From(new TrafficQuestion("zelf", direction, "onbekend", null, false), AssistantPeople.Vincent).Direction.Should().Be(expected);
    }

    [Theory]
    [InlineData("onbekend")]
    [InlineData("")]
    [InlineData("zuid")]
    public void WithoutADirectionSaid_ItIsLeftToWhereThePersonIs(string direction)
    {
        TrafficRequests.From(new TrafficQuestion("zelf", direction, "onbekend", null, false), AssistantPeople.Vincent).Direction.Should().BeNull();
    }

    [Theory]
    [InlineData("auto", TrafficMode.Car)]
    [InlineData("ov", TrafficMode.Transit)]
    [InlineData("beide", TrafficMode.Both)]
    [InlineData("onbekend", TrafficMode.Default)]
    public void TheWay_IsTranslated(string mode, TrafficMode expected)
    {
        TrafficRequests.From(new TrafficQuestion("zelf", "onbekend", mode, null, false), AssistantPeople.Vincent).Mode.Should().Be(expected);
    }

    [Theory]
    [InlineData("Vincent")]
    [InlineData("carleen")]
    [InlineData("naar Vincent")]
    [InlineData("  Naar Carleen ")]
    public void ThePersonAsRoute_IsNotARouteName_ItMeansTheWayToWhereThatPersonIs(string route)
    {
        // seen with the real AI: "hoe moet ik naar Vincent met het OV" gives the route "Vincent"
        TrafficRequests.From(new TrafficQuestion("zelf", "onbekend", "ov", route, false), AssistantPeople.Carleen).Route.Should().BeNull();
    }

    [Theory]
    [InlineData("hockey")]
    [InlineData("naar hockey")]
    public void ThePlaceAsRoute_StaysTheNameOfTheRoute(string route)
    {
        TrafficRequests.From(new TrafficQuestion("zelf", "onbekend", "onbekend", route, false), AssistantPeople.Vincent).Route.Should().Be(route);
    }

    [Fact]
    public async Task TheLinkToTheCommuteApp_AsksWhateverRegisteredAsAnswerer()
    {
        var answers = new TrafficAnswers();
        var request = TrafficRequests.From(new TrafficQuestion("zelf", "onbekend", "onbekend", null, true), AssistantPeople.Vincent);

        (await answers.AnswerAsync(request)).Should().BeNull("nothing answers yet");

        answers.Register(asked => Task.FromResult<string?>($"antwoord voor {asked.Subject.Name}"));

        (await answers.AnswerAsync(request)).Should().Be("antwoord voor Vincent");
    }

    [Fact]
    public async Task ASecondAnswerer_ReplacesTheFirst_AsAfterARestartOfTheCommuteApp()
    {
        var answers = new TrafficAnswers();
        var request = TrafficRequests.From(new TrafficQuestion("zelf", "onbekend", "onbekend", null, false), AssistantPeople.Vincent);
        answers.Register(_ => Task.FromResult<string?>("oud"));
        answers.Register(_ => Task.FromResult<string?>("nieuw"));

        (await answers.AnswerAsync(request)).Should().Be("nieuw");
    }
}
