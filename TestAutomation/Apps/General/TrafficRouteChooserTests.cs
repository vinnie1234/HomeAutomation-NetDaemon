using Automation.Helpers;
using Automation.Models.Persons;
using Automation.Models.Traffic;
using FluentAssertions;
using Xunit;

namespace TestAutomation.Apps.General;

public class TrafficRouteChooserTests
{
    // The places of the real routes
    private static readonly GeoPoint Home = new(52.02806614910843, 5.527743101119995);
    private static readonly GeoPoint Office = new(52.06335780332876, 5.087598131111273);
    private static readonly GeoPoint CarleenPlace = new(51.83801824792689, 5.860272645950317);
    private static readonly GeoPoint NijmegenStation = new(51.8428683321645, 5.853097339288098);

    private static TrafficRoute Route(string prefix, bool transit, string from, string to, GeoPoint? origin, CommuteDirection? direction = null) =>
        new(prefix, transit, $"{from} -> {to}", from, to, direction, origin);

    private static readonly TrafficRoute HomeToOfficeCar = Route("anwb_huis_werk", false, "Huis", "Werk", Home, CommuteDirection.ToWork);
    private static readonly TrafficRoute OfficeToHomeCar = Route("anwb_werk_huis", false, "Werk", "Huis", Office, CommuteDirection.ToHome);

    private static readonly TrafficRoute HomeToCarleenCar = Route("anwb_thuis_carleen", false, "Thuis", "Carleen", Home);
    private static readonly TrafficRoute HomeToCarleenOv = Route("ov_thuis_carleen", true, "Thuis", "Carleen", Home);
    private static readonly TrafficRoute CarleenToHomeCar = Route("anwb_carleen_thuis", false, "Carleen", "Thuis", CarleenPlace);
    private static readonly TrafficRoute CarleenToHomeOv = Route("ov_carleen_thuis", true, "Carleen", "Thuis", CarleenPlace);
    private static readonly TrafficRoute HomeToHockeyCar = Route("anwb_thuis_hockey", false, "Thuis", "Hockey", Home);
    private static readonly TrafficRoute HomeToOfficeOv = Route("ov_thuis_werk", true, "Thuis", "Werk", null, CommuteDirection.ToWork);

    private static readonly List<TrafficRoute> VincentRoutes = [HomeToOfficeCar, OfficeToHomeCar];
    private static readonly List<TrafficRoute> CarleenRoutes = [HomeToCarleenCar, HomeToCarleenOv, CarleenToHomeCar, CarleenToHomeOv, HomeToHockeyCar];

    private static TrafficSituation Situation(GeoPoint? position = null, bool atHome = false, bool atOffice = false, bool officeDay = false, bool transit = false, string? other = null) =>
        new(position, atHome, atOffice, officeDay, transit, other);

    private static TrafficRequest Request(AssistantPerson? subject = null, CommuteDirection? direction = null, TrafficMode mode = TrafficMode.Default, string? route = null, bool show = false)
    {
        var who = subject ?? AssistantPeople.Vincent;
        return new TrafficRequest(who, who, direction, mode, route, show);
    }

    private static string[] Prefixes(RouteChoice choice) => [.. choice.Routes.Select(r => r.Prefix)];

    // ---- Vincent: where he is decides

    [Fact]
    public void Vincent_AtTheOffice_GetsTheWayHome()
    {
        var choice = TrafficRouteChooser.Choose(VincentRoutes, Situation(Office, atOffice: true, officeDay: true), Request());

        Prefixes(choice).Should().Equal("anwb_werk_huis");
        choice.Question.Should().BeNull();
    }

    [Fact]
    public void Vincent_AtHome_OnAnOfficeDay_GetsTheWayToTheOffice()
    {
        var choice = TrafficRouteChooser.Choose(VincentRoutes, Situation(Home, atHome: true, officeDay: true), Request());

        Prefixes(choice).Should().Equal("anwb_huis_werk");
    }

    [Fact]
    public void Vincent_AtHome_OnAFreeDay_StillGetsTheOneRouteThatStartsThere()
    {
        var choice = TrafficRouteChooser.Choose(VincentRoutes, Situation(Home, atHome: true, officeDay: false), Request());

        Prefixes(choice).Should().Equal("anwb_huis_werk");
    }

