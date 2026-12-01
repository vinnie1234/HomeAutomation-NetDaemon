using Automation.Helpers;
using Automation.Models.Advent;
using FluentAssertions;
using Xunit;

namespace TestAutomation.Apps.General;

public class AdventPlanTests
{
    private static readonly DateOnly FirstOfDecember = new(2026, 12, 1);

    private static AdventCalendar Calendar(string id, DateOnly? openedOn = null) => new(id, id, $"https://{id}.nl/advent", openedOn);

    [Theory]
    [InlineData(2026, 11, 30, false)]
    [InlineData(2026, 12, 1, true)]
    [InlineData(2026, 12, 24, true)]
    [InlineData(2026, 12, 25, false)]
    [InlineData(2027, 1, 1, false)]
    public void TheAdvent_IsTheFirstTo24thOfDecember(int year, int month, int day, bool expected)
    {
        AdventPlan.IsAdvent(new DateOnly(year, month, day)).Should().Be(expected);
    }

    [Theory]
    [InlineData(2026, 10, 31, false)]
    [InlineData(2026, 11, 1, true)]
    [InlineData(2026, 12, 24, true)]
    [InlineData(2026, 12, 25, false)]
    public void TheSeason_IsNovemberAndTheAdvent_SoCalendarsCanBeAddedInTime(int year, int month, int day, bool expected)
    {
        AdventPlan.InSeason(new DateOnly(year, month, day)).Should().Be(expected);
    }

    [Fact]
    public void WithoutCalendars_ThereIsNothingToOpen()
    {
        AdventPlan.StatusOf([], new DateTime(2026, 12, 5, 22, 0, 0)).Should().Be(AdventStatus.Empty);
    }

    [Fact]
    public void InNovember_ThereIsNothingToOpenYet_AndNoAlert()
    {
        AdventPlan.StatusOf([Calendar("a")], new DateTime(2026, 11, 30, 22, 0, 0)).Should().Be(AdventStatus.Waiting);
    }

    [Theory]
    [InlineData(2026, 10, 31)]
    [InlineData(2026, 12, 25)]
    [InlineData(2027, 1, 6)]
    public void OutsideTheSeason_TheListIsOff_WhateverIsInIt(int year, int month, int day)
    {
        AdventPlan.StatusOf([Calendar("a")], new DateTime(year, month, day, 22, 0, 0)).Should().Be(AdventStatus.Off);
        AdventPlan.StatusOf([], new DateTime(year, month, day, 22, 0, 0)).Should().Be(AdventStatus.Off);
    }

    [Fact]
    public void WhenEveryCalendarIsOpenedToday_ItIsDone_EvenInTheEvening()
    {
        var day = new DateTime(2026, 12, 5, 22, 0, 0);
        AdventPlan.StatusOf([Calendar("a", new DateOnly(2026, 12, 5)), Calendar("b", new DateOnly(2026, 12, 5))], day).Should().Be(AdventStatus.Done);
    }

    [Theory]
    [InlineData(0, 0, AdventStatus.Open)]
    [InlineData(12, 0, AdventStatus.Open)]
    [InlineData(20, 59, AdventStatus.Open)]
    [InlineData(21, 0, AdventStatus.Alert)]
    [InlineData(23, 59, AdventStatus.Alert)]
    public void AnUnopenedCalendar_IsAnAlertFrom2100UntilMidnight(int hour, int minute, AdventStatus expected)
    {
        AdventPlan.StatusOf([Calendar("a", FirstOfDecember), Calendar("b")], new DateTime(2026, 12, 2, hour, minute, 0)).Should().Be(expected);
    }

    [Fact]
    public void ACalendarOpenedYesterday_IsToBeOpenedAgainToday()
    {
        AdventPlan.StatusOf([Calendar("a", FirstOfDecember)], new DateTime(2026, 12, 2, 8, 0, 0)).Should().Be(AdventStatus.Open);
    }

    [Fact]
    public void EveryStatus_HasItsOwnWordForTheSensor()
    {
        Enum.GetValues<AdventStatus>().Select(AdventPlan.StateOf).Should().OnlyHaveUniqueItems().And.HaveCount(6);
        AdventPlan.StateOf(AdventStatus.Alert).Should().Be("melding");
    }

