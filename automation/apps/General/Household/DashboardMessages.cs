using System.Reactive.Concurrency;
using System.Text.Json;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.Messages;
using Microsoft.Extensions.Options;

namespace Automation.apps.General.Household;

/// <summary>
/// Manages dashboard messages and spoken home announcements from both the dashboard helpers
/// and <see cref="IDashboardMessageService"/> (used by WhatsApp as well):
/// <list type="bullet">
/// <item>Publishes up to <see cref="MaxActiveSlots"/> active messages on <c>sensor.dashboard_bericht_1..5</c>
/// and full recent history on <c>sensor.dashboard_berichten_geschiedenis</c>.</item>
/// <item>Handles the dashboard forms (<c>#bericht</c>, <c>#omroep</c>) and "Gelezen" dismissal.</item>
/// <item>Expires messages automatically at their end time (or at midnight when none was set).</item>
/// </list>
/// </summary>
[NetDaemonApp(Id = nameof(DashboardMessages))]
public class DashboardMessages : BaseApp
{
    public const int MaxActiveSlots = 5;
    public const string HistorySensor = "sensor.dashboard_berichten_geschiedenis";

    public const string BerichtTekstHelper = "input_text.bericht_voor_dashboard";
    public const string BerichtVoorHelper = "input_select.bericht_voor_wie";
    public const string BerichtDuurHelper = "input_select.hoe_lang_tonen";
    public const string BerichtAfzenderHelper = "input_text.bericht_afzender";
    public const string BerichtVersturenButton = "input_button.bericht_op_dashboard_zetten";
    public const string BerichtGelezenHelper = "input_text.bericht_gelezen_id";

    public const string OmroepTekstHelper = "input_text.omroeptekst";
    public const string OmroepRuimteHelper = "input_select.omroep_ruimte";
    public const string OmroepAfzenderHelper = "input_text.omroep_afzender";
    public const string OmroepVersturenButton = "input_button.omroepen";

    private static readonly TimeSpan ButtonDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ExpiryCheckInterval = TimeSpan.FromMinutes(1);

    private readonly IEntityManager _entityManager;
    private readonly IDashboardMessageService _service;

    public DashboardMessages(
        IHaContext ha,
        ILogger<DashboardMessages> logger,
        INotify notify,
        IScheduler scheduler,
        IOptions<AppConfig> config,
        IEntityManager entityManager,
        IDashboardMessageService service)
        : base(ha, logger, notify, scheduler, config)
    {
        _entityManager = entityManager;
        _service = service;
        _service.Changed += PublishAll;

        InitializeEntitiesAndPublishAsync().FireAndForget(Logger);

        Scheduler.SchedulePeriodic(ExpiryCheckInterval, () => _service.ExpireDueMessages(Scheduler.Now));

        new Entity(HaContext, BerichtVersturenButton).StateChanges()
            .Subscribe(x =>
            {
                var userId = x.New?.Context?.UserId;
                Scheduler.Schedule(ButtonDelay, () => HandleDashboardSubmit(userId));
            });

        new Entity(HaContext, BerichtGelezenHelper).StateChanges()
            .Subscribe(x => HandleMarkAsRead(x.New?.State, x.New?.Context?.UserId));

        new Entity(HaContext, OmroepVersturenButton).StateChanges()
            .Subscribe(x =>
            {
                var userId = x.New?.Context?.UserId;
                Scheduler.Schedule(ButtonDelay, () => HandleAnnouncementSubmit(userId));
            });
    }

    public static string SlotSensor(int slot) => $"sensor.dashboard_bericht_{slot}";

    private async Task InitializeEntitiesAndPublishAsync()
    {
        for (int i = 1; i <= MaxActiveSlots; i++)
        {
            await _entityManager.CreateAsync(SlotSensor(i), new EntityCreationOptions
            {
                Name = $"Dashboard bericht {i}",
                Icon = "mdi:message-text-outline"
            });
        }

        await _entityManager.CreateAsync(HistorySensor, new EntityCreationOptions
        {
            Name = "Dashboard berichten geschiedenis",
            Icon = "mdi:message-text-clock-outline"
        });

        SyncSelectOptions();
        _service.ExpireDueMessages(Scheduler.Now);
        PublishAll();
    }

    private void SyncSelectOptions()
    {
        SyncOptions(BerichtVoorHelper, DashboardMessageRecipients.All);
        SyncOptions(BerichtDuurHelper, DashboardMessagePlanner.DurationOptions);
        SyncOptions(OmroepRuimteHelper, DashboardMessagePlanner.Rooms.Select(r => r.Name).ToArray());
    }

    private void SyncOptions(string entityId, IReadOnlyList<string> expected)
    {
        try
        {
            var current = new List<string>();
            if (HaContext.GetState(entityId)?.AttributesJson is { } attributes &&
                attributes.TryGetProperty("options", out var existing) && existing.ValueKind == JsonValueKind.Array)
                current = [.. existing.EnumerateArray().Select(x => x.GetString() ?? "")];

            if (current.SequenceEqual(expected)) return;
            HaContext.CallService("input_select", "set_options", ServiceTarget.FromEntity(entityId), new { options = expected });
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Could not sync options for {EntityId}", entityId);
        }
    }