    [Fact]
    public void WhenTheGpsIsMissing_TheNamesOfTheStartAreUsed()
    {
        var choice = TrafficRouteChooser.Choose(VincentRoutes, Situation(position: null, atOffice: true), Request());

        Prefixes(choice).Should().Equal("anwb_werk_huis");
    }

    [Fact]
    public void ADirectionThatWasSaid_BeatsWhereHeIs()
    {
        var choice = TrafficRouteChooser.Choose(VincentRoutes, Situation(Home, atHome: true, officeDay: true), Request(direction: CommuteDirection.ToHome));

        Prefixes(choice).Should().Equal("anwb_werk_huis");
    }

    [Fact]
    public void ADirectionWithoutARoute_IsSaid_AndTheRoutesAreListed()
    {
        var choice = TrafficRouteChooser.Choose([HomeToCarleenCar], Situation(Home, atHome: true), Request(AssistantPeople.Carleen, CommuteDirection.ToWork));

        choice.Routes.Should().BeEmpty();
        choice.Question.Should().Contain("Ik heb geen route naar kantoor").And.Contain("Thuis -> Carleen");
    }

    // ---- the way: car or public transport

    [Fact]
    public void WithoutAWaySaid_TheWayOfTheDayDecides()
    {
        var car = TrafficRouteChooser.Choose(CarleenRoutes, Situation(NijmegenStation, transit: false), Request(AssistantPeople.Carleen));
        var transit = TrafficRouteChooser.Choose(CarleenRoutes, Situation(NijmegenStation, transit: true), Request(AssistantPeople.Carleen));

        Prefixes(car).Should().Equal("anwb_carleen_thuis");
        Prefixes(transit).Should().Equal("ov_carleen_thuis");
    }

    [Theory]
    [InlineData(TrafficMode.Car, "anwb_carleen_thuis")]
    [InlineData(TrafficMode.Transit, "ov_carleen_thuis")]
    [InlineData(TrafficMode.Both, "anwb_carleen_thuis,ov_carleen_thuis")]
    public void AWaySaid_BeatsTheWayOfTheDay(TrafficMode mode, string expected)
    {
        var choice = TrafficRouteChooser.Choose(CarleenRoutes, Situation(NijmegenStation, transit: mode == TrafficMode.Car), Request(AssistantPeople.Carleen, mode: mode));

        Prefixes(choice).Should().Equal(expected.Split(','));
    }

    [Fact]
    public void ACarWish_WithoutACarRoute_GetsTheTransitRoute_WithANote()
    {
        var choice = TrafficRouteChooser.Choose([HomeToOfficeOv], Situation(Home, atHome: true), Request(AssistantPeople.Carleen, mode: TrafficMode.Car));

        Prefixes(choice).Should().Equal("ov_thuis_werk");
        choice.Note.Should().Contain("geen autoroute");
    }

    [Fact]
    public void ATransitWish_WithoutATransitRoute_GetsTheCarRoute_WithANote()
    {
        var choice = TrafficRouteChooser.Choose(VincentRoutes, Situation(Office, atOffice: true), Request(mode: TrafficMode.Transit));

        Prefixes(choice).Should().Equal("anwb_werk_huis");
        choice.Note.Should().Contain("geen OV-route");
    }

    [Fact]
    public void ATripWithOnlyOneKind_GetsThatKind_WhateverTheDayPrefers()
    {
        var choice = TrafficRouteChooser.Choose(VincentRoutes, Situation(Office, atOffice: true, transit: true), Request());

        Prefixes(choice).Should().Equal("anwb_werk_huis");
    }

    // ---- Carleen: at home or at Nijmegen station

    [Fact]
    public void Carleen_AtTheStation_GetsTheWayHome()
    {
        var choice = TrafficRouteChooser.Choose(CarleenRoutes, Situation(NijmegenStation, transit: true), Request(AssistantPeople.Carleen));

        Prefixes(choice).Should().Equal("ov_carleen_thuis");
    }

    [Fact]
    public void Carleen_AtHome_GetsTheWayToWhereVincentIs_WhenThereIsOne()
    {
        // Vincent is at work: of the three routes from home the one to the work is the way "to me"
        var routes = new List<TrafficRoute>([.. CarleenRoutes, HomeToOfficeOv]);

        var choice = TrafficRouteChooser.Choose(routes, Situation(Home, atHome: true, transit: true, other: "werk"), Request(AssistantPeople.Carleen));

        Prefixes(choice).Should().Equal("ov_thuis_werk");
    }

