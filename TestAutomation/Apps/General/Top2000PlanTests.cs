using System.Text.Json;
using Automation.Helpers;
using Automation.Models.Persons;
using Automation.Models.Top2000;
using FluentAssertions;
using NetDaemon.HassModel.Entities;
using Xunit;

namespace TestAutomation.Apps.General;

public class Top2000PlanTests
{
    private static readonly AssistantPerson Vincent = AssistantPeople.Vincent;
    private static readonly AssistantPerson Carleen = AssistantPeople.Carleen;

    /// <summary>A moment on the Dutch clock in the Top 2000 week of 2026 (winter time: UTC+1).</summary>
    private static DateTimeOffset At(int day, int hour, int minute = 0, int second = 0) =>
        new(2026, 12, day, hour, minute, second, TimeSpan.FromHours(1));

    private static Top2000Vote Vote(AssistantPerson person, int position, DateTimeOffset? at, string artist = "Queen", string title = "I Want It All") =>
        new(person, position, artist, title, at);

    // ---- the days the Top 2000 is shown

    [Fact]
    public void TheWindow_StartsOnTheMondayOfTheWeekBeforeTheFirstTrack_AndEndsADayAfterTheLastOne()
    {
        // The first track is on Friday 25 December, in the week of Monday 21 December: the week before starts on Monday 14 December
        var window = Top2000Plan.WindowOf(At(25, 0, 2), At(31, 23, 51));

        window.Should().Be(new Top2000Window(new DateOnly(2026, 12, 14), new DateOnly(2027, 1, 1)));
    }

    [Theory]
    [InlineData(2022, 12, 12)] // the first track is on a Sunday
    [InlineData(2026, 12, 14)] // Friday
    [InlineData(2027, 12, 13)] // Saturday
    [InlineData(2028, 12, 18)] // Monday
    [InlineData(2029, 12, 17)] // Tuesday
    public void TheWindow_StartsOnAMonday_AWeekBeforeTheWeekOfTheFirstTrack(int year, int month, int day)
    {
        var window = Top2000Plan.WindowOf(new DateTimeOffset(year, 12, 25, 0, 2, 0, TimeSpan.FromHours(1)), new DateTimeOffset(year, 12, 31, 23, 51, 0, TimeSpan.FromHours(1)));

        window!.Value.From.Should().Be(new DateOnly(year, month, day));
        window.Value.From.DayOfWeek.Should().Be(DayOfWeek.Monday);
    }

