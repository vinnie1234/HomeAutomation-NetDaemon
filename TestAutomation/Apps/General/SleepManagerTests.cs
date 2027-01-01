using System.Text.Json;
using Automation.apps.General.Presence;
using Automation.Helpers;
using Automation.Extensions;
using Automation.Interfaces;
using Automation.Models.Ventilation;
using FluentAssertions;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class SleepManagerTests
{
    private static AppTestContext SetupContext()
    {
        var ctx = AppTestContext.New();

        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.awayvincent").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.disablelightautomationgeneral").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.vrij_vincent").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.datenight").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.onvacation").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.douchen").Returns(new EntityState { State = "off" });
        
        ctx.HaContext.GetState("sensor.afval_morgen").Returns(new EntityState { State = "Geen" });
        ctx.HaContext.GetState("sensor.afval_vandaag").Returns(new EntityState { State = "Geen" });
        ctx.HaContext.GetState("cover.rollerblind_0003").Returns(new EntityState { State = "closed" });
        // Phones are charged by default, so the low battery warning only fires in tests that ask for it
        ctx.HaContext.GetState("sensor.vincent_phone_battery_level").Returns(new EntityState { State = "100" });
        ctx.HaContext.GetState("sensor.carleen_mobiel_battery_level").Returns(new EntityState { State = "100" });
        ctx.HaContext.GetAllEntities().Returns(new List<Entity>());

        return ctx;
    }

    /// <summary>
    /// Creates storage in which the PetSnowy was cleaned today, so the "not cleaned today"
    /// notification doesn't interfere with tests that count other notifications.
    /// </summary>
    private static IDataRepository StorageWithPetSnowyCleanedToday(AppTestContext ctx)
    {
        var storage = Substitute.For<IDataRepository>();
        // "Today" is the PetSnowy day of the test clock at the moment the app asks for it
        storage.Get<string>("PetsnowyLastCleanedDate")
            .Returns(_ => PetSnowyCleaning.DayKey(SchedulerExtensions.ToDutchTime(ctx.Scheduler.Now)));
        return storage;
    }

    [Fact]
    public void VincentSleeping_TurnsOnCarleenSleeping_WhenCarleenIsHome()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");


        ctx.VerifyCallService("input_boolean", "turn_on", "sleepingcarleen", times: 1);
    }

    [Fact]
    public void VincentSleeping_DoesNotTurnOnCarleenSleeping_WhenCarleenIsAway()
    {
        var ctx = SetupContext();
        // Set Carleen to away
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { State = "on" });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");


        ctx.VerifyNotCallService("input_boolean.turn_on");
    }

    [Fact]
    public void VincentSleeping_TurnsOffTV()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");

        ctx.VerifyCallService("media_player", "turn_off", "woonkamer_samsung_tv_qe65q95tctxxh", times: 1);
    }

    [Fact]
    public void VincentSleeping_PutsTheDehumidifierOnSleepMode()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("humidifier.luchtontvochtiger").Returns(new EntityState
        {
            EntityId = "humidifier.luchtontvochtiger", State = "on", AttributesJson = JsonSerializer.SerializeToElement(new { mode = "Auto" })
        });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        // (The data is an anonymous type of the app, which a test cannot name: compare what it serializes to)
        ctx.VerifyCallService("humidifier", "set_mode", "luchtontvochtiger", times: 1);
        var data = ctx.HaContext.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == "CallService" && (string?)c.GetArguments()[1] == "set_mode")
            .Select(c => JsonSerializer.Serialize(c.GetArguments()[3]))
            .Single();
        data.Should().Be("{\"mode\":\"Sleep\"}");
    }

    [Theory]
    [InlineData("off", "Auto")]
    [InlineData("on", "Sleep")]
    [InlineData("unavailable", "Auto")]
    public void VincentSleeping_LeavesTheDehumidifierAlone_WhenOffOrAlreadyOnSleepMode(string state, string mode)
    {
        // Off: someone turned it off and it stays off; already on Sleep: nothing to ask
        var ctx = SetupContext();
        ctx.HaContext.GetState("humidifier.luchtontvochtiger").Returns(new EntityState
        {
            EntityId = "humidifier.luchtontvochtiger", State = state, AttributesJson = JsonSerializer.SerializeToElement(new { mode })
        });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyNotCallService("humidifier.set_mode");
    }

    [Fact]
    public void VincentSleeping_WithoutADehumidifier_StillRunsTheRoutine()
    {
        // The state of the dehumidifier is unknown (not set up): the routine goes on
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        ctx.VerifyNotCallService("humidifier.set_mode");
        ctx.VerifyCallService("media_player", "turn_off", "woonkamer_samsung_tv_qe65q95tctxxh");
    }

    /// <summary>Storage that really keeps what the app saves (the dehumidifier remembers its mode and target there), and in which the PetSnowy was cleaned today.</summary>
    private static IDataRepository RememberingStorage(AppTestContext ctx)
    {
        var kept = new Dictionary<string, DehumidifierBeforeSleep>();
        var storage = StorageWithPetSnowyCleanedToday(ctx);
        storage.When(s => s.Save(Arg.Any<string>(), Arg.Any<DehumidifierBeforeSleep>()))
            .Do(call => kept[call.ArgAt<string>(0)] = call.ArgAt<DehumidifierBeforeSleep>(1));
        storage.Get<DehumidifierBeforeSleep>("DehumidifierModeBeforeSleep").Returns(_ => kept.GetValueOrDefault("DehumidifierModeBeforeSleep"));
        return storage;
    }

    /// <summary>The dehumidifier as Home Assistant reports it; a target of null leaves the attribute out (not known).</summary>
    private static void DehumidifierIs(AppTestContext ctx, string state, string? mode, double? humidity = 35) =>
        ctx.HaContext.GetState("humidifier.luchtontvochtiger").Returns(new EntityState
        {
            EntityId = "humidifier.luchtontvochtiger",
            State = state,
            AttributesJson = humidity is { } target
                ? JsonSerializer.SerializeToElement(new { mode, humidity = target })
                : JsonSerializer.SerializeToElement(new { mode })
        });

    private static string[] CallsOf(AppTestContext ctx, string service) => ctx.HaContext.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == "CallService" && (string?)c.GetArguments()[1] == service)
        .Select(c => JsonSerializer.Serialize(c.GetArguments()[3]))
        .ToArray();

    private static string[] ModesSet(AppTestContext ctx) => CallsOf(ctx, "set_mode");

    private static string[] HumiditiesSet(AppTestContext ctx) => CallsOf(ctx, "set_humidity");

    private static void Wait(AppTestContext ctx, int seconds) => ctx.AdvanceTimeBy(TimeSpan.FromSeconds(seconds).Ticks);

    /// <summary>Goes to sleep with the dehumidifier on the given mode (which then is on sleep mode), as Vincent and Carleen do.</summary>
    private static void GoToSleep(AppTestContext ctx, string modeBefore, double targetBefore = 35)
    {
        DehumidifierIs(ctx, "on", modeBefore, targetBefore);
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");
        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        DehumidifierIs(ctx, "on", "Sleep", targetBefore);
    }

    [Theory]
    [InlineData("Continuities")]
    [InlineData("Auto")]
    public void WhenBothAreAwake_TheDehumidifierGoesBackToTheModeItHadBeforeTheNight(string modeBefore)
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, modeBefore);

        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();

        ModesSet(ctx).Should().Equal("{\"mode\":\"Sleep\"}", $"{{\"mode\":\"{modeBefore}\"}}");
    }

    [Fact]
    public void WhileOneOfThemSleeps_TheDehumidifierStaysOnSleepMode_UntilTheLastOneIsAwake()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, "Auto");

        // Vincent is up, Carleen sleeps on
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        ModesSet(ctx).Should().ContainSingle("only the sleep mode so far");

        // Carleen wakes up: now both are awake
        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        ModesSet(ctx).Should().Equal("{\"mode\":\"Sleep\"}", "{\"mode\":\"Auto\"}");
    }

    [Fact]
    public void WhenCarleenWakesFirstAndVincentLast_TheDehumidifierGoesBackWhenVincentWakes()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, "Continuities");

        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        ModesSet(ctx).Should().ContainSingle();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        ModesSet(ctx).Last().Should().Be("{\"mode\":\"Continuities\"}");
    }

    [Fact]
    public void WhenCarleenIsAway_VincentWakingUpIsEnough()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { State = "on" });
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        DehumidifierIs(ctx, "on", "Auto");
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        DehumidifierIs(ctx, "on", "Sleep");

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();

        ModesSet(ctx).Last().Should().Be("{\"mode\":\"Auto\"}");
    }

    [Fact]
    public void WhenTheModeIsNotKnown_TheDehumidifierGoesBackToAuto()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        ctx.HaContext.GetState("humidifier.luchtontvochtiger").Returns(new EntityState { EntityId = "humidifier.luchtontvochtiger", State = "on" });
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");
        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();
        DehumidifierIs(ctx, "on", "Sleep");

        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();

        ModesSet(ctx).Last().Should().Be($"{{\"mode\":\"{SleepManager.DehumidifierDefaultMode}\"}}");
    }

    [Theory]
    [InlineData("off", "Sleep")]
    [InlineData("on", "Continuities")]
    public void InTheMorning_TheDehumidifierIsLeftAlone_WhenItWasTurnedOffOrPutOnAnotherModeMeanwhile(string state, string mode)
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, "Auto");
        DehumidifierIs(ctx, state, mode);

        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();

        ModesSet(ctx).Should().ContainSingle("only the sleep mode of the evening");
    }

    [Fact]
    public void ADehumidifierThatSomeoneSetToSleepModeHimself_IsNotChangedInTheMorning()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        DehumidifierIs(ctx, "on", "Sleep");
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");
        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("off").ToState("on");

        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();

        ModesSet(ctx).Should().BeEmpty();
    }

    [Fact]
    public void OnSleepMode_TheTargetHumidityStaysWhereItWas_AlsoWhenTheDeviceSetsItsOwn()
    {
        // The night of 27 to 28 November: the target was 35%, the sleep mode of the device set it to 60%
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, "Auto", targetBefore: 35);
        Wait(ctx, 1);
        HumiditiesSet(ctx).Should().BeEmpty("the device has not reported its own target yet");

        DehumidifierIs(ctx, "on", "Sleep", humidity: 60);
        Wait(ctx, 6);

        HumiditiesSet(ctx).Should().Equal("{\"humidity\":35}");
    }

    [Fact]
    public void WhenTheDeviceKeepsTheTarget_NothingIsSet()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, "Auto", targetBefore: 35);

        Wait(ctx, 90);

        HumiditiesSet(ctx).Should().BeEmpty();
    }

    [Fact]
    public void WhenTheDeviceReportsItsTargetLate_ItIsSetBackAtTheLaterLook()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, "Auto", targetBefore: 35);
        Wait(ctx, 10);

        DehumidifierIs(ctx, "on", "Sleep", humidity: 60);
        Wait(ctx, 15);

        HumiditiesSet(ctx).Should().Equal("{\"humidity\":35}");
    }

    [Fact]
    public void InTheMorning_TheTargetHumidityIsSetBackToo_WhenTheDeviceChangedItWithTheMode()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, "Auto", targetBefore: 35);
        Wait(ctx, 90);
        HumiditiesSet(ctx).Should().BeEmpty("the night went well");

        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        ModesSet(ctx).Last().Should().Be("{\"mode\":\"Auto\"}");

        // The device went to Auto and kept the 60% of the night
        DehumidifierIs(ctx, "on", "Auto", humidity: 60);
        Wait(ctx, 6);

        HumiditiesSet(ctx).Should().Equal("{\"humidity\":35}");
    }

    [Fact]
    public void WhenTheTargetIsNotKnown_NoTargetIsSet()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        DehumidifierIs(ctx, "on", "Auto", humidity: null);
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");
        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("off").ToState("on");
        ctx.HaContextMock.ProcessPendingOperations();

        DehumidifierIs(ctx, "on", "Sleep", humidity: 60);
        Wait(ctx, 90);

        HumiditiesSet(ctx).Should().BeEmpty();
    }

    [Fact]
    public void WhenItWasTurnedOffMeanwhile_TheTargetIsNotTouched()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, "Auto", targetBefore: 35);

        DehumidifierIs(ctx, "off", "Sleep", humidity: 60);
        Wait(ctx, 90);

        HumiditiesSet(ctx).Should().BeEmpty();
    }

    [Fact]
    public void TheModeIsGivenBackOnlyOnce()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>(RememberingStorage(ctx));
        GoToSleep(ctx, "Auto");
        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");
        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();
        DehumidifierIs(ctx, "on", "Sleep");

        // Later that morning someone wakes up again (the sleeping switch toggles): nothing is remembered any more
        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("off").ToState("on");
        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");
        ctx.HaContextMock.ProcessPendingOperations();

        ModesSet(ctx).Should().Equal("{\"mode\":\"Sleep\"}", "{\"mode\":\"Auto\"}");
    }

    [Fact]
    public void VincentSleeping_DoesNotMoveTheRollerblind_ForNow()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");


        ctx.VerifyCallService("cover", "set_cover_position", "rollerblind_0003", times: 0);
    }

    [Fact]
    public void VincentSleeping_TurnsOffAllLights_WhenNotDisabled()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.disablelightautomationgeneral").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("light.dummy_light").Returns(new EntityState { EntityId = "light.dummy_light", State = "on" });
        ctx.HaContext.GetAllEntities().Returns(new List<Entity> { new(ctx.HaContext, "light.dummy_light") });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");

        // Testing light.turn_all_off or light.turn_off without entity_id? 
        ctx.VerifyCallService("light", "turn_off", "dummy_light", times: 1);
    }

    [Fact]
    public void VincentSleeping_DoesNotTurnOffLights_WhenDisabled()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.disablelightautomationgeneral").Returns(new EntityState { State = "on" });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");


        ctx.VerifyNotCallService("light.turn_off");
    }

    [Fact]
    public void VincentSleeping_ClearsAwayStates()
    {
        var ctx = SetupContext();
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");


        ctx.VerifyCallService("input_boolean", "turn_off", "awayvincent", times: 1);
        ctx.VerifyCallService("input_boolean", "turn_off", "douchen", times: 1);
    }

    [Fact]
    public void VincentSleeping_NotifiesGarbage_WhenNotNone()
    {
        var ctx = SetupContext();
        ctx.SetCurrentTime(new DateTime(2023, 1, 1, 22, 0, 0)); // Not between 0 and 7
        ctx.HaContext.GetState("sensor.afval_morgen").Returns(new EntityState { State = "Plastic" });
        ctx.InitApp<SleepManager>(StorageWithPetSnowyCleanedToday(ctx));

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");


        ctx.VerifyCallNotify("notify", "mobile_app_vincent_phone", times: 1);
    }

    [Fact]
    public void VincentSleeping_DoesNotNotifyGarbage_WhenNone()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("sensor.afval_morgen").Returns(new EntityState { State = "Geen" });
        ctx.InitApp<SleepManager>(StorageWithPetSnowyCleanedToday(ctx));

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");


        ctx.VerifyCallNotify("notify", "mobile_app_vincent_phone", times: 0);
    }

    [Fact]
    public void VincentSleepingAfterMidnight_DoesNotRemindOfTheGarbageOfTomorrow()
    {
        // 00:59 Dutch time: the garbage of "tomorrow" is the day after today, the reminder for it comes at 22:00 tonight
        var ctx = SetupContext();
        ctx.SetCurrentTime(new DateTime(2026, 11, 9, 23, 59, 0, DateTimeKind.Utc));
        ctx.HaContext.GetState("sensor.afval_morgen").Returns(new EntityState { State = "PMD" });
        ctx.HaContext.GetState("sensor.afval_vandaag").Returns(new EntityState { State = "Geen" });
        ctx.InitApp<SleepManager>(StorageCleanedAt(new DateTime(2026, 11, 10, 0, 30, 0)));

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");

        ctx.HaContext.DidNotReceive().CallService("notify", "mobile_app_vincent_phone", null,
            Arg.Is<object>(d => System.Text.Json.JsonSerializer.Serialize(d, (System.Text.Json.JsonSerializerOptions?)null).Contains("Vergeet het afval niet")));
    }

    [Fact]
    public void VincentWakeUp_OnADayWorkingAtHome_TurnsOnTheDeskLight()
    {
        var ctx = SetupContext();
        ctx.SetCurrentTime(new DateTime(2026, 11, 10, 6, 0, 0, DateTimeKind.Utc));
        ctx.HaContext.GetState("input_select.werkdag_vincent_dinsdag").Returns(new EntityState { State = "Thuis" });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");

        ctx.VerifyCallService("light", "turn_on", "stekker_bureau", times: 1);
    }

    [Fact]
    public void VincentWakeUp_OnAnOfficeDay_DoesNotTurnOnTheDeskLight()
    {
        var ctx = SetupContext();
        ctx.SetCurrentTime(new DateTime(2026, 11, 10, 6, 0, 0, DateTimeKind.Utc));
        ctx.HaContext.GetState("input_select.werkdag_vincent_dinsdag").Returns(new EntityState { State = "Kantoor" });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");

        ctx.VerifyNotCallService("light.turn_on");
    }

    /// <summary>Storage that says the PetSnowy last cleaned at this Dutch moment.</summary>
    private static IDataRepository StorageCleanedAt(DateTime dutchMoment)
    {
        var storage = Substitute.For<IDataRepository>();
        storage.Get<string>("PetsnowyLastCleanedDate").Returns(PetSnowyCleaning.DayKey(new DateTimeOffset(dutchMoment, TimeSpan.FromHours(2))));
        return storage;
    }

    [Fact]
    public void VincentSleepingAfterMidnight_NoPetSnowyMessage_WhenItCleanedYesterdayAfternoon()
    {
        // 00:30 Dutch time on the 27th (summer time). The box cleaned at 12:30 on the 26th: that is still "today" for it.
        var ctx = SetupContext();
        ctx.SetCurrentTime(new DateTime(2026, 10, 26, 22, 30, 0, DateTimeKind.Utc));
        ctx.HaContext.GetState("sensor.afval_morgen").Returns(new EntityState { State = "Geen" });
        ctx.InitApp<SleepManager>(StorageCleanedAt(new DateTime(2026, 10, 26, 12, 30, 0)));

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");

        ctx.VerifyCallNotify("notify", "mobile_app_vincent_phone", times: 0);
    }

    [Fact]
    public void VincentSleepingAfterMidnight_SaysItDidNotCleanForAWholeDay_WithoutCallingItAnError()
    {
        // Last cleaned on the 25th: it did not clean at all on the 26th
        var ctx = SetupContext();
        ctx.SetCurrentTime(new DateTime(2026, 10, 26, 22, 30, 0, DateTimeKind.Utc));
        ctx.HaContext.GetState("sensor.afval_morgen").Returns(new EntityState { State = "Geen" });
        ctx.InitApp<SleepManager>(StorageCleanedAt(new DateTime(2026, 10, 25, 12, 30, 0)));

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");

        ctx.VerifyCallNotify("notify", "mobile_app_vincent_phone", times: 1);
        ctx.HaContext.Received().CallService("notify", "mobile_app_vincent_phone", null,
            Arg.Is<object>(d => System.Text.Json.JsonSerializer.Serialize(d, (System.Text.Json.JsonSerializerOptions?)null).Contains("PetSnowy is vandaag nog niet geschoond")));
    }

    [Theory]
    [InlineData("20", "off", 1)]   // low and not charging: charge the tablet
    [InlineData("20", "on", 0)]    // low but on the charger
    [InlineData("80", "off", 0)]   // not low
    public void VincentSleeping_WarnsAboutTheTabletBattery_WhenLowAndNotCharging(string level, string charging, int times)
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("sensor.afval_morgen").Returns(new EntityState { State = "Geen" });
        ctx.HaContext.GetState("sensor.tab_s6_van_vincent_batterij").Returns(new EntityState { State = level });
        ctx.HaContext.GetState("binary_sensor.tab_s6_van_vincent_op_voeding_aangesloten").Returns(new EntityState { State = charging });
        ctx.InitApp<SleepManager>(StorageWithPetSnowyCleanedToday(ctx));

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");

        ctx.VerifyCallNotify("notify", "mobile_app_vincent_phone", times: times);
    }

    [Fact]
    public void VincentWakeUp_DoesNotMoveTheRollerblind_ForNow()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { State = "on" }); // Carleen not home
        ctx.SetCurrentTime(new DateTime(2023, 1, 1, 8, 0, 0)); // Ensure hour >= 7
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");


        ctx.VerifyCallService("cover", "set_cover_position", "rollerblind_0003", times: 0);
    }

    [Fact]
    public void VincentWakeUp_DoesNotOpenRollerblind_WhenCarleenHomeAndSleeping()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "on" });
        ctx.SetCurrentTime(new DateTime(2023, 1, 1, 8, 0, 0)); // Ensure hour >= 7
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");


        ctx.VerifyNotCallService("cover.set_cover_position");
    }

    [Fact]
    public void VincentWakeUp_SendsBatteryWarning_WhenPhoneLow()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("sensor.vincent_phone_battery_level").Returns(new EntityState { State = "20" });
        ctx.HaContext.GetState("binary_sensor.vincent_phone_is_charging").Returns(new EntityState { State = "off" });
        ctx.SetCurrentTime(new DateTime(2023, 1, 1, 8, 0, 0)); // Ensure hour >= 7
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");

        // The phone battery warning goes to the phones, never through the speakers
        ctx.VerifyCallNotify("notify", "mobile_app_vincent_phone", times: 1);
        ctx.VerifyCallNotify("tts", "cloud_say", times: 0);
    }

    [Fact]
    public void VincentWakeUp_DoesNotSendBatteryWarning_WhenPhoneCharging()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("sensor.vincent_phone_battery_level").Returns(new EntityState { State = "20" });
        ctx.HaContext.GetState("binary_sensor.vincent_phone_is_charging").Returns(new EntityState { State = "on" }); // Charging
        ctx.SetCurrentTime(new DateTime(2023, 1, 1, 8, 0, 0)); // Ensure hour >= 7
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");


        ctx.VerifyCallNotify("notify", "mobile_app_vincent_phone", times: 0);
    }

    [Fact]
    public void CarleenWakeUp_DoesNotMoveTheRollerblind_ForNow()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "off" }); // Vincent is awake
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");


        ctx.VerifyCallService("cover", "set_cover_position", "rollerblind_0003", times: 0);
    }

    [Fact]
    public void CarleenWakeUp_DoesNotOpenRollerblind_WhenVincentSleeping()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { State = "off" });
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "on" }); // Vincent is sleeping
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");


        ctx.VerifyNotCallService("cover.set_cover_position");
    }

    [Fact]
    public void CarleenWakeUp_DoesNothing_WhenNotHome()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.awaycarleen").Returns(new EntityState { State = "on" }); // Carleen not home
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "off" }); 
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingcarleen").FromState("on").ToState("off");


        ctx.VerifyNotCallService("cover.set_cover_position");
    }

    [Fact]
    public void TvTurnsOn_WakesBothUp_WhenBothSleeping()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "on" });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("media_player.woonkamer_samsung_tv_qe65q95tctxxh").FromState("off").ToState("on");


        ctx.VerifyCallService("input_boolean", "turn_off", "sleepingvincent", times: 1);
        ctx.VerifyCallService("input_boolean", "turn_off", "sleepingcarleen", times: 1);
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(13, true)]
    [InlineData(23, false)]
    public void BedroomCeilingLight_OnlyEndsTheNight_InTheMorning(int dutchHour, bool expectWakeUp)
    {
        // Arrange - both sleeping; the Dutch time in January is UTC+1
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "on" });
        ctx.SetCurrentTime(new DateTime(2023, 1, 2, dutchHour - 1, 0, 0));
        ctx.InitApp<SleepManager>();

        // Act
        ctx.ChangeStateFor("light.plafond_slaapkamer").FromState("off").ToState("on");

        // Assert
        ctx.VerifyCallService("input_boolean", "turn_off", "sleepingvincent", times: expectWakeUp ? 1 : 0);
    }

    [Fact]
    public void VincentWakeUp_DoesNotSendBatteryWarning_WhenBatteryLevelIsUnavailable()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("sensor.vincent_phone_battery_level").Returns(new EntityState { State = "unavailable" });
        ctx.HaContext.GetState("binary_sensor.vincent_phone_is_charging").Returns(new EntityState { State = "off" });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("on").ToState("off");

        ctx.VerifyCallNotify("notify", "mobile_app_vincent_phone", times: 0);
    }

    [Fact]
    public void BureauLightTurnsOn_WakesOnlyVincent_WhenBothSleeping()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("input_boolean.sleepingvincent").Returns(new EntityState { State = "on" });
        ctx.HaContext.GetState("input_boolean.sleepingcarleen").Returns(new EntityState { State = "on" });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("light.stekker_bureau").FromState("off").ToState("on");


        // The desk light is Vincent's: it may only wake him, never Carleen.
        ctx.VerifyCallService("input_boolean", "turn_off", "sleepingvincent", times: 1);
        ctx.VerifyCallService("input_boolean", "turn_off", "sleepingcarleen", times: 0);
    }

    [Fact]
    public void VincentSleeping_StopsGoogleTvStreamer_WhenPlayingOrPaused()
    {
        var ctx = SetupContext();
        ctx.HaContext.GetState("media_player.google_tv_streamer").Returns(new EntityState { State = "paused" });
        ctx.InitApp<SleepManager>();

        ctx.ChangeStateFor("input_boolean.sleepingvincent").FromState("off").ToState("on");

        ctx.VerifyCallService("media_player", "turn_off", "google_tv_streamer", times: 1);
    }
}