    [Fact]
    public void Carleen_AtHome_WithSeveralRoutes_AndNoneToVincent_IsAsked()
    {
        var choice = TrafficRouteChooser.Choose(CarleenRoutes, Situation(Home, atHome: true, other: "werk"), Request(AssistantPeople.Carleen));

        choice.Routes.Should().BeEmpty();
        choice.Question.Should().StartWith("Welke route van Carleen bedoel je?").And.Contain("Thuis -> Carleen").And.Contain("Thuis -> Hockey")
            .And.NotContain("Carleen -> Thuis");
    }

    [Fact]
    public void Carleen_AtHome_WhenVincentIsAtHomeToo_NoRouteGoesThere_SoTheQuestionStays()
    {
        var choice = TrafficRouteChooser.Choose(CarleenRoutes, Situation(Home, atHome: true, other: "thuis"), Request(AssistantPeople.Carleen));

        choice.Question.Should().StartWith("Welke route van Carleen bedoel je?");
    }

    // ---- naming a route, and asking for the routes

    [Theory]
    [InlineData("hockey")]
    [InlineData("naar Hockey")]
    [InlineData("de hockey route")]
    [InlineData("HOCKEY")]
    public void ANamedRoute_IsFoundWhateverTheWordsAround(string text)
    {
        var choice = TrafficRouteChooser.Choose(CarleenRoutes, Situation(NijmegenStation), Request(AssistantPeople.Carleen, route: text));

        Prefixes(choice).Should().Equal("anwb_thuis_hockey");
    }

    [Fact]
    public void ANamedRoute_BeatsWhereSheIs()
    {
        var choice = TrafficRouteChooser.Choose(CarleenRoutes, Situation(NijmegenStation, transit: true), Request(AssistantPeople.Carleen, route: "Hockey"));

        Prefixes(choice).Should().Equal("anwb_thuis_hockey");
    }

    [Fact]
    public void ARouteThatIsNotThere_IsSaid_AndTheRoutesAreListed()
    {
        var choice = TrafficRouteChooser.Choose(VincentRoutes, Situation(Home, atHome: true), Request(route: "Hockey"));

        choice.Routes.Should().BeEmpty();
        choice.Question.Should().StartWith("Een route \"Hockey\" ken ik niet.").And.Contain("Huis -> Werk").And.Contain("Werk -> Huis");
    }

    [Fact]
    public void AskingForTheRoutes_ListsThemWithTheWaysTheyHave_AndHowToAsk()
    {
        var choice = TrafficRouteChooser.Choose(CarleenRoutes, Situation(Home, atHome: true), Request(AssistantPeople.Carleen, show: true));

        choice.Routes.Should().BeEmpty();
        choice.Question.Should().Contain("Dit zijn de routes van Carleen:").And.Contain("🚗🚆 Thuis -> Carleen").And.Contain("🚗🚆 Carleen -> Thuis")
            .And.Contain("🚗▫️ Thuis -> Hockey").And.Contain("Vraag bijvoorbeeld");
    }

    [Fact]
    public void WithoutRoutes_ThatIsSaid()
    {
        var choice = TrafficRouteChooser.Choose([], Situation(), Request());

        choice.Question.Should().Be("Ik heb geen routes voor Vincent.");
    }

    [Fact]
    public void WhenHeIsNowhereNear_AndThereAreSeveralRoutes_HeIsAsked()
    {
        var choice = TrafficRouteChooser.Choose(VincentRoutes, Situation(new GeoPoint(52.37, 4.90)), Request());

        choice.Question.Should().StartWith("Welke route van Vincent bedoel je?").And.Contain("Huis -> Werk").And.Contain("Werk -> Huis");
    }

    [Fact]
    public void WhenHeIsNowhereNear_AndThereIsOneRoute_ItIsTheAnswer()
    {
        var choice = TrafficRouteChooser.Choose([HomeToOfficeCar], Situation(new GeoPoint(52.37, 4.90)), Request());

        Prefixes(choice).Should().Equal("anwb_huis_werk");
    }
}
