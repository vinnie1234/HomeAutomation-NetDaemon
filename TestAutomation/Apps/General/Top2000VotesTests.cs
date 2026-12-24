using System.Text.Json;
using Automation.apps.General.Fun;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Interfaces;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class Top2000VotesTests
{
    private const string VincentWhatsapp = "111@lid";
    private const string CarleenWhatsapp = "222@lid";
    private const string VincentId = "person.vincent_maarschalkerweerd";
    private const string CarleenId = "person.carleen";

    private readonly AppTestContext _ctx = AppTestContext.New();
    private readonly IEntityManager _entityManager = Substitute.For<IEntityManager>();

    public Top2000VotesTests()
    {
        _entityManager.EntityExists(Top2000Votes.SensorId).Returns(true);
    }

    private static DateTimeOffset Dutch(int month, int day, int hour, int minute = 0, int second = 0, int year = 2026) =>
        new(year, month, day, hour, minute, second, TimeSpan.FromHours(1));

    private static AppConfig Config() => new() { Whatsapp = new WhatsAppConfig { Vincent = VincentWhatsapp, Carleen = CarleenWhatsapp } };

    private void SetState(string entityId, string state, object? attributes = null) =>
        _ctx.HaContext.GetState(entityId).Returns(new EntityState
        {
            EntityId = entityId,
            State = state,
            AttributesJson = attributes is null ? null : JsonSerializer.SerializeToElement(attributes)
        });

    /// <summary>The edition as the integration publishes it: the list of 2026 is on the radio from 25 December 00:02 until 31 December 23:51.</summary>
    private void Edition(bool withTimes = true)
    {
        string? starts = withTimes ? "2026-12-25T00:02:00+01:00" : null;
        string? ends = withTimes ? "2026-12-31T23:51:03+01:00" : null;
        SetState(Top2000Reader.EditionId, "2026", new { starts_at = starts, ends_at = ends });
    }

    /// <summary>Vincent and Carleen both voted for "I Want It All" (1:35 on the 27th), Carleen also for "Blauw" (30th), Vincent also for number 1 (the last track).</summary>
    private void Votes()
    {
        var iWantItAll = new { position = 1363, artist = "Queen", title = "I Want It All", broadcast = "2026-12-27T01:35:45+01:00" };
        SetState(Top2000Reader.VotesId, "4", new
        {
            year = 2026,
            persons = new Dictionary<string, object[]>
            {
                [VincentId] = [iWantItAll, new { position = 1, artist = "Queen", title = "Bohemian Rhapsody", broadcast = "2026-12-31T23:51:03+01:00" }],
                [CarleenId] = [iWantItAll, new { position = 348, artist = "The Scene", title = "Blauw", broadcast = "2026-12-30T14:46:58+01:00" }]
            }
        });
    }

    private void NothingPlays() => SetState(Top2000Reader.PlayerId, "idle");

    private void Playing(int position, params string[] votedBy) =>
        SetState(Top2000Reader.PlayerId, "playing", new { top2000_position = position, media_artist = "Queen", media_title = "I Want It All", voted_by = votedBy });

    private Top2000Votes Start(DateTimeOffset at, bool withTimes = true)
    {
        _ctx.SetCurrentTime(at.UtcDateTime);
        Edition(withTimes);
        Votes();
        NothingPlays();
        return _ctx.InitApp<Top2000Votes>(Options.Create(Config()), _entityManager);
    }

    /// <summary>Tells the app that this entity changed, with the state that was set for it (the helper of the context would replace it by one without attributes).</summary>
    private void Changed(string entityId) =>
        _ctx.HaContextMock.StateChangeSubject.OnNext(new StateChange(
            new Entity(_ctx.HaContext, entityId), new EntityState { EntityId = entityId, State = "before" }, _ctx.HaContext.GetState(entityId)));

    private void At(DateTimeOffset moment) => _ctx.AdvanceTimeTo(moment.UtcTicks);

    private List<object?[]> Published() =>
        [.. _entityManager.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(IEntityManager.SetState)).Select(c => c.GetArguments())];

    private string PublishedState() => (string)Published().Last()[1]!;

    private JsonElement PublishedAttributes() => JsonSerializer.SerializeToElement(Published().Last()[2]);

    private List<(string To, string Text)> Messages() =>
    [
        .. _ctx.HaContext.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == "CallService" && (string)c.GetArguments()[0]! == "whatsapp")
            .Select(c => JsonSerializer.SerializeToElement(c.GetArguments()[3]))
            .Select(d => (d.GetProperty("to").GetString()!, d.GetProperty("message").GetProperty("Text").GetString()!))
    ];

    // ---- from when until when the Top 2000 is shown

    [Fact]
    public void WithoutASensorYet_TheAppCreatesIt()
    {
        _entityManager.EntityExists(Top2000Votes.SensorId).Returns(false);

        Start(Dutch(12, 26, 12));

        _entityManager.Received(1).CreateAsync(Top2000Votes.SensorId, Arg.Any<EntityCreationOptions>());
        PublishedState().Should().Be("aan");
    }

    [Theory]
    [InlineData(12, 14, 12, 0, "uit")]
    [InlineData(12, 24, 22, 1, "uit")]
    [InlineData(12, 24, 22, 2, "aan")]
    [InlineData(12, 26, 12, 0, "aan")]
    [InlineData(12, 31, 22, 0, "aan")]
    public void TheTop2000_IsShownFromTwoHoursBeforeTheFirstTrack(int month, int day, int hour, int minute, string state)
    {
        Start(Dutch(month, day, hour, minute));

        PublishedState().Should().Be(state);
    }

    [Fact]
    public void ADayAfterTheLastTrack_TheTop2000IsStillShown_ButTheDayAfterThatItIsOff()
    {
        Start(Dutch(1, 1, 12, year: 2027));
        PublishedState().Should().Be("aan");

        At(Dutch(1, 2, 0, 1, year: 2027));

        PublishedState().Should().Be("uit");
    }

    [Fact]
    public void TheDashboard_GoesFromOffToOn_TwoHoursBeforeTheFirstTrack()
    {
        Start(Dutch(12, 24, 22, 1));
        PublishedState().Should().Be("uit");

        At(Dutch(12, 24, 22, 2));

        PublishedState().Should().Be("aan");
    }

    [Fact]
    public void BeforeTheListHasTimes_NothingIsShown_EvenWhenSomeoneVotedForATrackThisHour()
    {
        Start(Dutch(12, 27, 1, 36), withTimes: false);

        PublishedState().Should().Be("uit");
        PublishedAttributes().GetProperty("venster_van").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void TheSensor_TellsTheWindowAndTheTimesOfTheList()
    {
        Start(Dutch(12, 26, 12));

        PublishedAttributes().GetProperty("venster_van").GetString().Should().Be("2026-12-24T22:02:00+01:00");
        PublishedAttributes().GetProperty("venster_tot").GetString().Should().Be("2027-01-01");
        PublishedAttributes().GetProperty("start").GetString().Should().Be("2026-12-25T00:02:00+01:00");
        PublishedAttributes().GetProperty("eind").GetString().Should().Be("2026-12-31T23:51:03+01:00");
    }

    // ---- the alert on Home

    [Fact]
    public void WhenATrackOfOursIsOnThisHour_HomeGetsAnAlert_UntilTheTrackIsOver()
    {
        Start(Dutch(12, 27, 0, 59));
        PublishedState().Should().Be("aan");

        At(Dutch(12, 27, 1, 0, 30));
        PublishedState().Should().Be("melding");
        PublishedAttributes().GetProperty("melding_titel").GetString().Should().Be("Dit uur in de Top 2000: Queen – I Want It All");
        PublishedAttributes().GetProperty("melding_label").GetString().Should().Be("#1363 · om 01:35 · stem van Carleen en Vincent");

        At(Dutch(12, 27, 1, 42));
        PublishedState().Should().Be("aan");
        PublishedAttributes().GetProperty("melding_titel").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void WhenATrackOfOursPlaysNow_HomeGetsAnAlert_AsSoonAsItStartsPlaying()
    {
        Start(Dutch(12, 28, 12));
        PublishedState().Should().Be("aan");

        Playing(1363, CarleenId);
        Changed(Top2000Reader.PlayerId);

        PublishedState().Should().Be("melding");
        PublishedAttributes().GetProperty("melding_titel").GetString().Should().Be("Nu in de Top 2000: Queen – I Want It All");
        PublishedAttributes().GetProperty("melding_label").GetString().Should().Be("#1363 · stem van Carleen");
    }

    [Fact]
    public void ATrackNobodyVotedFor_IsNoAlert()
    {
        Start(Dutch(12, 28, 12));

        Playing(5);
        Changed(Top2000Reader.PlayerId);

        PublishedState().Should().Be("aan");
    }

    [Fact]
    public void WhenTheVotesChange_TheSensorFollowsAtOnce()
    {
        Start(Dutch(12, 27, 1, 36));
        PublishedState().Should().Be("melding");

        SetState(Top2000Reader.VotesId, "0", new { year = 2026, persons = new { } });
        Changed(Top2000Reader.VotesId);

        PublishedState().Should().Be("aan");
    }

    [Fact]
    public void WhenNothingChanges_TheSensorIsNotPublishedAgain()
    {
        Start(Dutch(12, 26, 12));
        var published = Published().Count;

        At(Dutch(12, 26, 12, 30));

        Published().Should().HaveCount(published);
    }

    // ---- the WhatsApp message at midnight

    [Fact]
    public void AtMidnight_BothOfUsGetTheTracksOfThatDay()
    {
        Start(Dutch(12, 26, 23));

        At(Dutch(12, 27, 0, 0, 1));

        Messages().Should().BeEquivalentTo(
        [
            (VincentWhatsapp,
                "🎵 Top 2000 vandaag\n\nJouw nummers:\n• 01:35 Queen – I Want It All (#1363)\n\nNummers van Carleen:\n• 01:35 Queen – I Want It All (#1363)"),
            (CarleenWhatsapp,
                "🎵 Top 2000 vandaag\n\nJouw nummers:\n• 01:35 Queen – I Want It All (#1363)\n\nNummers van Vincent:\n• 01:35 Queen – I Want It All (#1363)")
        ]);
    }

    [Fact]
    public void ADayWithOnlyTheTracksOfOne_GivesBothAMessage_WithTheTracksOfThatOne()
    {
        Start(Dutch(12, 29, 23));

        At(Dutch(12, 30, 0, 0, 1));

        Messages().Should().BeEquivalentTo(
        [
            (VincentWhatsapp, "🎵 Top 2000 vandaag\n\nNummers van Carleen:\n• 14:46 The Scene – Blauw (#348)"),
            (CarleenWhatsapp, "🎵 Top 2000 vandaag\n\nJouw nummers:\n• 14:46 The Scene – Blauw (#348)")
        ]);
    }

    [Fact]
    public void ADayWithoutTracksOfOurs_GivesNoMessage()
    {
        Start(Dutch(12, 27, 23));

        At(Dutch(12, 28, 0, 0, 1));

        Messages().Should().BeEmpty();
    }

    [Fact]
    public void TheDayBeforeTheFirstTrack_GivesNoMessage_BecauseThereIsNothingYet()
    {
        Start(Dutch(12, 23, 23));

        At(Dutch(12, 24, 0, 0, 1));

        Messages().Should().BeEmpty();
    }

    [Fact]
    public void BeforeTheWindow_NoMessageIsSent_EvenWhenTheListHasTracksThatDay()
    {
        Start(Dutch(12, 12, 23));
        SetState(Top2000Reader.VotesId, "1", new
        {
            year = 2026,
            persons = new Dictionary<string, object[]> { [CarleenId] = [new { position = 348, artist = "The Scene", title = "Blauw", broadcast = "2026-12-13T14:46:58+01:00" }] }
        });

        At(Dutch(12, 13, 0, 0, 1));

        Messages().Should().BeEmpty();
    }

    [Fact]
    public void WithoutTheTimesOfTheList_NoMessageIsSent()
    {
        Start(Dutch(12, 26, 23), withTimes: false);

        At(Dutch(12, 27, 0, 0, 1));

        Messages().Should().BeEmpty();
    }

    [Fact]
    public void ATimerThatFiresAMomentEarly_StillSendsTheTracksOfTheDayThatStarts()
    {
        _ctx.SetCurrentTime(Dutch(12, 26, 23).UtcDateTime);
        Edition();
        Votes();
        NothingPlays();
        _ = new Top2000Votes(_ctx.HaContext, Substitute.For<ILogger<Top2000Votes>>(), _ctx.Notify,
            new EarlyClockScheduler(_ctx.Scheduler, TimeSpan.FromMilliseconds(5)), Options.Create(Config()), _entityManager);

        At(Dutch(12, 27, 0, 0, 0));

        Messages().Should().HaveCount(2, "the clock the app sees is still 26 December 23:59:59.995");
        Messages().Should().OnlyContain(message => message.Text.Contains("01:35 Queen – I Want It All"));
    }

    [Fact]
    public void WithoutAWhatsAppIdOfOne_TheOtherStillGetsTheMessage()
    {
        _ctx.SetCurrentTime(Dutch(12, 26, 23).UtcDateTime);
        Edition();
        Votes();
        NothingPlays();
        _ctx.InitApp<Top2000Votes>(Options.Create(new AppConfig { Whatsapp = new WhatsAppConfig { Vincent = VincentWhatsapp } }), _entityManager);

        At(Dutch(12, 27, 0, 0, 1));

        Messages().Should().ContainSingle().Which.To.Should().Be(VincentWhatsapp);
    }
}
