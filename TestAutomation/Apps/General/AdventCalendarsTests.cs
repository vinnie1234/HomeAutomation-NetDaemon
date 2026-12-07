using System.Text.Json;
using Automation.apps.General.Fun;
using Automation.Configuration;
using Automation.Interfaces;
using Automation.Models.Advent;
using Automation.Repository;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class AdventCalendarsTests : IDisposable
{
    private const string StorageKey = "AdventCalendars";

    private readonly AppTestContext _ctx = AppTestContext.New();
    private readonly IEntityManager _entityManager = Substitute.For<IEntityManager>();
    private readonly string _storagePath = Path.Combine(Path.GetTempPath(), $"AdventCalendarsTests_{Guid.NewGuid():N}");
    private readonly IDataRepository _storage;

    public AdventCalendarsTests()
    {
        Directory.CreateDirectory(_storagePath);
        _storage = new DataRepository(_storagePath, Substitute.For<ILogger>());
        _entityManager.EntityExists(AdventCalendars.SensorId).Returns(true);
    }

    public void Dispose() => Directory.Delete(_storagePath, recursive: true);

    private static DateTimeOffset Dutch(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.FromHours(1));

    /// <summary>Starts the app on a December day at the given Dutch time (winter: UTC+1).</summary>
    private void StartAt(int day, int hour, int minute = 0, int month = 12)
    {
        _ctx.SetCurrentTime(Dutch(month, day, hour, minute).UtcDateTime);
        _ctx.InitApp<AdventCalendars>(Options.Create(new AppConfig()), _storage, _entityManager);
    }

    private void At(int day, int hour, int minute = 0, int month = 12) => _ctx.AdvanceTimeTo(Dutch(month, day, hour, minute).UtcTicks);

    private void SetState(string entityId, string state) =>
        _ctx.HaContext.GetState(entityId).Returns(new EntityState { EntityId = entityId, State = state });

    private void Add(string url, string name = "")
    {
        SetState(AdventCalendars.UrlHelper, url);
        SetState(AdventCalendars.NameHelper, name);
        _ctx.ChangeStateFor(AdventCalendars.AddButton).FromState("2026-12-01T00:00:00+00:00").ToState(Guid.NewGuid().ToString());
    }

    private void Command(string verb, string id) =>
        _ctx.ChangeStateFor(AdventCalendars.CommandHelper).FromState("").ToState($"{verb}|{id}|{Guid.NewGuid():N}");

    private List<AdventCalendar> Saved() => _storage.Get<List<AdventCalendar>>(StorageKey) ?? [];

    private string PublishedState() =>
        (string)_entityManager.ReceivedCalls().Last(c => c.GetMethodInfo().Name == nameof(IEntityManager.SetState)).GetArguments()[1]!;

    private JsonElement Published() =>
        JsonSerializer.SerializeToElement(_entityManager.ReceivedCalls().Last(c => c.GetMethodInfo().Name == nameof(IEntityManager.SetState)).GetArguments()[2]);

    private bool Cleared(string helper) =>
        _ctx.HaContext.ReceivedCalls().Any(c => c.GetMethodInfo().Name == "CallService" && (string)c.GetArguments()[1]! == "set_value"
                                                && ((ServiceTarget)c.GetArguments()[2]!).EntityIds!.Single() == helper
                                                && JsonSerializer.SerializeToElement(c.GetArguments()[3]).GetProperty("value").GetString() == "");

    private string AddedId(string name) => Saved().Single(c => c.Name == name).Id;

    [Fact]
    public void WithoutASensorYet_TheAppCreatesIt()
    {
        _entityManager.EntityExists(AdventCalendars.SensorId).Returns(false);

        StartAt(1, 12);

        _entityManager.Received(1).CreateAsync(AdventCalendars.SensorId, Arg.Any<EntityCreationOptions>());
        PublishedState().Should().Be("leeg");
    }

    [Fact]
    public void AddingACalendar_SavesItWithTheNameOfTheSite_AndEmptiesTheForm()
    {
        StartAt(1, 12);

        Add("lego.com/nl-nl/advent");

        var calendar = Saved().Should().ContainSingle().Subject;
        calendar.Name.Should().Be("Lego");
        calendar.Url.Should().Be("https://lego.com/nl-nl/advent");
        calendar.OpenedOn.Should().BeNull();
        Cleared(AdventCalendars.UrlHelper).Should().BeTrue();
        Cleared(AdventCalendars.NameHelper).Should().BeTrue();
        PublishedState().Should().Be("open");
        Published().GetProperty("totaal").GetInt32().Should().Be(1);
        Published().GetProperty("kalenders").EnumerateArray().Single().GetProperty("naam").GetString().Should().Be("Lego");
        Published().GetProperty("fout").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void AddingACalendarWithAName_UsesThatName()
    {
        StartAt(1, 12);

        Add("https://www.kpn.com/advent", "KPN Attentkalender");

        Saved().Should().ContainSingle().Which.Name.Should().Be("KPN Attentkalender");
    }

    [Theory]
    [InlineData("geen link")]
    [InlineData("javascript:alert(1)")]
    public void ThingsThatAreNotALink_AreNotAdded_AndTheReasonIsPublished(string typed)
    {
        StartAt(1, 12);

        Add(typed);

        Saved().Should().BeEmpty();
        Published().GetProperty("fout").GetProperty("tekst").GetString().Should().Contain("geen geldige link");
        Cleared(AdventCalendars.UrlHelper).Should().BeTrue();
    }

    [Fact]
    public void ABadLinkWithAName_IsNotAddedWithoutALink_SoAMistakeIsNotHidden()
    {
        StartAt(1, 12);

        Add("lego advent", "Lego");

        Saved().Should().BeEmpty();
        Published().GetProperty("fout").GetProperty("tekst").GetString().Should().Contain("geen geldige link");
    }

    [Fact]
    public void ACalendarWithoutALink_IsAddedByItsName()
    {
        StartAt(1, 12);

        Add("", "Papieren kalender van oma");

        var calendar = Saved().Should().ContainSingle().Subject;
        calendar.Name.Should().Be("Papieren kalender van oma");
        calendar.Url.Should().BeNull();
        PublishedState().Should().Be("open");
        Published().GetProperty("kalenders").EnumerateArray().Single().GetProperty("link").ValueKind.Should().Be(JsonValueKind.Null);
        Published().GetProperty("fout").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void WithoutALinkAndWithoutAName_NothingIsAdded_AndTheReasonIsPublished()
    {
        StartAt(1, 12);

        Add("", "");

        Saved().Should().BeEmpty();
        Published().GetProperty("fout").GetProperty("tekst").GetString().Should().Contain("naam");
    }

    [Fact]
    public void TheSameCalendarWithoutALinkTwice_IsAddedOnce_ButOneWithALinkAndTheSameNameIsAnotherCalendar()
    {
        StartAt(1, 12);
        Add("", "Oma");

        Add("", "oma");
        Saved().Should().ContainSingle();
        Published().GetProperty("fout").GetProperty("tekst").GetString().Should().Contain("staat er al in");

        Add("https://oma.nl/advent", "Oma");
        Saved().Should().HaveCount(2);
    }

    [Fact]
    public void ACalendarWithoutALink_CanBeTickedOffLikeTheOthers()
    {
        StartAt(3, 12);
        Add("", "Oma");

        Command(AdventCalendars.TickCommand, AddedId("Oma"));

        PublishedState().Should().Be("klaar");
    }

    [Fact]
    public void TheSameCalendarTwice_IsAddedOnce_AndTheReasonIsPublished()
    {
        StartAt(1, 12);
        Add("https://lego.com/advent");

        Add("https://LEGO.com/advent/");

        Saved().Should().ContainSingle();
        Published().GetProperty("fout").GetProperty("tekst").GetString().Should().Contain("staat er al in");
    }

    [Fact]
    public void AfterAMistake_TheNextSuccessfulChange_TakesTheMessageAway()
    {
        StartAt(1, 12);
        Add("geen link");

        Add("https://lego.com/advent");

        Published().GetProperty("fout").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void Ticking_RecordsTodayOnTheCalendar_AndTheListIsDone()
    {
        StartAt(3, 12);
        Add("https://lego.com/advent", "Lego");
        Add("https://kpn.com/advent", "KPN");
        PublishedState().Should().Be("open");

        Command(AdventCalendars.TickCommand, AddedId("Lego"));
        Command(AdventCalendars.TickCommand, AddedId("KPN"));

        Saved().Should().OnlyContain(c => c.OpenedOn == new DateOnly(2026, 12, 3));
        PublishedState().Should().Be("klaar");
        Published().GetProperty("geopend").GetInt32().Should().Be(2);
        Published().GetProperty("open").GetInt32().Should().Be(0);
        Cleared(AdventCalendars.CommandHelper).Should().BeTrue();
    }

    [Fact]
    public void Unticking_PutsTheCalendarBackToBeOpened()
    {
        StartAt(3, 12);
        Add("https://lego.com/advent", "Lego");
        Command(AdventCalendars.TickCommand, AddedId("Lego"));

        Command(AdventCalendars.UntickCommand, AddedId("Lego"));

        Saved().Single().OpenedOn.Should().BeNull();
        PublishedState().Should().Be("open");
    }

    [Fact]
    public void Removing_TakesTheCalendarOffTheList()
    {
        StartAt(3, 12);
        Add("https://lego.com/advent", "Lego");
        Add("https://kpn.com/advent", "KPN");

        Command(AdventCalendars.RemoveCommand, AddedId("Lego"));

        Saved().Should().ContainSingle().Which.Name.Should().Be("KPN");
        Published().GetProperty("totaal").GetInt32().Should().Be(1);
    }

    [Theory]
    [InlineData("afvinken|bestaatniet|1")]
    [InlineData("opblazen|{id}|1")]
    [InlineData("kaputt")]
    public void ACommandThatMakesNoSense_ChangesNothing_AndIsCleared(string command)
    {
        StartAt(3, 12);
        Add("https://lego.com/advent", "Lego");
        var before = Saved();

        _ctx.ChangeStateFor(AdventCalendars.CommandHelper).FromState("").ToState(command.Replace("{id}", AddedId("Lego")));

        Saved().Should().BeEquivalentTo(before);
        Cleared(AdventCalendars.CommandHelper).Should().BeTrue();
    }

    [Fact]
    public void ClearingTheCommandHelper_IsNotACommand()
    {
        StartAt(3, 12);
        Add("https://lego.com/advent", "Lego");

        _ctx.ChangeStateFor(AdventCalendars.CommandHelper).FromState("afvinken|x|1").ToState("");

        Saved().Single().OpenedOn.Should().BeNull();
    }

    [Fact]
    public void ANewDay_StartsWithEveryCalendarToBeOpened_WithoutAnythingBeingReset()
    {
        StartAt(3, 22);
        Add("https://lego.com/advent", "Lego");
        Command(AdventCalendars.TickCommand, AddedId("Lego"));
        PublishedState().Should().Be("klaar");

        At(4, 0, 1);

        PublishedState().Should().Be("open");
        Published().GetProperty("geopend").GetInt32().Should().Be(0);
        Published().GetProperty("dag").GetInt32().Should().Be(4);
    }

    [Fact]
    public void FromNineInTheEvening_AnUnopenedCalendarIsAnAlert_UntilItIsTickedOrItIsMidnight()
    {
        StartAt(3, 12);
        Add("https://lego.com/advent", "Lego");
        PublishedState().Should().Be("open");

        At(3, 21, 1);
        PublishedState().Should().Be("melding");

        At(3, 23, 59);
        PublishedState().Should().Be("melding");

        At(4, 0, 1);
        PublishedState().Should().Be("open", "at midnight it is a new day and the alert is over");
    }

    [Fact]
    public void TickingInTheEvening_TakesTheAlertAway()
    {
        StartAt(3, 21, 30);
        Add("https://lego.com/advent", "Lego");
        PublishedState().Should().Be("melding");

        Command(AdventCalendars.TickCommand, AddedId("Lego"));

        PublishedState().Should().Be("klaar");
    }

    [Fact]
    public void InNovember_TheListIsOff_SoTheDashboardDoesNotShowIt()
    {
        StartAt(20, 22, month: 11);

        PublishedState().Should().Be("uit");
    }

    [Fact]
    public void AfterChristmas_TheListStaysUntilNewYear_WithNothingToOpen()
    {
        StartAt(27, 22);

        Add("https://lego.com/advent", "Lego");

        PublishedState().Should().Be("voorbij");
        Published().GetProperty("dag").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void OnNewYearsDay_TheListIsOff()
    {
        _ctx.SetCurrentTime(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.FromHours(1)).UtcDateTime);
        _ctx.InitApp<AdventCalendars>(Options.Create(new AppConfig()), _storage, _entityManager);

        PublishedState().Should().Be("uit");
    }

    [Fact]
    public void AfterARestart_TheListIsStillThere()
    {
        StartAt(3, 12);
        Add("https://lego.com/advent", "Lego");
        Command(AdventCalendars.TickCommand, AddedId("Lego"));

        var restarted = AppTestContext.New();
        restarted.SetCurrentTime(Dutch(12, 3, 18).UtcDateTime);
        restarted.InitApp<AdventCalendars>(Options.Create(new AppConfig()), _storage, _entityManager);

        PublishedState().Should().Be("klaar");
        Published().GetProperty("kalenders").EnumerateArray().Single().GetProperty("geopend").GetBoolean().Should().BeTrue();
    }
}
