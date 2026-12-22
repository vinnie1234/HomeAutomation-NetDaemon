using Automation.apps.General.Work;
using Automation.Configuration;
using Automation.Interfaces;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class WorkDeskTests
{
    private const string Desk = "light.stekker_bureau";

    // Tuesday 10 November 2026; the Netherlands is on winter time (UTC+1)
    private static DateTime Utc(int hour, int minute) => new(2026, 11, 10, hour - 1, minute, 0, DateTimeKind.Utc);

    private readonly AppTestContext _ctx = AppTestContext.NewWithScheduler();

    private void SetState(string entityId, string state) =>
        _ctx.HaContext.GetState(entityId).Returns(new EntityState { EntityId = entityId, State = state });

    /// <summary>Starts the app at 12:00 on a Tuesday, with Vincent home and awake, the laptop on and the desk on.</summary>
    private void Start(string workday = "Thuis", bool laptopOn = true, bool home = true, bool sleeping = false, string desk = "on")
    {
        SetState("input_select.werkdag_vincent_dinsdag", workday);
        SetState("input_boolean.vrij_vincent", "off");
        SetState("input_boolean.onvacation", "off");
        SetState("input_boolean.awayvincent", home ? "off" : "on");
        SetState("input_boolean.sleepingvincent", sleeping ? "on" : "off");
        SetState(WorkLaptop.Uptime, laptopOn ? "3600" : "unavailable");
        SetState(Desk, desk);
        _ctx.SetCurrentTime(Utc(12, 0));
        _ = new WorkDesk(_ctx.HaContext, Substitute.For<ILogger<WorkDesk>>(), Substitute.For<INotify>(), _ctx.Scheduler, Options.Create(new AppConfig()));
    }

    private void Laptop(string from, string to)
    {
        SetState(WorkLaptop.Uptime, to);
        _ctx.ChangeStateFor(WorkLaptop.Uptime).FromState(from).ToState(to);
        _ctx.HaContextMock.ProcessPendingOperations();
    }

    private void DeskChanges(string from, string to)
    {
        SetState(Desk, to);
        _ctx.ChangeStateFor(Desk).FromState(from).ToState(to);
        _ctx.HaContextMock.ProcessPendingOperations();
    }

    private void Tick(int minutes, int seconds = 0)
    {
        _ctx.AdvanceTimeBy((TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds)).Ticks);
        _ctx.HaContextMock.ProcessPendingOperations();
    }

    private int DeskOn() => Calls("turn_on");
    private int DeskOff() => Calls("turn_off");

    private int Calls(string service) => _ctx.HaContext.ReceivedCalls().Count(c =>
        c.GetMethodInfo().Name == "CallService" && (string)c.GetArguments()[0]! == "light" && (string)c.GetArguments()[1]! == service &&
        c.GetArguments()[2] is ServiceTarget t && t.EntityIds!.Contains(Desk));

    // ---- the laptop starts

    [Fact]
    public void WhenTheLaptopStarts_AndTheDeskIsOff_TheDeskGoesOn()
    {
        Start(laptopOn: false, desk: "off");

        Laptop("unavailable", "10");

        DeskOn().Should().Be(1);
    }

    [Fact]
    public void WhenTheLaptopStarts_AndTheDeskIsOn_NothingIsSent()
    {
        Start(laptopOn: false, desk: "on");

        Laptop("unavailable", "10");

        DeskOn().Should().Be(0);
    }

    [Theory]
    [InlineData("Kantoor")]
    [InlineData("Vrij")]
    public void WhenTheLaptopStarts_TheDeskGoesOn_WhateverTheKindOfDay(string workday)
    {
        Start(workday, laptopOn: false, desk: "off");

        Laptop("unavailable", "10");

        DeskOn().Should().Be(1);
    }

    [Fact]
    public void WhenTheLaptopStartsWhileVincentSleeps_TheDeskStaysOff_BecauseTheDeskGoingOnWouldWakeHim()
    {
        Start(laptopOn: false, sleeping: true, desk: "off");

        Laptop("unavailable", "10");

        DeskOn().Should().Be(0);
    }

    [Fact]
    public void WhenTheLaptopStartsAndVincentIsNotHome_TheDeskStaysOff()
    {
        Start(laptopOn: false, home: false, desk: "off");

        Laptop("unavailable", "10");

        DeskOn().Should().Be(0);
    }

    // ---- the desk never goes off while he works at home

    [Fact]
    public void WhenTheDeskGoesOff_WhileHeWorksAtHomeWithTheLaptopOn_ItGoesOnAgain()
    {
        Start();

        DeskChanges("on", "off");

        DeskOn().Should().Be(1);
    }

    [Theory]
    [InlineData("Kantoor", true, false, true)]
    [InlineData("Vrij", true, false, true)]
    [InlineData("Thuis", false, false, true)]
    [InlineData("Thuis", true, true, true)]
    [InlineData("Thuis", true, false, false)]
    public void WhenTheDeskGoesOff_ButHeDoesNotWorkAtHome_ItStaysOff(string workday, bool home, bool sleeping, bool laptopOn)
    {
        Start(workday, laptopOn, home, sleeping);

        DeskChanges("on", "off");

        DeskOn().Should().Be(0);
    }

    [Theory]
    [InlineData("Kantoor", true)]
    [InlineData("Vrij", true)]
    [InlineData("Thuis", false)]
    public void WhenTheDeskGoesOff_WhileWorkingModeIsOnAndLaptopIsOn_ItGoesOnAgainEvenOnOfficeDayOrBriefAway(string workday, bool home)
    {
        Start(workday, laptopOn: true, home: home, sleeping: false);
        SetState("input_boolean.workingvincent", "on");

        DeskChanges("on", "off");

        DeskOn().Should().Be(1);
    }

    [Theory]
    [InlineData("unavailable", "off")]
    [InlineData("on", "unavailable")]
    public void ADeskThatComesOrGoesUnavailable_IsNotASwitchOff(string from, string to)
    {
        Start();

        DeskChanges(from, to);

        DeskOn().Should().Be(0);
    }

    // ---- the laptop goes off

    [Fact]
    public void WhenTheLaptopGoesOff_WhileHeWorksAtHome_TheDeskGoesOffAfterFiveMinutes_NotBefore()
    {
        Start();

        Laptop("3600", "unavailable");
        Tick(4);
        DeskOff().Should().Be(0);

        // The test clock runs a little ahead of what is asked for, so not exactly on the minute
        Tick(1, 30);

        DeskOff().Should().Be(1);
    }

    [Fact]
    public void WhenTheLaptopIsOnAgainInTheMeantime_TheDeskStaysOn()
    {
        Start();

        Laptop("3600", "unavailable");
        Tick(3);
        Laptop("unavailable", "10");
        Tick(10);

        DeskOff().Should().Be(0);
    }

    [Fact]
    public void WhenTheLaptopGoesOffAgain_TheFiveMinutesStartOver()
    {
        Start();

        Laptop("3600", "unavailable");
        Tick(2);
        Laptop("unavailable", "10");
        Tick(1);
        Laptop("10", "unavailable");
        Tick(4, 30);
        DeskOff().Should().Be(0, "five minutes after the second time it went off, not the first");

        Tick(1);

        DeskOff().Should().Be(1);
    }

    [Theory]
    [InlineData("Kantoor", true, false)]
    [InlineData("Vrij", true, false)]
    [InlineData("Thuis", false, false)]
    [InlineData("Thuis", true, true)]
    public void WhenTheLaptopGoesOff_ButHeDoesNotWorkAtHome_TheDeskStaysOn(string workday, bool home, bool sleeping)
    {
        Start(workday, home: home, sleeping: sleeping);

        Laptop("3600", "unavailable");
        Tick(30);

        DeskOff().Should().Be(0);
    }

    [Fact]
    public void WhenTheDeskIsAlreadyOffAfterFiveMinutes_NothingIsSent()
    {
        Start();

        Laptop("3600", "unavailable");
        DeskChanges("on", "off");
        DeskOn().Should().Be(0, "the laptop is off, so the desk may go off");
        Tick(6);

        DeskOff().Should().Be(0);
    }

    [Fact]
    public void WhenTheDeskGoesOffByItself_AfterTheLaptopWentOff_ItIsNotTurnedOnAgain()
    {
        Start();
        Laptop("3600", "unavailable");
        Tick(6);
        SetState(Desk, "off");

        DeskChanges("on", "off");

        DeskOn().Should().Be(0);
    }
}
