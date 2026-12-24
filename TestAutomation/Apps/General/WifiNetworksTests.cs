using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Automation.apps.General.System;
using Automation.Configuration;
using Automation.Helpers;
using Automation.Interfaces;
using Automation.Models.System;
using Automation.Repository;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetDaemon.Client;
using NSubstitute;
using TestAutomation.Helpers;
using Xunit;

namespace TestAutomation.Apps.General;

public class WifiNetworksTests : IDisposable
{
    private readonly AppTestContext _ctx = AppTestContext.NewWithScheduler();
    private readonly IHomeAssistantRunner _runner = Substitute.For<IHomeAssistantRunner>();
    private readonly IHomeAssistantConnection _connection = Substitute.For<IHomeAssistantConnection>();
    private readonly IEntityManager _entityManager = Substitute.For<IEntityManager>();
    private readonly IHttpClientFactory _httpFactory = Substitute.For<IHttpClientFactory>();
    private readonly string _storagePath = Path.Combine(Path.GetTempPath(), $"WifiNetworksTests_{Guid.NewGuid():N}");
    private readonly IDataRepository _storage;

    private readonly List<string> _requestedUrls = [];
    private Func<HttpRequestMessage, HttpResponseMessage> _responder = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

    public WifiNetworksTests()
    {
        Directory.CreateDirectory(_storagePath);
        _storage = new DataRepository(_storagePath, Substitute.For<ILogger>());
        _entityManager.EntityExists(WifiNetworks.SensorId).Returns(true);
        _runner.CurrentConnection.Returns(_connection);
        _httpFactory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new StubHandler(req =>
        {
            _requestedUrls.Add(req.RequestUri!.ToString());
            return _responder(req);
        })));
    }

    public void Dispose()
    {
        _ctx.Dispose();
        Directory.Delete(_storagePath, recursive: true);
    }

    private WifiNetworks CreateApp(AppConfig? config = null, HomeAssistantConnectionOptions? haConn = null) =>
        _ctx.InitApp<WifiNetworks>(
            Options.Create(config ?? new AppConfig { BaseUrlHomeAssistant = "http://192.168.50.189:8123" }),
            _httpFactory,
            _runner,
            _storage,
            _entityManager,
            Options.Create(haConn ?? new HomeAssistantConnectionOptions { Host = "192.168.50.189", Port = 8123, Ssl = false }));

    private void SetupSupervisorAddon(string slug = "local_asusrouter_ui", string ip = "172.30.33.12", int port = 8099, string? ingressEntry = null)
    {
        _connection.SendCommandAndReturnResponseAsync<SupervisorApiCommand, JsonElement>(
                Arg.Is<SupervisorApiCommand>(c => c.Endpoint == "/addons"), Arg.Any<CancellationToken>())
            .Returns(JsonSerializer.SerializeToElement(new
            {
                addons = new[]
                {
                    new { slug, name = "ASUS Router Studio", state = "started" }
                }
            }));

        _connection.SendCommandAndReturnResponseAsync<SupervisorApiCommand, JsonElement>(
                Arg.Is<SupervisorApiCommand>(c => c.Endpoint == $"/addons/{slug}/info"), Arg.Any<CancellationToken>())
            .Returns(JsonSerializer.SerializeToElement(new
            {
                slug,
                name = "ASUS Router Studio",
                state = "started",
                hostname = slug.Replace('_', '-'),
                ip_address = ip,
                ingress_port = port,
                ingress_entry = ingressEntry
            }));

        _connection.SendCommandAndReturnResponseAsync<SupervisorApiCommand, JsonElement>(
                Arg.Is<SupervisorApiCommand>(c => c.Endpoint == "/ingress/session"), Arg.Any<CancellationToken>())
            .Returns(JsonSerializer.SerializeToElement(new { session = "test-ingress-session" }));
    }

    private JsonElement? LastPublishedAttributes()
    {
        var call = _entityManager.ReceivedCalls()
            .LastOrDefault(c => c.GetMethodInfo().Name == nameof(IEntityManager.SetState));
        return call is null ? null : JsonSerializer.SerializeToElement(call.GetArguments()[2]);
    }

    private string? LastPublishedState() =>
        _entityManager.ReceivedCalls()
            .LastOrDefault(c => c.GetMethodInfo().Name == nameof(IEntityManager.SetState))
            ?.GetArguments()[1] as string;

    [Fact]
    public void SelectTargetNetworks_GroupsDualBandKraaiennestAndIncludesBeunhazen_ExcludesIot()
    {
        var wlans = new List<RouterStudioWlan>
        {
            new() { Id = "wl0", Band = "2.4GHz", Ssid = "Het Kraaiennest", Enabled = true, IsGuest = false, Password = "secret", ClientsCount = 19, AuthMode = "WPA2-Personal" },
            new() { Id = "wl1", Band = "5GHz", Ssid = "Het Kraaiennest", Enabled = true, IsGuest = false, Password = "secret", ClientsCount = 19, AuthMode = "WPA2-Personal" },
            new() { Id = "g_wl0.1", Band = "2.4GHz", Ssid = "Het Kraaiennest IOT", Enabled = true, IsGuest = true, Password = "iotpass", ClientsCount = 4 },
            new() { Id = "g_wl0.2", Band = "2.4GHz", Ssid = "Beunhazen", Enabled = true, IsGuest = true, Password = "guestpass", ClientsCount = 2, AuthMode = "WPA2-Personal" }
        };

        var result = WifiNetworkSelector.SelectTargetNetworks(wlans);

        result.Should().HaveCount(2);
        result[0].Naam.Should().Be("Het Kraaiennest");
        result[0].Wachtwoord.Should().Be("secret");
        result[0].Banden.Should().Equal("2.4GHz", "5GHz");
        result[0].Apparaten.Should().Be(19);
        result[0].Gast.Should().BeFalse();

        result[1].Naam.Should().Be("Beunhazen");
        result[1].Wachtwoord.Should().Be("guestpass");
        result[1].Gast.Should().BeTrue();
        result[1].QrType.Should().Be("WPA");
    }

    [Fact]
    public void SelectTargetNetworks_SeparatesBandsWhenPasswordsDiffer()
    {
        var wlans = new List<RouterStudioWlan>
        {
            new() { Id = "wl0", Band = "2.4GHz", Ssid = "Het Kraaiennest", Enabled = true, Password = "pw2" },
            new() { Id = "wl1", Band = "5GHz", Ssid = "Het Kraaiennest", Enabled = true, Password = "pw5" }
        };

        var result = WifiNetworkSelector.SelectTargetNetworks(wlans);

        result.Should().HaveCount(2);
        result[0].Naam.Should().Be("Het Kraaiennest (2.4GHz)");
        result[1].Naam.Should().Be("Het Kraaiennest (5GHz)");
    }

    [Fact]
    public void BuildCandidateBaseUrls_CombinesSupervisorAndFallbackUrlsWithoutDuplicates()
    {
        var info = new SupervisorAddonInfo("abc_asusrouter_ui", "ASUS Router Studio", "started", "abc_asusrouter_ui", "172.30.33.7", 8099);

        var urls = WifiNetworkSelector.BuildCandidateBaseUrls(null, info, "http://192.168.50.189:8123");

        urls.Should().ContainInOrder(
            "http://172.30.33.7:8099",
            "http://abc_asusrouter_ui:8099",
            "http://abc-asusrouter-ui:8099",
            "http://192.168.50.189:8099");
    }

    [Fact]
    public async Task RefreshAsync_FetchesLiveNetworksFromSupervisorDiscoveredAddon()
    {
        SetupSupervisorAddon();
        _responder = req =>
        {
            if (req.RequestUri!.ToString().StartsWith("http://172.30.33.12:8099/api/snapshot"))
            {
                return JsonResponse(new
                {
                    connection = new { mode = "live", connected = true, last_updated = "2026-12-15T15:20:00Z" },
                    wlans = new[]
                    {
                        new { id = "wl0", band = "2.4GHz", slot = 0, ssid = "Het Kraaiennest", enabled = true, is_guest = false, hidden = false, auth_mode = "WPA2-Personal", password = "live-password-1", clients_count = 12 },
                        new { id = "wl1", band = "5GHz", slot = 0, ssid = "Het Kraaiennest", enabled = true, is_guest = false, hidden = false, auth_mode = "WPA2-Personal", password = "live-password-1", clients_count = 12 },
                        new { id = "g_wl0.2", band = "2.4GHz", slot = 2, ssid = "Beunhazen", enabled = true, is_guest = true, hidden = false, auth_mode = "WPA2-Personal", password = "live-guest-pw", clients_count = 1 }
                    }
                });
            }
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        };

        var app = CreateApp(
            config: new AppConfig { BaseUrlHomeAssistant = "https://example.ui.nabu.casa" },
            haConn: new HomeAssistantConnectionOptions { Host = "192.168.50.189", Port = 8123, Ssl = false });
        await app.RefreshAsync();

        LastPublishedState().Should().Be("beschikbaar");
        var attrs = LastPublishedAttributes()!.Value;
        var netwerken = attrs.GetProperty("netwerken");
        netwerken.GetArrayLength().Should().Be(2);
        netwerken[0].GetProperty("ssid").GetString().Should().Be("Het Kraaiennest");
        netwerken[0].GetProperty("wachtwoord").GetString().Should().Be("live-password-1");
        netwerken[1].GetProperty("ssid").GetString().Should().Be("Beunhazen");
        netwerken[1].GetProperty("wachtwoord").GetString().Should().Be("live-guest-pw");
    }

    [Fact]
    public async Task RefreshAsync_UsesIngressSessionWhenIngressEntryIsPresent()
    {
        SetupSupervisorAddon(ingressEntry: "/api/hassio_ingress/token123");
        string? seenCookie = null;
        _responder = req =>
        {
            if (req.RequestUri!.ToString() == "http://192.168.50.189:8123/api/hassio_ingress/token123/api/snapshot")
            {
                seenCookie = req.Headers.TryGetValues("Cookie", out var vals) ? string.Join(";", vals) : null;
                return JsonResponse(new
                {
                    wlans = new[]
                    {
                        new { id = "wl0", band = "2.4GHz", ssid = "Het Kraaiennest", enabled = true, is_guest = false, password = "ing-pw" },
                        new { id = "g_wl0.1", band = "2.4GHz", ssid = "Beunhazen", enabled = true, is_guest = true, password = "guest-pw" }
                    }
                });
            }
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        };

        var app = CreateApp(
            config: new AppConfig { BaseUrlHomeAssistant = "https://example.ui.nabu.casa" },
            haConn: new HomeAssistantConnectionOptions { Host = "192.168.50.189", Port = 8123, Ssl = false });
        await app.RefreshAsync();

        seenCookie.Should().Contain("ingress_session=test-ingress-session");
        LastPublishedState().Should().Be("beschikbaar");
    }

    [Fact]
    public async Task RefreshButtonPress_ForcesRouterSnapshotRefresh()
    {
        SetupSupervisorAddon();
        _responder = _ => JsonResponse(new
        {
            wlans = new[]
            {
                new { id = "wl0", band = "2.4GHz", ssid = "Het Kraaiennest", enabled = true, is_guest = false, password = "pw1" },
                new { id = "g_wl0.2", band = "2.4GHz", ssid = "Beunhazen", enabled = true, is_guest = true, password = "pw2" }
            }
        });

        var app = CreateApp(
            config: new AppConfig { BaseUrlHomeAssistant = "https://example.ui.nabu.casa" },
            haConn: new HomeAssistantConnectionOptions { Host = "192.168.50.189", Port = 8123, Ssl = false });
        await app.RefreshAsync();
        _requestedUrls.Clear();

        _ctx.ChangeStateFor(WifiNetworks.RefreshButton).FromState("unknown").ToState("2026-12-15T15:25:00+01:00");
        _ctx.AdvanceTimeBy(1);
        await Task.Delay(100);

        _requestedUrls.Should().Contain(u => u.EndsWith("/api/snapshot"));
    }

    [Fact]
    public async Task WhenAddonIsUnavailable_CachedNetworksRemainAvailableWithErrorNote()
    {
        _storage.Save("WifiNetworks", new List<DashboardWifiNetwork>
        {
            new("het-kraaiennest", "Het Kraaiennest", "Het Kraaiennest", "cached-pw", "WPA2", "WPA", false, true, false, ["2.4GHz"], 5)
        });
        _responder = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        var app = CreateApp(new AppConfig { RouterStudioUrl = "http://127.0.0.1:8099" });
        await app.RefreshAsync();

        LastPublishedState().Should().Be("beschikbaar");
        var attrs = LastPublishedAttributes()!.Value;
        attrs.GetProperty("netwerken")[0].GetProperty("wachtwoord").GetString().Should().Be("cached-pw");
        attrs.GetProperty("fout").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task WhenRequestTimesOut_ReportsTimeoutInsteadOfTaskCanceled()
    {
        _responder = _ => throw new TaskCanceledException("A task was canceled.");

        var app = CreateApp(new AppConfig { RouterStudioUrl = "http://127.0.0.1:8099" });
        await app.RefreshAsync();

        LastPublishedState().Should().Be("niet_beschikbaar");
        var attrs = LastPublishedAttributes()!.Value;
        attrs.GetProperty("fout").GetString().Should().StartWith("Time-out na 10s bij ");
    }

    private static HttpResponseMessage JsonResponse(object payload) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