    private void HandleDashboardSubmit(string? buttonUserId)
    {
        try
        {
            var text = ReadText(BerichtTekstHelper);
            if (string.IsNullOrEmpty(text))
            {
                Logger.LogDebug("Dashboard message submit pressed without text, ignoring");
                return;
            }

            var recipient = HaContext.GetState(BerichtVoorHelper)?.State;
            var duration = HaContext.GetState(BerichtDuurHelper)?.State;
            var textUserId = HaContext.GetState(BerichtTekstHelper)?.Context?.UserId;
            var fallbackSender = ReadText(BerichtAfzenderHelper);
            var sender = DashboardMessagePlanner.ResolveUserName(buttonUserId ?? textUserId, fallbackSender);

            _service.PostMessage(sender, text, recipient, duration, Scheduler.Now);

            SetText(BerichtTekstHelper, "");
            SetText(BerichtAfzenderHelper, "");
            SelectOption(BerichtVoorHelper, DashboardMessageRecipients.General);
            SelectOption(BerichtDuurHelper, DashboardMessagePlanner.DefaultDurationLabel);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to handle dashboard message submission");
        }
    }

    private void HandleMarkAsRead(string? rawValue, string? contextUserId)
    {
        try
        {
            var value = rawValue?.Trim();
            if (string.IsNullOrEmpty(value) || value is "unknown" or "unavailable")
                return;

            var parts = value.Split('|', 2);
            var id = parts[0].Trim();
            var fallbackReader = parts.Length > 1 ? parts[1].Trim() : null;
            var reader = DashboardMessagePlanner.ResolveUserName(contextUserId, fallbackReader);

            _service.MarkAsRead(id, reader, Scheduler.Now);
            SetText(BerichtGelezenHelper, "");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to handle dashboard message dismissal");
        }
    }

    private void HandleAnnouncementSubmit(string? buttonUserId)
    {
        try
        {
            var text = ReadText(OmroepTekstHelper);
            if (string.IsNullOrEmpty(text))
            {
                Logger.LogDebug("Announcement submit pressed without text, ignoring");
                return;
            }

            var room = HaContext.GetState(OmroepRuimteHelper)?.State;
            var textUserId = HaContext.GetState(OmroepTekstHelper)?.Context?.UserId;
            var fallbackSender = ReadText(OmroepAfzenderHelper);
            var sender = DashboardMessagePlanner.ResolveUserName(buttonUserId ?? textUserId, fallbackSender);

            _service.Announce(sender, text, room);

            SetText(OmroepTekstHelper, "");
            SetText(OmroepAfzenderHelper, "");
            SelectOption(OmroepRuimteHelper, DashboardMessagePlanner.WholeHouseRoomName);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to handle spoken announcement submission");
        }
    }

    public void PublishAll()
    {
        var now = Scheduler.Now;
        var active = _service.GetActiveMessages(now);
        var history = _service.GetHistory(now);

        for (int i = 1; i <= MaxActiveSlots; i++)
        {
            var item = i <= active.Count ? active[i - 1] : null;
            if (item is null)
            {
                _entityManager.SetState(SlotSensor(i), "leeg", new
                {
                    bericht_id = "",
                    tekst = "",
                    afzender = "",
                    voor_wie = "",
                    aangemaakt = "",
                    aangemaakt_tekst = "",
                    verloopt_op = "",
                    verloopt_tekst = "",
                    kleur = "56, 189, 248",
                    icoon = "mdi:message-text-outline"
                });
                continue;
            }

            var (color, icon) = DashboardMessagePlanner.AccentForRecipient(item.Recipient);
            _entityManager.SetState(SlotSensor(i), DashboardMessageStatuses.Active, new
            {
                bericht_id = item.Id,
                tekst = item.Text,
                afzender = item.Sender,
                voor_wie = item.Recipient,
                aangemaakt = item.CreatedAt.ToString("o"),
                aangemaakt_tekst = DashboardMessagePlanner.FormatTimestampShort(item.CreatedAt, now),
                verloopt_op = item.ExpiresAt.ToString("o"),
                verloopt_tekst = DashboardMessagePlanner.FormatTimestampShort(item.ExpiresAt, now),
                kleur = color,
                icoon = icon
            });
        }

        _entityManager.SetState(HistorySensor, history.Count, new
        {
            actief = active.Count,
            totaal = history.Count,
            berichten = history.Select(item => new
            {
                id = item.Id,
                tekst = item.Text,
                afzender = item.Sender,
                voor_wie = item.Recipient,
                aangemaakt = item.CreatedAt.ToString("o"),
                aangemaakt_tekst = DashboardMessagePlanner.FormatTimestampShort(item.CreatedAt, now),
                verloopt_op = item.ExpiresAt.ToString("o"),
                verloopt_tekst = DashboardMessagePlanner.FormatTimestampShort(item.ExpiresAt, now),
                status = item.Status,
                gelezen_op = item.ReadAt?.ToString("o") ?? "",
                gelezen_tekst = item.ReadAt is { } readAt ? DashboardMessagePlanner.FormatTimestampShort(readAt, now) : "",
                gelezen_door = item.ReadBy ?? ""
            }).ToArray()
        });
    }

    private string? ReadText(string entityId)
    {
        var value = HaContext.GetState(entityId)?.State?.Trim();
        return string.IsNullOrEmpty(value) || value is "unknown" or "unavailable" ? null : value;
    }

    private void SetText(string entityId, string value) =>
        HaContext.CallService("input_text", "set_value", ServiceTarget.FromEntity(entityId), new { value });

    private void SelectOption(string entityId, string option) =>
        HaContext.CallService("input_select", "select_option", ServiceTarget.FromEntity(entityId), new { option });

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _service.Changed -= PublishAll;
        base.Dispose(disposing);
    }
}