    [Theory]
    [InlineData("https://www.lego.com/nl-nl/advent", "https://www.lego.com/nl-nl/advent")]
    [InlineData("lego.com/advent", "https://lego.com/advent")]
    [InlineData("  http://kpn.com/adventskalender?a=1&b=2  ", "http://kpn.com/adventskalender?a=1&b=2")]
    [InlineData("HTTPS://Action.NL", "https://action.nl/")]
    public void ALink_IsMadeOfWhatWasPasted(string pasted, string expected)
    {
        AdventPlan.ParseUrl(pasted)!.AbsoluteUri.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("lego")]
    [InlineData("javascript:alert(1)")]
    [InlineData("javascript://lego.com/%0aalert(1)")]
    [InlineData("ftp://lego.com/advent")]
    [InlineData("https://lego .com")]
    [InlineData("mijn adventskalender")]
    public void SomethingThatIsNotAWebAddress_IsNotALink(string? pasted)
    {
        AdventPlan.ParseUrl(pasted).Should().BeNull();
    }

    [Fact]
    public void ALinkTooLongForTheHelper_IsNotALink()
    {
        AdventPlan.ParseUrl($"https://lego.com/{new string('a', AdventPlan.MaxUrlLength)}").Should().BeNull();
        AdventPlan.ParseUrl($"https://lego.com/{new string('a', AdventPlan.MaxUrlLength - "https://lego.com/".Length)}").Should().NotBeNull();
    }

    [Theory]
    [InlineData("https://www.lego.com/advent", "Lego")]
    [InlineData("https://shop.kpn.com/advent", "Kpn")]
    [InlineData("https://action.nl", "Action")]
    public void WithoutAName_TheCalendarIsCalledAfterTheSite(string url, string expected)
    {
        AdventPlan.NameOf(null, new Uri(url)).Should().Be(expected);
        AdventPlan.NameOf("  ", new Uri(url)).Should().Be(expected);
    }

    [Fact]
    public void ANameThatWasTyped_IsKept_ButNotTooLong()
    {
        AdventPlan.NameOf("  Lego Star Wars ", new Uri("https://lego.com")).Should().Be("Lego Star Wars");
        AdventPlan.NameOf(new string('x', 200), new Uri("https://lego.com")).Should().HaveLength(60);
    }

    [Fact]
    public void WithoutALink_TheTypedNameIsTheName()
    {
        AdventPlan.NameOf("Papieren kalender van oma", null).Should().Be("Papieren kalender van oma");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void WithoutALinkAndWithoutAName_ThereIsNoName(string? typed)
    {
        var act = () => AdventPlan.NameOf(typed, null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ACalendarWithTheSameLink_IsAlreadyThere_WhateverItIsCalled()
    {
        AdventCalendar[] list = [new("a", "Lego", "https://lego.com/advent")];

        AdventPlan.IsAlreadyThere(list, "Iets anders", new Uri("https://LEGO.com/advent/")).Should().BeTrue();
        AdventPlan.IsAlreadyThere(list, "Lego", new Uri("https://lego.com/andere")).Should().BeFalse("the same name with another link is another calendar");
    }

    [Fact]
    public void WithoutALink_OnlyACalendarWithoutALinkAndTheSameName_IsAlreadyThere()
    {
        AdventCalendar[] list = [new("a", "Oma", null), new("b", "Lego", "https://lego.com/advent")];

        AdventPlan.IsAlreadyThere(list, "oma", null).Should().BeTrue();
        AdventPlan.IsAlreadyThere(list, "Lego", null).Should().BeFalse("the one called Lego has a link");
        AdventPlan.IsAlreadyThere(list, "Tante", null).Should().BeFalse();
    }

    [Theory]
    [InlineData("https://lego.com/advent", "https://lego.com/advent/", true)]
    [InlineData("https://lego.com/advent", "HTTPS://LEGO.COM/ADVENT", true)]
    [InlineData("https://lego.com/advent", "https://lego.com/advent2", false)]
    public void TheSameAddress_IsTheSameCalendar(string first, string second, bool expected)
    {
        AdventPlan.SameUrl(first, second).Should().Be(expected);
    }
}