    [Fact]
    public void TheWindow_ReadsTheDaysOnTheDutchClock_NotInUtc()
    {
        // Monday 25 December 2028 00:02 Dutch time is still Sunday the 24th in UTC, and then the week would be the one before
        var window = Top2000Plan.WindowOf(new DateTimeOffset(2028, 12, 24, 23, 2, 0, TimeSpan.Zero), new DateTimeOffset(2028, 12, 31, 23, 51, 0, TimeSpan.FromHours(1)));

        window!.Value.From.Should().Be(new DateOnly(2028, 12, 18));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void WithoutTheTimesOfTheList_ThereIsNoWindow(bool hasStart, bool hasEnd) =>
        Top2000Plan.WindowOf(hasStart ? At(25, 0, 2) : null, hasEnd ? At(31, 23, 51) : null).Should().BeNull();

    [Theory]
    [InlineData(13, false)]
    [InlineData(14, true)]
    [InlineData(24, true)]
    [InlineData(25, true)]
    [InlineData(28, true)]
    [InlineData(31, true)]
    public void TheTop2000_IsShownFromTheMondayOfTheWeekBefore_UntilTheDayAfterTheLastTrack(int day, bool shown)
    {
        var window = Top2000Plan.WindowOf(At(25, 0, 2), At(31, 23, 51));

        Top2000Plan.StatusOf(window, new DateOnly(2026, 12, day), isAlert: false).Should().Be(shown ? Top2000Status.On : Top2000Status.Off);
    }

    [Theory]
    [InlineData(2027, 1, 1, true)]
    [InlineData(2027, 1, 2, false)]
    public void TheTop2000_StaysADayAfterTheLastTrack_AndThenGoes(int year, int month, int day, bool shown)
    {
        var window = Top2000Plan.WindowOf(At(25, 0, 2), At(31, 23, 51));

        Top2000Plan.StatusOf(window, new DateOnly(year, month, day), isAlert: false).Should().Be(shown ? Top2000Status.On : Top2000Status.Off);
    }

    // ---- when the Top 2000 is on the radio (NPO Radio 2 plays it instead of the playlists)

    [Theory]
    [InlineData(24, 23, 59, false)]
    [InlineData(25, 0, 1, false)]
    [InlineData(25, 0, 2, true)]
    [InlineData(28, 12, 0, true)]
    [InlineData(31, 23, 56, true)]
    [InlineData(31, 23, 58, false)]
    public void TheTop2000IsOnTheRadio_FromTheFirstTrack_UntilTheLastTrackIsOver(int day, int hour, int minute, bool onAir) =>
        Top2000Plan.IsOnAir(At(25, 0, 2), At(31, 23, 51, 3), At(day, hour, minute)).Should().Be(onAir);

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void WithoutTheTimesOfTheList_TheTop2000IsNotOnTheRadio(bool hasStart, bool hasEnd) =>
        Top2000Plan.IsOnAir(hasStart ? At(25, 0, 2) : null, hasEnd ? At(31, 23, 51) : null, At(27, 12, 0)).Should().BeFalse();

    [Fact]
    public void WithoutAWindow_NothingIsShown_EvenWithAnAlert() =>
        Top2000Plan.StatusOf(null, new DateOnly(2026, 12, 27), isAlert: true).Should().Be(Top2000Status.Off);

    [Fact]
    public void AnAlert_InsideTheWindow_IsAnAlert() =>
        Top2000Plan.StatusOf(Top2000Plan.WindowOf(At(25, 0, 2), At(31, 23, 51)), new DateOnly(2026, 12, 27), isAlert: true).Should().Be(Top2000Status.Alert);

    [Theory]
    [InlineData(Top2000Status.Off, "uit")]
    [InlineData(Top2000Status.On, "aan")]
    [InlineData(Top2000Status.Alert, "melding")]
    public void TheSensorState_IsInDutch(Top2000Status status, string state) => Top2000Plan.StateOf(status).Should().Be(state);

    // ---- which tracks are this hour, and which are this day

    [Fact]
    public void ThisHour_HasTheTracksOfTheCurrentHourOfTheDutchClock_InOrderOfBroadcast()
    {
        var late = Vote(Carleen, 20, At(27, 1, 50));
        var early = Vote(Vincent, 10, At(27, 1, 5));
        var otherHour = Vote(Vincent, 30, At(27, 2, 0));
        var before = Vote(Vincent, 40, At(27, 0, 59, 59));

        Top2000Plan.OnThisHour([late, early, otherHour, before], At(27, 1, 0)).Should().Equal(early, late);
    }

    [Fact]
    public void AfterTheTrackIsOver_ItIsNoLongerThisHour_EvenWhenTheHourIsNot()
    {
        var track = Vote(Vincent, 10, At(27, 1, 5));

        Top2000Plan.OnThisHour([track], At(27, 1, 10)).Should().ContainSingle().Which.Should().Be(track, "a song lasts a few minutes");
        Top2000Plan.OnThisHour([track], At(27, 1, 12)).Should().BeEmpty();
    }

    [Fact]
    public void ATrackWithoutATime_IsNeverThisHour_AndNeverOfADay()
    {
        var track = Vote(Vincent, 10, null);

        Top2000Plan.OnThisHour([track], At(27, 1, 5)).Should().BeEmpty();
        Top2000Plan.OnDay([track], new DateOnly(2026, 12, 27)).Should().BeEmpty();
    }

    [Fact]
    public void ADay_IsADayOnTheDutchClock()
    {
        var justAfterMidnight = Vote(Vincent, 10, At(27, 0, 0, 30));
        var justBeforeMidnight = Vote(Vincent, 20, At(26, 23, 59, 30));

        Top2000Plan.OnDay([justAfterMidnight, justBeforeMidnight], new DateOnly(2026, 12, 27)).Should().Equal(justAfterMidnight);
    }

    // ---- the alert

    [Fact]
    public void ATrackThatPlaysAndWasVotedFor_IsTheAlert_BeforeTheOnesOfThisHour()
    {
        var playing = new Top2000Playing(1363, "Queen", "I Want It All", [Carleen, Vincent]);
        var later = Vote(Vincent, 1, At(27, 1, 50), "Queen", "Bohemian Rhapsody");

        var alert = Top2000Plan.AlertOf(playing, [later]);

        alert.Should().Be(new Top2000Alert("Nu in de Top 2000: Queen – I Want It All", "#1363 · stem van Carleen en Vincent"));
    }

    [Fact]
    public void ATrackThatPlaysWithoutVotes_IsNotAnAlert() =>
        Top2000Plan.AlertOf(new Top2000Playing(5, "Someone", "Something", []), []).Should().BeNull();

    [Fact]
    public void OneTrackThisHour_SaysWhenItComes_AndWhoVotedForIt()
    {
        var alert = Top2000Plan.AlertOf(null, [Vote(Vincent, 1363, At(27, 1, 35, 45))]);

        alert.Should().Be(new Top2000Alert("Dit uur in de Top 2000: Queen – I Want It All", "#1363 · om 01:35 · stem van Vincent"));
    }

    [Fact]
    public void ATrackBothOfUsVotedFor_IsOneTrack_WithBothNames()
    {
        var alert = Top2000Plan.AlertOf(null, [Vote(Vincent, 1363, At(27, 1, 35)), Vote(Carleen, 1363, At(27, 1, 35))]);

        alert!.Label.Should().Be("#1363 · om 01:35 · stem van Carleen en Vincent");
    }

    [Fact]
    public void SeveralTracksThisHour_AreCountedInTheTitle_AndListedInTheLabel()
    {
        var alert = Top2000Plan.AlertOf(null,
        [
            Vote(Vincent, 1363, At(27, 1, 35)),
            Vote(Carleen, 348, At(27, 1, 50), "The Scene", "Blauw")
        ]);

        alert.Should().Be(new Top2000Alert("Dit uur in de Top 2000: 2 van onze nummers",
            "01:35 Queen – I Want It All (Vincent) · 01:50 The Scene – Blauw (Carleen)"));
    }

    [Fact]
    public void WithNothingToTell_ThereIsNoAlert() => Top2000Plan.AlertOf(null, []).Should().BeNull();

    // ---- the message of the day

    private static readonly DateOnly Day = new(2026, 12, 27);

    [Fact]
    public void TheMessage_HasTheOwnTracksFirst_ThenThoseOfTheOther()
    {
        List<Top2000Vote> votes =
        [
            Vote(Carleen, 348, At(27, 14, 46), "The Scene", "Blauw"),
            Vote(Vincent, 1363, At(27, 1, 35)),
            Vote(Carleen, 1363, At(27, 1, 35))
        ];

        Top2000Plan.DailyMessage(Vincent, votes, Day).Should().Be(
            "🎵 Top 2000 vandaag\n\n" +
            "Jouw nummers:\n• 01:35 Queen – I Want It All (#1363)\n\n" +
            "Nummers van Carleen:\n• 01:35 Queen – I Want It All (#1363)\n• 14:46 The Scene – Blauw (#348)");
        Top2000Plan.DailyMessage(Carleen, votes, Day).Should().Be(
            "🎵 Top 2000 vandaag\n\n" +
            "Jouw nummers:\n• 01:35 Queen – I Want It All (#1363)\n• 14:46 The Scene – Blauw (#348)\n\n" +
            "Nummers van Vincent:\n• 01:35 Queen – I Want It All (#1363)");
    }

    [Fact]
    public void WhenOnlyTheOtherHasTracksThatDay_TheMessageHasOnlyTheirs()
    {
        List<Top2000Vote> votes = [Vote(Carleen, 348, At(27, 14, 46), "The Scene", "Blauw")];

        Top2000Plan.DailyMessage(Vincent, votes, Day).Should().Be("🎵 Top 2000 vandaag\n\nNummers van Carleen:\n• 14:46 The Scene – Blauw (#348)");
    }

    [Fact]
    public void WithoutTracksThatDay_ThereIsNoMessage()
    {
        List<Top2000Vote> votes = [Vote(Vincent, 1363, At(28, 1, 35)), Vote(Carleen, 348, null)];

        Top2000Plan.DailyMessage(Vincent, votes, Day).Should().BeNull();
        Top2000Plan.DailyMessage(Carleen, votes, Day).Should().BeNull();
    }

    // ---- reading what the integration publishes

    private static EntityState State(string state, object? attributes = null) => new()
    {
        EntityId = "x.y",
        State = state,
        AttributesJson = attributes is null ? null : JsonSerializer.SerializeToElement(attributes)
    };

    [Fact]
    public void TheSpan_IsReadFromTheEdition()
    {
        var (first, last) = Top2000Reader.ReadSpan(State("2026", new { starts_at = "2026-12-25T00:02:00+01:00", ends_at = "2026-12-31T23:51:03+01:00" }));

        first.Should().Be(At(25, 0, 2));
        last.Should().Be(At(31, 23, 51, 3));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("nonsense")]
    public void AnEditionWithoutTimes_HasNoSpan(string? value)
    {
        Top2000Reader.ReadSpan(State("2026", new { starts_at = value, ends_at = value })).Should().Be(((DateTimeOffset?)null, (DateTimeOffset?)null));
        Top2000Reader.ReadSpan(null).Should().Be(((DateTimeOffset?)null, (DateTimeOffset?)null));
    }

    [Fact]
    public void TheVotes_AreReadPerPerson_AndOnlyOfVincentAndCarleen()
    {
        var votes = Top2000Reader.ReadVotes(State("3", new
        {
            year = 2026,
            persons = new Dictionary<string, object[]>
            {
                ["person.vincent_maarschalkerweerd"] = [new { position = 1363, artist = "Queen", title = "I Want It All", broadcast = "2026-12-27T01:35:45+01:00" }],
                ["person.carleen"] = [new { position = 348, artist = "The Scene", title = "Blauw", broadcast = (string?)null }],
                ["person.someone_else"] = [new { position = 1, artist = "Queen", title = "Bohemian Rhapsody", broadcast = "2026-12-31T23:51:03+01:00" }]
            }
        }));

        votes.Should().Equal(
            new Top2000Vote(Vincent, 1363, "Queen", "I Want It All", At(27, 1, 35, 45)),
            new Top2000Vote(Carleen, 348, "The Scene", "Blauw", null));
    }

    [Fact]
    public void WithoutVotesOrASensor_ThereAreNoVotes()
    {
        Top2000Reader.ReadVotes(null).Should().BeEmpty();
        Top2000Reader.ReadVotes(State("unavailable")).Should().BeEmpty();
        Top2000Reader.ReadVotes(State("0", new { year = 2026, persons = new { } })).Should().BeEmpty();
    }

    [Fact]
    public void ThePlayingTrack_IsReadWithWhoVotedForIt()
    {
        var playing = Top2000Reader.ReadPlaying(State("playing", new
        {
            top2000_position = 1363,
            media_artist = "Queen",
            media_title = "I Want It All",
            voted_by = new[] { "person.carleen", "person.someone_else" }
        }));

        playing.Should().NotBeNull();
        playing!.Position.Should().Be(1363);
        playing.Artist.Should().Be("Queen");
        playing.Title.Should().Be("I Want It All");
        playing.VotedBy.Should().Equal(Carleen);
    }

    [Theory]
    [InlineData("idle", 1363)]
    [InlineData("playing", null)]
    public void NothingPlaying_OrATrackThatIsNotInTheList_IsNotAPlayingTrack(string state, int? position) =>
        Top2000Reader.ReadPlaying(State(state, new { top2000_position = position, media_artist = "A", media_title = "T", voted_by = new[] { "person.carleen" } }))
            .Should().BeNull();
}
