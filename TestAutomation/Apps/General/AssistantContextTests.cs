using Automation.apps.General.Work;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Persons;
using FluentAssertions;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class AssistantContextTests
{
    /// <summary>Monday 30 November 2026, 14:05 Dutch time.</summary>
    private static readonly DateTimeOffset Monday = new(2026, 11, 30, 13, 5, 0, TimeSpan.Zero);

    private readonly AppTestContext _ctx = AppTestContext.New();
    private readonly IDataRepository _storage = Substitute.For<IDataRepository>();

    private void SetState(string entityId, string state) =>
        _ctx.HaContext.GetState(entityId).Returns(new EntityState { EntityId = entityId, State = state });

    private string Build(AssistantPerson asker) => new AssistantContext(_ctx.HaContext, _storage).Build(asker, Monday);

    /// <summary>The usual week of Vincent: office on Monday and Friday, home on Tuesday to Thursday, free in the weekend; Carleen is free.</summary>
    private void UsualWeek()
    {
        foreach (var (day, setting) in new[] { ("maandag", "Kantoor"), ("dinsdag", "Thuis"), ("woensdag", "Thuis"), ("donderdag", "Thuis"), ("vrijdag", "Kantoor"), ("zaterdag", "Vrij"), ("zondag", "Vrij") })
        {
            SetState($"input_select.werkdag_vincent_{day}", setting);
            SetState($"input_select.werkdag_carleen_{day}", "Vrij");
        }

        SetState("input_boolean.vrij_vincent", "off");
        SetState("input_boolean.vrij_carleen", "off");
        SetState("input_boolean.vakantie_vincent", "off");
        SetState("input_boolean.vakantie_carleen", "off");
        SetState("input_boolean.onvacation", "off");
        SetState("person.vincent_maarschalkerweerd", "Werk");
        SetState("person.carleen", "home");
    }

    [Fact]
    public void TheNumberTellsWhoIsAsking_SoIkIsThatPerson()
    {
        UsualWeek();

        var forVincent = Build(AssistantPeople.Vincent);
        var forCarleen = Build(AssistantPeople.Carleen);

        forVincent.Should().Contain("Je praat via WhatsApp met Vincent").And.Contain("gaan over Vincent").And.Contain("Carleen is de partner van Vincent");
        forCarleen.Should().Contain("Je praat via WhatsApp met Carleen").And.Contain("gaan over Carleen").And.Contain("Vincent is de partner van Carleen");
    }

    [Fact]
    public void TheDateAndTime_AreInDutchTime()
    {
        UsualWeek();

        Build(AssistantPeople.Vincent).Should().Contain("Het is nu maandag 30 november 2026, 14:05 uur.");
    }

    [Theory]
    [InlineData("home", "Vincent: nu thuis.")]
    [InlineData("Werk", "Vincent: nu bij Werk.")]
    [InlineData("not_home", "Vincent: nu niet thuis (onderweg of ergens anders).")]
    [InlineData("unknown", "Vincent: de plek is nu niet bekend.")]
    [InlineData("unavailable", "Vincent: de plek is nu niet bekend.")]
    public void WhereSomeoneIs_ComesFromThePersonEntity(string state, string expected)
    {
        UsualWeek();
        SetState("person.vincent_maarschalkerweerd", state);

        Build(AssistantPeople.Vincent).Should().Contain(expected);
    }

    [Fact]
    public void TodayAndTomorrow_NameTheDayTheKindOfWorkAndTheHours()
    {
        UsualWeek();

        var text = Build(AssistantPeople.Vincent);

        text.Should().Contain("Vandaag (maandag) werkt Vincent op kantoor van 08:30 tot 17:00.");
        text.Should().Contain("Morgen (dinsdag) werkt Vincent thuis van 08:30 tot 17:00.");
    }

    [Fact]
    public void TheHoursOfThePerson_AreUsedWhenTheyAreSet()
    {
        UsualWeek();
        SetState("input_datetime.werk_start_vincent", "09:15:00");
        SetState("input_datetime.werk_eind_vincent", "17:45:00");

        Build(AssistantPeople.Vincent).Should().Contain("Morgen (dinsdag) werkt Vincent thuis van 09:15 tot 17:45.");
    }

    [Fact]
    public void TheHoursOfTheCalendarEvent_BeatTheHoursOfThePerson()
    {
        UsualWeek();
        SetState("input_datetime.werk_start_vincent", "09:15:00");
        SetState("input_boolean.werk_uit_agenda_vincent", "on");
        _storage.Get<WorkCalendarStore>(WorkFromCalendar.StoreKey).Returns(new WorkCalendarStore
        {
            Entries =
            [
                new WorkCalendarEntry { Person = "vincent", Date = "2026-12-01", Start = "10:00", End = "18:30" },
                new WorkCalendarEntry { Person = "carleen", Date = "2026-12-01", Start = "07:00", End = "15:00" }
            ]
        });

        Build(AssistantPeople.Vincent).Should().Contain("Morgen (dinsdag) werkt Vincent thuis van 10:00 tot 18:30.");
    }

    [Fact]
    public void AFreeDay_IsSaidAsAFreeDay()
    {
        UsualWeek();

        Build(AssistantPeople.Vincent).Should().Contain("Vandaag (maandag) is Carleen vrij.").And.Contain("Morgen (dinsdag) is Carleen vrij.");
    }

    [Fact]
    public void ADayOffOrVacation_MakesEveryDayFree_AndIsMentioned()
    {
        UsualWeek();
        SetState("input_boolean.vrij_vincent", "on");

        var text = Build(AssistantPeople.Vincent);

        text.Should().Contain("Vincent heeft nu vrij of vakantie.").And.Contain("Vandaag (maandag) is Vincent vrij.").And.Contain("Morgen (dinsdag) is Vincent vrij.");
    }

    [Fact]
    public void TheUsualWeek_ListsEveryDay()
    {
        UsualWeek();

        Build(AssistantPeople.Vincent).Should().Contain("De vaste week: ma kantoor, di thuis, wo thuis, do thuis, vr kantoor, za vrij, zo vrij.");
    }

    [Fact]
    public void BothPeopleAreDescribed_TheAskerFirst()
    {
        UsualWeek();

        var text = Build(AssistantPeople.Carleen);

        text.IndexOf("- Carleen:", StringComparison.Ordinal).Should().BeGreaterThan(0).And.BeLessThan(text.IndexOf("- Vincent:", StringComparison.Ordinal));
        text.Should().Contain("- Carleen: nu thuis.").And.Contain("- Vincent: nu bij Werk.");
    }
}
