using Automation.apps.General.Presence;
using FluentAssertions;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class PresenceManagerTests
{
    private static AppTestContext Arrange(string awayVincent, string awayCarleen, string away, string sleepingCarleen = "off")
    {
        var ctx = AppTestContext.NewWithScheduler();
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "input_boolean.sleepingcarleen", State = sleepingCarleen });
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "input_boolean.awayvincent", State = awayVincent });
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "input_boolean.awaycarleen", State = awayCarleen });
        ctx.HaContext.GetState("input_boolean.away").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "input_boolean.away", State = away });
        ctx.HaContext.GetState("input_boolean.vrij_vincent").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "input_boolean.vrij_vincent", State = "off" });
        ctx.InitApp<PresenceManager>();
        return ctx;
    }

    [Fact]
    public void Away_TurnsOn_WhenBothPeopleAreAway()
    {
        // Carleen already away, Vincent now leaves too → both away → derived away on
        var ctx = Arrange(awayVincent: "off", awayCarleen: "on", away: "off");

        ctx.ChangeStateFor("input_boolean.awayvincent").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyCallService("input_boolean", "turn_on", "away");
    }

    [Fact]
    public void Away_StaysOff_WhenOnlyVincentIsAway()
    {
        // Carleen still home, Vincent leaves → not both away → away must not turn on
        var ctx = Arrange(awayVincent: "off", awayCarleen: "off", away: "off");

        ctx.ChangeStateFor("input_boolean.awayvincent").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyNotCallService("input_boolean.turn_on");
    }

    [Fact]
    public void Away_TurnsOff_WhenSomeoneComesHome()
    {
        // Both were away, Carleen comes home → away should turn off
        var ctx = Arrange(awayVincent: "on", awayCarleen: "on", away: "on");

        // Carleen comes home: her away boolean is cleared, then the derivation runs
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "input_boolean.awaycarleen", State = "off" });
        ctx.ChangeStateFor("input_boolean.awaycarleen").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyCallService("input_boolean", "turn_off", "away");
    }

    [Fact]
    public void VincentLeaves_WhileCarleenSleeps_TurnsTheLightsOff()
    {
        var ctx = Arrange(awayVincent: "off", awayCarleen: "off", away: "off", sleepingCarleen: "on");
        ctx.HaContext.GetAllEntities().Returns(new List<NetDaemon.HassModel.Entities.Entity> { new(ctx.HaContext, "light.hal_stekker") });

        ctx.ChangeStateFor("input_boolean.awayvincent").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyCallService("light", "turn_off", "hal_stekker");
    }

    [Fact]
    public void VincentLeaves_WhileCarleenIsAwake_LeavesTheLightsAlone()
    {
        var ctx = Arrange(awayVincent: "off", awayCarleen: "off", away: "off", sleepingCarleen: "off");
        ctx.HaContext.GetAllEntities().Returns(new List<NetDaemon.HassModel.Entities.Entity> { new(ctx.HaContext, "light.hal_stekker") });

        ctx.ChangeStateFor("input_boolean.awayvincent").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyNotCallService("light.turn_off");
    }

    [Fact]
    public void HouseSitterLeaves_WhenNobodyHome_TurnsEverythingOff()
    {
        var ctx = Arrange(awayVincent: "on", awayCarleen: "on", away: "on");
        ctx.HaContext.GetState("media_player.hele_huis").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "media_player.hele_huis", State = "playing" });

        ctx.ChangeStateFor("person.timo").FromState("home").ToState("not_home");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyCallService("media_player", "turn_off", "woonkamer_samsung_tv_qe65q95tctxxh");
        ctx.VerifyCallService("media_player", "turn_off", "hele_huis");
        // The kitchen and bathroom speakers aren't playing, so no turn_off is sent to them
        ctx.VerifyCallService("media_player", "turn_off", "keuken_speaker_cast", times: 0);
        ctx.VerifyCallService("media_player", "turn_off", "badkamer_speaker_cast", times: 0);
    }

    [Fact]
    public void HouseSitterLeaves_WhenSomeoneHome_DoesNothing()
    {
        var ctx = Arrange(awayVincent: "off", awayCarleen: "on", away: "off");

        ctx.ChangeStateFor("person.timo").FromState("home").ToState("not_home");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyNotCallService("media_player.turn_off");
        ctx.VerifyNotCallService("media_player.turn_off");
    }

    [Fact]
    public void CarleenPhoneFlaps_BackHomeWithinFiveMinutes_DoesNotMarkHerAway()
    {
        // The phone went not_home and home again within a second (what happened on 1 November and 21 December); must never mark her away
        var ctx = Arrange(awayVincent: "off", awayCarleen: "off", away: "off");
        ctx.HaContext.GetState("person.carleen").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "person.carleen", State = "not_home" });
        ctx.ChangeStateFor("person.carleen").FromState("home").ToState("not_home");
        ctx.HaContextMock.ProcessPendingOperations();

        // Even immediately and after 19 seconds, she must not be marked away
        ctx.AdvanceTimeBy(TimeSpan.FromSeconds(19).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.VerifyNotCallService("input_boolean.turn_on");

        ctx.HaContext.GetState("person.carleen").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "person.carleen", State = "home" });
        ctx.ChangeStateFor("person.carleen").FromState("not_home").ToState("home");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(6).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyNotCallService("input_boolean.turn_on");
    }

    [Fact]
    public void VincentPhoneFlaps_BackHomeWithinFiveMinutes_DoesNotMarkHimAway()
    {
        var ctx = Arrange(awayVincent: "off", awayCarleen: "off", away: "off");
        ctx.HaContext.GetState("person.vincent_maarschalkerweerd").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "person.vincent_maarschalkerweerd", State = "not_home" });
        ctx.ChangeStateFor("person.vincent_maarschalkerweerd").FromState("home").ToState("not_home");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.AdvanceTimeBy(TimeSpan.FromSeconds(19).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.VerifyNotCallService("input_boolean.turn_on");

        ctx.HaContext.GetState("person.vincent_maarschalkerweerd").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "person.vincent_maarschalkerweerd", State = "home" });
        ctx.ChangeStateFor("person.vincent_maarschalkerweerd").FromState("not_home").ToState("home");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(6).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyNotCallService("input_boolean.turn_on");
    }

    [Fact]
    public void CarleenStaysAway_ForFiveMinutes_MarksHerAway()
    {
        var ctx = Arrange(awayVincent: "off", awayCarleen: "off", away: "off");
        ctx.HaContext.GetState("person.carleen").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "person.carleen", State = "not_home" });
        ctx.ChangeStateFor("person.carleen").FromState("home").ToState("not_home");
        ctx.HaContextMock.ProcessPendingOperations();
        ctx.HaContext.ClearReceivedCalls();

        ctx.AdvanceTimeBy(TimeSpan.FromMinutes(6).Ticks);
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyCallService("input_boolean", "turn_on", "awaycarleen");
    }

    private static List<string> LightsTurnedOff(AppTestContext ctx) =>
    [
        .. ctx.HaContext.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == "CallService" && (string)c.GetArguments()[0]! == "light" &&
                        (string)c.GetArguments()[1]! == "turn_off")
            .SelectMany(c => ((NetDaemon.HassModel.Entities.ServiceTarget?)c.GetArguments()[2])?.EntityIds ?? [])
    ];

    private static readonly string[] SourceArray = ["light.stekker_bureau", "light.bureau", "light.plafond_woonkamer_rechts"];

    [Theory]
    [InlineData("Thuis", false)]
    [InlineData("Kantoor", true)]
    public void BothAway_TurnsTheLightsOff_ButNotTheDeskOnADayVincentWorksAtHome(string saturday, bool deskGoesOff)
    {
        var ctx = AppTestContext.NewWithScheduler();
        ctx.HaContext.GetState("input_select.werkdag_vincent_zaterdag").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "input_select.werkdag_vincent_zaterdag", State = saturday });
        var lights = SourceArray.Select(id => new NetDaemon.HassModel.Entities.Entity(ctx.HaContext, id)).ToList();
        ctx.HaContext.GetAllEntities().Returns(lights);
        foreach (var (id, state) in new[] { ("input_boolean.awayvincent", "off"), ("input_boolean.awaycarleen", "on"), ("input_boolean.away", "off"), ("input_boolean.sleepingcarleen", "off"), ("input_boolean.vrij_vincent", "off") })
            ctx.HaContext.GetState(id).Returns(new NetDaemon.HassModel.Entities.EntityState { EntityId = id, State = state });
        ctx.InitApp<PresenceManager>();

        ctx.ChangeStateFor("input_boolean.away").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        var off = LightsTurnedOff(ctx);
        off.Should().Contain("light.plafond_woonkamer_rechts");
        off.Contains("light.stekker_bureau").Should().Be(deskGoesOff);
        off.Contains("light.bureau").Should().Be(deskGoesOff);
    }

    [Fact]
    public void BothAway_KeepsDeskAndBureauRoomOn_WhenWorkingOnOfficeDayWithLaptopOnline()
    {
        var ctx = AppTestContext.NewWithScheduler();
        ctx.HaContext.GetState("input_select.werkdag_vincent_zaterdag").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "input_select.werkdag_vincent_zaterdag", State = "Kantoor" });
        var lights = SourceArray.Select(id => new NetDaemon.HassModel.Entities.Entity(ctx.HaContext, id)).ToList();
        ctx.HaContext.GetAllEntities().Returns(lights);
        foreach (var (id, state) in new[] { ("input_boolean.awayvincent", "off"), ("input_boolean.awaycarleen", "on"), ("input_boolean.away", "off"), ("input_boolean.sleepingcarleen", "off"), ("input_boolean.vrij_vincent", "off"), ("input_boolean.workingvincent", "on"), ("sensor.werk_laptop_uptime", "3600") })
            ctx.HaContext.GetState(id).Returns(new NetDaemon.HassModel.Entities.EntityState { EntityId = id, State = state });
        ctx.InitApp<PresenceManager>();

        ctx.ChangeStateFor("input_boolean.away").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        var off = LightsTurnedOff(ctx);
        off.Should().Contain("light.plafond_woonkamer_rechts");
        off.Should().NotContain("light.stekker_bureau");
        off.Should().NotContain("light.bureau");
    }

    [Fact]
    public void BothAway_StopsGoogleTvStreamer_WhenPlaying()
    {
        var ctx = Arrange(awayVincent: "off", awayCarleen: "on", away: "off");
        ctx.HaContext.GetState("media_player.google_tv_streamer").Returns(
            new NetDaemon.HassModel.Entities.EntityState { EntityId = "media_player.google_tv_streamer", State = "playing" });
        ctx.HaContext.GetAllEntities().Returns(new List<NetDaemon.HassModel.Entities.Entity>());

        ctx.ChangeStateFor("input_boolean.away").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyCallService("media_player", "turn_off", "google_tv_streamer", times: 1);
    }
}
