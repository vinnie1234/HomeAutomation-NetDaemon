using System.Text.Json;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Todo;
using Automation.Repository;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class TodoReplyHandlerTests : IDisposable
{
    private const string Vincent = "111@lid";
    private const string Carleen = "222@lid";
    private static readonly DateTimeOffset SentAt = new(2026, 11, 28, 17, 0, 0, TimeSpan.FromHours(1));

    private readonly AppTestContext _ctx = AppTestContext.New();
    private readonly string _storagePath = Path.Combine(Path.GetTempPath(), $"TodoReplyHandlerTests_{Guid.NewGuid():N}");
    private readonly IDataRepository _storage;
    private readonly TodoReplyHandler _handler;

    public TodoReplyHandlerTests()
    {
        Directory.CreateDirectory(_storagePath);
        _storage = new DataRepository(_storagePath, Substitute.For<ILogger>());
        _handler = new TodoReplyHandler(_ctx.HaContext, _storage);
    }

    public void Dispose() => Directory.Delete(_storagePath, recursive: true);

    /// <summary>A task of a reminder: the list, the name and (optionally) the id.</summary>
    private static (string List, string Summary, string? Uid) Task(string summary, string list = "todo.vincent", string? uid = null) =>
        (list, summary, uid ?? $"uid-{summary.ToLowerInvariant()}");

    private void ReminderFor(string person, params (string List, string Summary, string? Uid)[] tasks) =>
        PendingTodoReminders.Keep(_storage, person, new TodoReminder
        {
            SentAt = SentAt,
            Items = [.. tasks.Select((t, i) => new TodoReminderItem { Number = i + 1, List = t.List, Summary = t.Summary, Uid = t.Uid })]
        }, SentAt);

    private string? Reply(string text, string person = Vincent, int minutesLater = 10, DateTimeOffset? lastReplyAt = null) =>
        _handler.Handle(person, text, SentAt.AddMinutes(minutesLater), lastReplyAt);

    /// <summary>What was ticked off: the list, the task (id or name) and the status.</summary>
    private List<(string List, string Item, string Status)> TickedOff() =>
        [.. _ctx.HaContext.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == "CallService" && (string?)c.GetArguments()[1] == "update_item")
            .Select(c => (Target: (ServiceTarget)c.GetArguments()[2]!, Data: JsonSerializer.SerializeToElement(c.GetArguments()[3])))
            .Select(c => (c.Target.EntityIds!.Single(), c.Data.GetProperty("item").GetString()!, c.Data.GetProperty("status").GetString()!))];

    // ---- one task

    [Theory]
    [InlineData("klaar")]
    [InlineData("Done")]
    [InlineData("oke")]
    [InlineData("👍")]
    [InlineData("gedaan")]
    public void OneTask_AReplyTicksItOffInItsList(string text)
    {
        ReminderFor(Vincent, Task("Melk", "todo.boodschappen"));

        var answer = Reply(text);

        TickedOff().Should().Equal(("todo.boodschappen", "uid-melk", "completed"));
        answer.Should().Be("✅ Afgevinkt: Melk");
    }

    [Fact]
    public void ATaskWithoutAnId_IsTickedOffByItsName()
    {
        ReminderFor(Vincent, ("todo.vincent", "Printer ophalen", null));

        Reply("klaar");

        TickedOff().Should().Equal(("todo.vincent", "Printer ophalen", "completed"));
    }

    [Fact]
    public void WhenEverythingIsTickedOff_TheReminderIsForgotten()
    {
        ReminderFor(Vincent, Task("Melk"));
        Reply("klaar");

        PendingTodoReminders.Find(_storage, Vincent, SentAt.AddMinutes(11)).Should().BeNull();
        Reply("klaar", minutesLater: 11).Should().BeNull("there is nothing left to answer");
        TickedOff().Should().HaveCount(1);
    }

    // ---- several tasks

    [Fact]
    public void SeveralTasks_TheNumbersNamedAreTickedOff_AndTheRestStaysOpen()
    {
        ReminderFor(Vincent, Task("Melk", "todo.boodschappen"), Task("Brood", "todo.boodschappen"), Task("Pinpas ophalen", "todo.vincent"));

        var answer = Reply("1 en 3");

        TickedOff().Should().BeEquivalentTo([("todo.boodschappen", "uid-melk", "completed"), ("todo.vincent", "uid-pinpas ophalen", "completed")]);
        answer.Should().Be("✅ Afgevinkt: 1. Melk, 3. Pinpas ophalen\n\nNog open:\n2. Brood");
    }

    [Fact]
    public void ALaterReply_KeepsTheOriginalNumbers_AndTheLastOneEndsTheReminder()
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"), Task("Kaas"));
        Reply("1 en 3");

        var answer = Reply("2", minutesLater: 20);

        answer.Should().Be("✅ Afgevinkt: 2. Brood");
        TickedOff().Select(t => t.Item).Should().Equal("uid-melk", "uid-kaas", "uid-brood");
        PendingTodoReminders.Find(_storage, Vincent, SentAt.AddMinutes(21)).Should().BeNull();
    }

    [Theory]
    [InlineData("alles behalve 2", "uid-melk,uid-kaas")]
    [InlineData("2 niet", "uid-melk,uid-kaas")]
    [InlineData("alles gedaan", "uid-melk,uid-brood,uid-kaas")]
    [InlineData("1 t/m 2", "uid-melk,uid-brood")]
    [InlineData("3 gedaan, 1 niet", "uid-kaas")]
    public void SeveralTasks_WhatIsNotDoneCanBeNamedToo(string text, string expectedItems)
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"), Task("Kaas"));

        Reply(text);

        TickedOff().Select(t => t.Item).Should().BeEquivalentTo(expectedItems.Split(','));
    }

    [Fact]
    public void ATaskThatIsAlreadyTickedOff_IsNotTickedOffAgain()
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"));
        Reply("1");

        var answer = Reply("1", minutesLater: 11);

        answer.Should().Be("Die waren al afgevinkt.\n2. Brood");
        TickedOff().Should().HaveCount(1);
    }

    [Fact]
    public void WhenOnlyOneIsLeft_AnAgreementIsEnough()
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"));
        Reply("1");

        Reply("klaar", minutesLater: 11).Should().Be("✅ Afgevinkt: 2. Brood");
        TickedOff().Select(t => t.Item).Should().Equal("uid-melk", "uid-brood");
    }

    // ---- not clear: ask, do not guess

    [Fact]
    public void SeveralTasksOpen_AnAgreementWithoutNumbersAsksWhichOnes_AndTicksNothing()
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"));

        var answer = Reply("klaar");

        answer.Should().StartWith("Welke zijn gedaan?\n1. Melk\n2. Brood").And.Contain("alles gedaan");
        TickedOff().Should().BeEmpty();
    }

    [Fact]
    public void ANumberThatIsNotInTheMessage_IsReported_AndNothingIsTickedOff()
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"));

        var answer = Reply("1 en 7");

        answer.Should().Be("Ik zie geen nummer 7 in het bericht. Er zijn de nummers 1 t/m 2:\n1. Melk\n2. Brood");
        TickedOff().Should().BeEmpty();
    }

    [Fact]
    public void ANo_LeavesEverythingOpen()
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"));

        Reply("nog niet").Should().Be("Oké, ik laat alles open staan.");
        TickedOff().Should().BeEmpty();
        PendingTodoReminders.Find(_storage, Vincent, SentAt.AddMinutes(11)).Should().NotBeNull();
    }

    // ---- not a reply

    [Theory]
    [InlineData("hoe laat is het")]
    [InlineData("Boodschappen melk")]
    [InlineData("ik ben om 5 uur thuis")]
    [InlineData("klaar met werken")]
    public void ANormalMessage_IsLeftToTheAssistant(string text)
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"));

        Reply(text).Should().BeNull();
        TickedOff().Should().BeEmpty();
    }

    [Fact]
    public void WithoutAReminder_NothingIsAReply()
    {
        Reply("klaar").Should().BeNull();
        TickedOff().Should().BeEmpty();
    }

    [Fact]
    public void ACarleenCannotTickOffTheTasksOfVincent_AndTheOtherWayAround()
    {
        ReminderFor(Vincent, Task("Melk"));

        Reply("klaar", person: Carleen).Should().BeNull();
        TickedOff().Should().BeEmpty();

        ReminderFor(Carleen, Task("Wasmand", "todo.carleen"));
        Reply("klaar", person: Carleen).Should().Be("✅ Afgevinkt: Wasmand");
        TickedOff().Should().Equal(("todo.carleen", "uid-wasmand", "completed"));
        PendingTodoReminders.Find(_storage, Vincent, SentAt.AddMinutes(11)).Should().NotBeNull("Vincent's reminder is still open");
    }

    [Fact]
    public void AReminderThatIsTooOld_IsNoLongerAnswered()
    {
        ReminderFor(Vincent, Task("Melk"));

        Reply("klaar", minutesLater: (int)PendingTodoReminders.Lifetime.TotalMinutes + 1).Should().BeNull();
        TickedOff().Should().BeEmpty();
    }

    [Fact]
    public void ANewReminder_ReplacesTheOldOne_WithItsOwnNumbers()
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"));
        ReminderFor(Vincent, Task("Printer", "todo.vincent"), Task("Bellen", "todo.vincent"));

        Reply("2");

        TickedOff().Should().Equal(("todo.vincent", "uid-bellen", "completed"));
    }

    // ---- a short "ok" after another reply

    [Fact]
    public void AShortOk_AfterTheAssistantRepliedToSomethingElse_IsNotAboutTheReminder()
    {
        ReminderFor(Vincent, Task("Melk"));

        Reply("ok", lastReplyAt: SentAt.AddMinutes(5)).Should().BeNull();
        Reply("👍", lastReplyAt: SentAt.AddMinutes(5)).Should().BeNull();
        TickedOff().Should().BeEmpty();
    }

    [Fact]
    public void AClearReply_AfterTheAssistantRepliedToSomethingElse_StillTicksOff()
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"));

        Reply("1", lastReplyAt: SentAt.AddMinutes(5)).Should().StartWith("✅ Afgevinkt: 1. Melk");
        TickedOff().Should().HaveCount(1);
    }

    [Fact]
    public void AShortOk_RightAfterTheReminder_TicksOff()
    {
        ReminderFor(Vincent, Task("Melk"));

        // The assistant answered something before the reminder came
        Reply("ok", lastReplyAt: SentAt.AddMinutes(-30)).Should().Be("✅ Afgevinkt: Melk");
    }

    // ---- a restart

    [Fact]
    public void TheReminderSurvivesARestart()
    {
        ReminderFor(Vincent, Task("Melk"), Task("Brood"));

        var restarted = new TodoReplyHandler(_ctx.HaContext, new DataRepository(_storagePath, Substitute.For<ILogger>()));

        restarted.Handle(Vincent, "2", SentAt.AddHours(1), null).Should().Be("✅ Afgevinkt: 2. Brood\n\nNog open:\n1. Melk");
    }
}
