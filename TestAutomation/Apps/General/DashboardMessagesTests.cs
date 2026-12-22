using System.Reactive.Subjects;
using Automation.apps.General.Household;
using Automation.Configuration;
using Automation.Core;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Messages;
using Automation.Repository;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetDaemon.Client.HomeAssistant.Model;
using NetDaemon.HassModel.Entities;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class DashboardMessagesTests : IDisposable
{
    private readonly AppTestContext _ctx = AppTestContext.NewWithScheduler();
    private readonly string _storagePath = Path.Combine(Path.GetTempPath(), $"DashboardMessagesTests_{Guid.NewGuid():N}");
    private readonly IDataRepository _storage;
    private readonly IEntityManager _entityManager = Substitute.For<IEntityManager>();
    private readonly DashboardMessageService _service;

    public DashboardMessagesTests()
    {
        Directory.CreateDirectory(_storagePath);
        _storage = new DataRepository(_storagePath, Substitute.For<ILogger>());
        _service = new DashboardMessageService(_ctx.HaContext, _storage, Substitute.For<ILogger<DashboardMessageService>>());
    }

    public void Dispose() => Directory.Delete(_storagePath, recursive: true);

    private void CreateApp()
    {
        var config = Options.Create(new AppConfig());
        _ctx.InitApp<DashboardMessages>(config, _entityManager, _service);
    }

    [Fact]
    public void PostMessage_DefaultsToMidnightAndShowsInSlotAndHistory()
    {
        var start = new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.FromHours(1));
        _ctx.Scheduler.AdvanceTo(start.UtcTicks);
        CreateApp();

        var result = _service.PostMessage("Vincent", "De loodgieter komt om 16:00", "Carleen", null, _ctx.Scheduler.Now);

        result.Success.Should().BeTrue();
        result.Message!.ExpiresAt.Hour.Should().Be(0);
        result.Message.ExpiresAt.Day.Should().Be(22);
        _service.GetActiveMessages(_ctx.Scheduler.Now).Should().ContainSingle(m => m.Text == "De loodgieter komt om 16:00" && m.Sender == "Vincent" && m.Recipient == "Carleen");
        _entityManager.Received().SetState("sensor.dashboard_bericht_1", "actief", Arg.Any<object?>());
        _entityManager.Received().SetState(DashboardMessages.HistorySensor, 1, Arg.Any<object?>());
    }

    [Fact]
    public void Message_ExpiresAtMidnight_AndStaysInHistoryAsExpired()
    {
        var start = new DateTimeOffset(2026, 12, 21, 22, 0, 0, TimeSpan.FromHours(1));
        _ctx.Scheduler.AdvanceTo(start.UtcTicks);
        CreateApp();
        var result = _service.PostMessage("Carleen", "Vuilnis buiten gezet", null, null, _ctx.Scheduler.Now);
        result.Success.Should().BeTrue();

        _ctx.AdvanceTimeBy(TimeSpan.FromHours(2).Ticks);

        _service.GetActiveMessages(_ctx.Scheduler.Now).Should().BeEmpty();
        _service.GetHistory(_ctx.Scheduler.Now).Should().ContainSingle(m =>
            m.Id == result.Message!.Id && m.Status == DashboardMessageStatuses.Expired);
        _entityManager.Received().SetState("sensor.dashboard_bericht_1", "leeg", Arg.Any<object?>());
    }

    [Fact]
    public void MarkAsRead_RemovesFromDashboardAndKeepsInHistory()
    {
        var start = new DateTimeOffset(2026, 12, 21, 14, 0, 0, TimeSpan.FromHours(1));
        _ctx.Scheduler.AdvanceTo(start.UtcTicks);
        CreateApp();
        var result = _service.PostMessage("Vincent", "Sleutel ligt in de hal", "Carleen", "4 uur", _ctx.Scheduler.Now);

        _ctx.HaContextMock.StateChangeSubject.OnNext(new StateChange(
            new Entity(_ctx.HaContext, DashboardMessages.BerichtGelezenHelper),
            new EntityState { State = "" },
            new EntityState
            {
                State = result.Message!.Id,
                Context = new() { UserId = DashboardMessagePlanner.CarleenUserId }
            }));
        _ctx.HaContextMock.ProcessPendingOperations();

        _service.GetActiveMessages(_ctx.Scheduler.Now).Should().BeEmpty();
        var archived = _service.GetHistory(_ctx.Scheduler.Now).Should().ContainSingle().Subject;
        archived.Status.Should().Be(DashboardMessageStatuses.Read);
        archived.ReadBy.Should().Be("Carleen");
        _entityManager.Received().SetState("sensor.dashboard_bericht_1", "leeg", Arg.Any<object?>());
    }

    [Fact]
    public void DashboardFormSubmit_PostsMessageWithAuthenticatedUserAsSender()
    {
        var start = new DateTimeOffset(2026, 12, 21, 14, 0, 0, TimeSpan.FromHours(1));
        _ctx.Scheduler.AdvanceTo(start.UtcTicks);
        CreateApp();
        _ctx.WithEntityState(DashboardMessages.BerichtTekstHelper, "Boodschappen staan in de koelkast");
        _ctx.WithEntityState(DashboardMessages.BerichtVoorHelper, "Carleen");
        _ctx.WithEntityState(DashboardMessages.BerichtDuurHelper, "2 uur");

        _ctx.HaContextMock.StateChangeSubject.OnNext(new StateChange(
            new Entity(_ctx.HaContext, DashboardMessages.BerichtVersturenButton),
            new EntityState { State = "2026-12-21T13:00:00+00:00" },
            new EntityState
            {
                State = "2026-12-21T13:01:00+00:00",
                Context = new() { UserId = DashboardMessagePlanner.VincentUserId }
            }));
        _ctx.AdvanceTimeBy(TimeSpan.FromSeconds(1).Ticks);

        var active = _service.GetActiveMessages(_ctx.Scheduler.Now).Should().ContainSingle().Subject;
        active.Sender.Should().Be("Vincent");
        active.Recipient.Should().Be("Carleen");
        active.Text.Should().Be("Boodschappen staan in de koelkast");
        active.ExpiresAt.Should().BeCloseTo(_ctx.Scheduler.Now.AddHours(2), TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Announce_UsesWholeHouseByDefault_AndRespectsRoomChoiceAndSleepMode()
    {
        CreateApp();
        _ctx.WithEntityState("input_boolean.sleepingvincent", "off");
        _ctx.WithEntityState("input_boolean.sleepingcarleen", "off");

        var wholeHouse = _service.Announce("Vincent", "Het eten is klaar", null);
        wholeHouse.Success.Should().BeTrue();
        wholeHouse.SpeakerEntityId.Should().Be("media_player.hele_huis");
        _ctx.HaContext.Received(1).CallService("tts", "cloud_say", null,
            Arg.Is<object>(d => d.ToString()!.Contains("media_player.hele_huis") && d.ToString()!.Contains("Vincent zegt: Het eten is klaar")));

        var kitchen = _service.Announce("Carleen", "Koffie staat klaar", "Keuken");
        kitchen.Success.Should().BeTrue();
        kitchen.SpeakerEntityId.Should().Be("media_player.keuken_speaker_cast");

        _ctx.WithEntityState("input_boolean.sleepingcarleen", "on");
        var blocked = _service.Announce("Vincent", "Wakker worden", "Hele huis");
        blocked.Success.Should().BeFalse();
        blocked.Error.Should().Be("Er slaapt iemand");
    }
}
