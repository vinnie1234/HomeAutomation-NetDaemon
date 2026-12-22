# Huis-dashboard

YAML-dashboard voor Home Assistant.

## Mappen

| Pad | Inhoud |
|---|---|
| `dashboard.yaml` | Startpunt: templates en de lijst met pagina's |
| `views/` | Eén bestand per pagina |
| `popups/` | Pop-ups (Bubble Card): de kamers, thema, pakketten, taken en taak met plek; opgenomen in `views/home.yaml` (en `taak` ook in Huis en op de persoonlijke pagina's) |
| `templates/button_card_templates.yaml` | Gedeelde stijl en gedrag van tegels (kamer, persoon, actie, info) |
| `navbar.yaml` | Navigatiebalk, opgenomen in elke pagina |
| `cards/` | Gedeelde kaarten en lijsten: `agenda.yaml` (agenda en taken), `auto.yaml`, `todo_*.yaml` (de takenlijsten en de boodschappenlijst), `boodschappen_knop.yaml` (tegel op Huis), `taak_knop.yaml`, `boodschappen_gedaan_knop.yaml` (knop op Home, een uur na Boodschappen AH), `kerstmuziek_knop.yaml` (knop op Home, van 1 november tot 1 januari en alleen zolang de kerstlampjes er zijn), `camera_woonkamer.yaml`, `power_sources.yaml` (de apparaten van "Grootste verbruikers nu"), ... |
| `ha/template.yaml` | Template-sensoren voor `/config/template.yaml`: verwachting per uur, brieven van deze week, of NetDaemon online is en de open issues en pull requests van de GitHub-repositories |
| `themes/glass_home.yaml` | Thema "Glass Home" |

## Benodigd uit HACS

Bubble Card, Mushroom, button-card, card-mod, Navbar Card, Universal Remote Card, auto-entities,
ApexCharts Card, mini-graph-card, clock-weather-card, upcoming-media-card, tabbed-card,
Gaming Status Cards, Calendar & Tasks Card en Kiosk Mode.

Verder in Home Assistant: de integraties Fully Kiosk Browser (de tablet), Stellantis (de auto) en Local To-do, met de
takenlijsten `todo.dagelijks` (heet "Samen"), `todo.vincent` en `todo.carleen`, plus de aparte boodschappenlijst `todo.boodschappen` (niet bij de taken of de agenda; wie de zone Boodschappen AH binnenkomt krijgt de open items per WhatsApp).

### NS (tab bij Weer en verkeer)

De tab NS op Weer en verkeer (`views/weer_ns.yaml`, pagina `weer-ns`) toont de routes en vertrekborden van de integratie NS
([vinnie1234/HomeAssistantNS](https://github.com/vinnie1234/HomeAssistantNS), via HACS, versie 1.1.0 of nieuwer), en wie er in de trein zit:
welke trein, welke kant op, de volgende halte, en na een tik de trein live op de kaart. De kaart `custom:ns-trains-card` laadt de
integratie zelf; er hoeft geen resource bij. De tabs staan in `cards/weer_tabs.yaml`, de melding "zit in de trein" (op Weer en verkeer en op
NS, alleen als iemand onderweg is) in `cards/ns_rit_melding.yaml`; die leest de sensoren "Trein" per persoon van de integratie.
Een route krijgt een persoon in de integratie (Instellingen → Apparaten en diensten → NS → Route toevoegen); alleen personen met een route
worden gevolgd, op de locatie van hun `person`-entiteit (de Companion-app).

### De Top 2000

De Top 2000 op Home (de kaart onder de muziek en de melding) en op Media (de tegel, de tab en de pagina `media-top2000`) werkt met twee dingen:

- de integratie NPO Radio 2 Top 2000 ([vinnie1234/HomeAssisantTop2000](https://github.com/vinnie1234/HomeAssisantTop2000), via HACS). Daar voeg je ook de stemmen van Vincent en Carleen toe (kaart Top 2000, tab Lijst, tik een nummer, Gestemd door), en de kaart `custom:top2000-card` met de hele lijst komt van die integratie;
- NetDaemon, app `Top2000Votes`: die zet `sensor.top2000_dashboard` op `uit`, `aan` of `melding`. Alles van de Top 2000 staat achter die sensor en is alleen te zien vanaf de maandag van de week voor de eerste uitzending (in 2026 maandag 14 december) tot een dag na de laatste uitzending. De app stuurt ook de melding op Home en om 00:00 het WhatsApp-bericht met de nummers van die dag.

Het blok "Onze stemmen" op de pagina `media-top2000` is standaard ingeklapt (de kop zegt hoeveel nummers ieder heeft en welk nummer als volgende komt); tik op de kop om de lijsten uit te klappen. De nummers van vorig jaar die er dit jaar uit zijn (vanaf versie 1.3.0 van de integratie) staan alleen op het tabblad "Uit de lijst" van de kaart `custom:top2000-card`, niet los op het dashboard.

De integratie maakt `sensor.top_2000_editie`, `sensor.top_2000_stemmen` en `media_player.top_2000_nu_gedraaid`. Die namen komen uit de Nederlandse namen van de entiteiten, zoals ze in dit huis zijn aangemaakt; bij een andere taal of een hernoemde entiteit heten ze anders: controleer ze dan onder Ontwikkelhulpmiddelen → Status en pas ze aan in `automation/Helpers/Top2000Reader.cs` en in `cards/top2000_*.yaml`, `views/media.yaml` en `templates/button_card_templates.yaml`.

## Installeren (eenmalig)

1. Kopieer deze map naar Home Assistant als `/config/dashboards/huis/`
   (via de Samba-share: `\\192.168.50.189\config\dashboards\huis`).
2. Kopieer `themes/glass_home.yaml` naar `/config/themes/`, `www/idle-home.js` en `www/netdaemon-activiteit.js` naar `/config/www/huis/`, en de map `www/clouds` naar `/config/www/huis/clouds`
   (de wolken van de weerkaart; in het dashboard is dat `/local/huis/clouds/`). Bestaat `/config/www` nog niet,
   herstart HA dan na het aanmaken. De wolken zijn gemaakt met `tools/generate_clouds.py` (numpy en Pillow).
3. Voeg toe aan `configuration.yaml` (sla over wat er al staat):

   ```yaml
   frontend:
     themes: !include_dir_merge_named themes
     # Kiosk Mode al laden voordat het dashboard opent, anders verschijnt de bovenbalk soms toch
     extra_module_url:
       - /hacsfiles/kiosk-mode/kiosk-mode.js
       # card-mod vóór de kaarten laden, anders waarschuwt hij over prestaties
       - /hacsfiles/lovelace-card-mod/card-mod.js
       # Na 30 seconden niets doen terug naar Home (www/idle-home.js); ?v= ophogen na een wijziging
       - /local/huis/idle-home.js?v=3
       # De kaart NetDaemon activiteit (pagina Activiteit onder Beheer, www/netdaemon-activiteit.js); ?v= ophogen na een wijziging
       - /local/huis/netdaemon-activiteit.js?v=1

   lovelace:
     dashboards:
       dashboard-huis:
         mode: yaml
         title: Huis
         icon: mdi:home-variant
         show_in_sidebar: true
         filename: dashboards/huis/dashboard.yaml
   ```

4. Voeg de template-sensoren uit `ha/template.yaml` toe aan `/config/template.yaml` (in `configuration.yaml`:
   `template: !include template.yaml`). Staat er al een bestand, zet dan alleen de ontbrekende blokken erbij:
   - de verwachting per uur voor de strook op Weer (`Weer verwachting per uur`),
   - `Brieven deze week`: de PostNL-brieven van de laatste 7 dagen, voor het aantal en de scans,
   - `NetDaemon online`: uit als het levensteken van NetDaemon (elke minuut) een paar minuten wegblijft; het dashboard
     toont dan een melding met een herstartknop,
   - `Git open items`: de open issues en pull requests van alle repositories van de integratie GitHub, samen (de state) en per
     repository met sterren, forks, de laatste release en de laatste commit (het attribuut `repos`). Een repository erbij toevoegen
     in de integratie is genoeg; herlaad daarna de template-entiteiten, dan telt hij mee.
   - `NetDaemon MQTT werkt`: uit als het MQTT-levensteken van NetDaemon verouderd is. De sensoren die NetDaemon zelf aanmaakt
     lopen via MQTT, en als de broker de login weigert stopt dat publiceren zonder foutmelding. Het dashboard toont dan een
     oranje melding.

   Herlaad daarna de template-entiteiten (Ontwikkelhulpmiddelen → YAML).

5. Herstart Home Assistant. "Huis" staat daarna in de zijbalk.

De pagina's zetten zelf het thema "Glass Home", je hoeft je profiel niet aan te passen.

## Bijwerken

Kopieer de gewijzigde bestanden opnieuw naar `/config/dashboards/huis/` en laat Home Assistant ze opnieuw inlezen: een
YAML-dashboard wordt onthouden tot dat gebeurt, een gewone browser-refresh is dus niet genoeg. Dat kan met
rechtsboven ⋮ → Vernieuwen, of (Kiosk Mode verbergt dat menu) met Beheer → Dashboard → "Ververs dit scherm". Herstarten is alleen nodig na wijzigingen in `configuration.yaml`.
Na een wijziging aan het thema: Ontwikkelhulpmiddelen → YAML → Thema's herladen.

## Helpers

NetDaemon maakt de helpers zelf aan bij het opstarten (`automation/Configuration/HelperDefinitions.cs`), zoals het
werkrooster, de thema-keuze en het formulier van "Taak met plek". Het dashboard werkt dus pas helemaal nadat NetDaemon
een keer is gestart.

## Bediening

- Kamertegel: **tik** opent de pop-up, **lang drukken** zet alle lampen van die kamer aan of uit.
- Pop-up: lamp **schuiven** = helderheid, **tik op het icoon** = aan/uit. Omlaag swipen sluit.
- Meldingen bovenaan verschijnen alleen als ze relevant zijn; tik erop om naar de juiste pagina te gaan.
- Een bolletje bij een pagina in het menu (Pixel, Huis, Weer en verkeer, Vincent) betekent dat er daar iets aandacht nodig heeft.
  Bovenaan die pagina staat dan "Aandacht nodig: ..." met de reden; elke reden van een bolletje staat daar ook. Het bolletje bij
  Huis verdwijnt op dat apparaat zodra je de pagina opent, tot er iets anders te melden is.
- Een afgelaste training of wedstrijd van Carleen krijgt een eigen rode melding op Home ("... is afgelast"), en staat dan niet
  meer in de gewone hockeymelding met vertrek en weer. Tik op de melding en bevestig om hem te verbergen (per apparaat
  onthouden). De melding "Let op, misschien afgelastingen" telt afgelaste wedstrijden niet mee, en meldt "morgen" pas vanaf 06:00 (daarvoor alleen wat vandaag speelt: wie na middernacht nog op is, zit in zijn gevoel nog in de dag ervoor). Alles staat ook op de pagina Hockey.
- De labels naast de weerkaart (pakketten, brieven, taken): tik opent een pop-up met de details. Het thema-label
  linksboven opent de periode van het thema en de feestdagen.
- Agenda en taken in één kaart: kleur per agenda of lijst (blauw Vincent, roze Carleen, paars samen); taken afvinken en
  toevoegen kan er direct in.
- "Taak met plek": kies voor wie, wat, de plek en of er een WhatsApp-bericht moet komen als je daar aankomt.
- Verkeer via WhatsApp, in je eigen woorden (geen vaste zinnen): de AI (Gemini, dezelfde aanroep die ook "stuur door" herkent) leest wat je vraagt:
  over wie het gaat (jezelf of de ander, "mijn vrouw" is Carleen als Vincent het vraagt), een richting (naar kantoor, naar huis), auto of OV, de naam van
  een route ("naar hockey"), of dat je de routes wilt zien. De rest beslist `CommuteReport` (`CommuteReport.Ask.cs`, `TrafficRouteChooser`) uit waar die persoon
  is: eerst een route die je noemt, dan een richting die je noemt, anders de routes die beginnen waar je nu bent (op afstand van de GPS, of door de naam "Thuis" of
  "Werk"). Zijn dat er meer, dan wint de route naar waar de ander is, en op kantoor de weg naar huis of thuis op een kantoordag de weg naar kantoor. Is het dan nog niet één
  route, dan vraagt de assistent welke je bedoelt (met de lijst) en begrijpt het volgende bericht ("hockey") dat als antwoord. Auto of OV volgt de vervoerskeuze van
  vandaag op het dashboard (per weekdag per persoon), tenzij je er een noemt. Die keuze geldt voor de heen- en de terugreis: kies je op de kaart "Carleen gaat met de auto", dan is ook de terugweg de auto. Komt iemand op een OV-dag op kantoor aan zonder dat de trein is gezien (niet bij het station, niet op het spoor, niet bij Ede) en heeft niemand zelf gekozen, dan zet NetDaemon vandaag zelf op de auto (CommuteReport.Transport.cs), en de terugweg volgt. Het antwoord is hetzelfde bericht als de geplande verkeersberichten (reistijd, files, flitsers,
  of de OV-reis met alle stappen), en omdat het het laatste antwoord is werkt "stuur door". Een nieuwe route in de integratie ANWB File of 9292 OV met een eigenaar
  (`person`) werkt zonder iets aan te passen.
- Vragen over jezelf: aan het WhatsApp-nummer weet de assistent wie vraagt, dus "ik" en "mijn" zijn die persoon. De AI krijgt bij elk bericht de feiten mee (`AssistantContext`):
  de datum en tijd, waar Vincent en Carleen nu zijn, en voor vandaag en morgen of ze werken, waar (kantoor of thuis) en van hoe laat tot hoe laat (de agenda, anders hun eigen
  werktijden), plus de vaste week. Zo kan "Hoe laat moet ik morgen werken?" of "Waar is Carleen?" beantwoord worden. Wat er niet in zit, weet de AI niet.
- Help via WhatsApp: stuur "help" (of "wat kan je?", "wat kan ik doen?", "menu") en je krijgt een overzicht van wat er via WhatsApp kan: het huis
  bedienen en vragen stellen (ook met een spraakbericht), de boodschappenlijst, taken afvinken en een antwoord doorsturen. Alleen een bericht dat
  helemaal een verzoek om hulp is telt; "help mij met de lamp" gaat naar de assistent. De tekst staat in `WhatsAppHelp` en moet kloppen als er iets bij komt.
- Taken afvinken via WhatsApp: in het bericht met wat er nog moet staan de taken genummerd (bij één taak met een bolletje). Antwoord erop en NetDaemon
  vinkt af in de juiste lijst en stuurt terug wat is afgevinkt en wat nog openstaat. Bij één taak is "klaar", "gedaan", "done", "oke" of een duimpje
  genoeg (een tekst, of een reactie op het bericht). Bij meer taken geef je de nummers die gedaan zijn ("1 en 3", "1,3", "1 t/m 3"), "alles gedaan", of wat
  niet gedaan is ("alles behalve 2", "2 niet", "nog niet 2 en 4"); een kaal "klaar" of duimpje vraagt dan welke. Alleen wie het bericht kreeg kan
  afvinken, alleen het laatste bericht telt (12 uur lang, ook na een herstart), een nummer dat er niet is vinkt niets af, en een zin als "klaar met werken"
  of "ik ben om 5 uur thuis" is geen antwoord en gaat gewoon naar de assistent. Een kort "ok" of duimpje na een antwoord van de assistent telt ook niet
  als antwoord op de taken. Dit zit in `TodoZoneReminders` (het bericht) en `WhatsAppAssistant` met `TodoReplyHandler` en `TodoReplyParser` (het antwoord).
- Advent (de tegel "Advent" op Home, van 1 december tot 1 januari; daarna verdwijnt hij vanzelf): de pagina met je adventskalenders van internet. Per
  kalender een link (tik op de naam: opent in een nieuw tabblad) en een rondje om af te vinken als je het deurtje van vandaag open hebt gedaan; een kalender
  telt als geopend als hij vandaag is afgevinkt, dus de lijst begint elke dag vanzelf opnieuw. Een kalender toevoegen: plak de link onderaan (de naam mag leeg, dan
  wordt het de naam van de site) en tik op Toevoegen of Enter; het veld is dan weer leeg voor de volgende. Een kalender zonder link (een papieren, of iets om aan te denken) kan ook: vul alleen een naam in. Het kruisje haalt een kalender van de lijst, na de vraag "Van de lijst halen?" (Ja of Nee). Is er om 21:00 nog een
  kalender niet geopend, dan staat er op Home een oranje melding "Nog N adventskalenders niet geopend" tot middernacht; tik opent de lijst. De lijst staat in NetDaemon
  (`AdventCalendars`, in `.storage`) en komt als `sensor.advent_kalenders` naar Home Assistant (status `uit`, `leeg`, `voorbij`, `open`, `melding` of `klaar`, met de kalenders in het
  attribuut `kalenders`). Het element `huis-advent` staat in `www/advent.js` (kopieer het naar `/config/www/huis/`; `?v=` in de template `advent_lijst` ophogen na een wijziging) en
  stuurt wat je doet via de helpers `input_text.advent_opdracht`, `advent_url` en `advent_naam` en `input_button.advent_toevoegen` (NetDaemon maakt ze zelf aan). Er is
  geen standaard takenlijst van Home Assistant voor nodig.
- WiFi (bij Huis, onder Agenda en taken): standaard een ingeklapte knop "WiFi" zodat netwerken en wachtwoorden verborgen blijven. Een tik op "WiFi" vraagt live de actuele
  gegevens van `Het Kraaiennest` en `Beunhazen` op bij de add-on ASUS Router Studio (`WifiNetworks` via de Supervisor API, gepubliceerd in `sensor.wifi_netwerken`, en handmatig
  vernieuwd via `input_button.wifi_vernieuwen`). Tik vervolgens op een netwerk om lokaal in de browser de bijbehorende QR-code (en optioneel het wachtwoord) te tonen. Het element
  `huis-wifi` staat in `www/wifi.js` (kopieer het naar `/config/www/huis/`; `?v=` in de template `wifi_qr` ophogen na een wijziging). De rekenregels hebben tests:
  `node --test dashboard/www/wifi.test.mjs`.
- Autokaart: status, tank, locatie en beurt; knoppen om te vergrendelen, ontgrendelen (met bevestiging) en de lichten.
- Luchtontvochtiger (heeft geen vaste ruimte, dus bij Huis onder Wasmachine): ring met de luchtvochtigheid, tik opent de bediening
  (aan of uit, doel, stand Continu, Auto of Slaap, snelheid, timer, ionisator en kinderslot). Op Home staat een chip zolang hij aan staat.
  Is de tank vol of meldt hij een storing, dan staat er een melding op Home, een bolletje bij Huis en een regel in de samenvatting van Huis.
  De entiteiten heten `*.luchtontvochtiger*` (het apparaat komt uit de integratie xtend_tuya). Gaat Vincent slapen, dan zet NetDaemon (SleepManager) hem
  op de stand Slaap als hij aan staat en onthoudt de stand en het doel (de luchtvochtigheid waar hij naartoe werkt) die hij had; zijn Vincent en Carleen
  allebei weer wakker (beide slaapschakelaars uit), dan gaat hij terug naar die stand. Het doel blijft zoals het was: het apparaat zet het zelf op 60%
  zodra het op Slaap gaat, dus NetDaemon zet het een paar seconden later terug (en na het terugzetten van de stand nog een keer). Een ontvochtiger die uit
  staat, al op Slaap stond of intussen op een andere stand is gezet, blijft zoals hij is.
- Ramen (bij Huis, onder Luchtontvochtiger): één kaart "Ramen" met het advies, tik opent de pop-up. Er zijn geen raamsensoren: bij
  de twee ramen in de woonkamer (bij de tv en bij de tafel) en het raam in de slaapkamer druk je als het raam open gaat en (met bevestiging) als het dicht is. De pop-up toont het advies met
  de redenen (buiten en binnen, vocht in g/m³, wind, regen, donker), per raam sinds wanneer het open staat, en hoe lang de ramen vandaag en de
  laatste dagen open stonden. Staat een raam open, dan is er één melding op Home voor alle open ramen (tik opent de pop-up met alle ramen), een bolletje bij Huis en een
  regel in de samenvatting van Huis; NetDaemon stuurt een telefoonmelding bij regen, een waarschuwing, harde wind, donker of als het te lang open
  staat. Het advies: regen, een waarschuwing, windstoten vanaf 50 km/u of donker (zon onder de horizon, bij elke temperatuur: bij 10 graden of
  warmer staat erbij dat er beestjes binnenkomen) is "Liever dicht", en dat gaat voor de rest; zijn Vincent en Carleen allebei weg, dan is het
  advies "Niemand thuis" (luchten heeft dan geen zin, en een raam dat dan open staat is rood en geeft een telefoonmelding); buiten 90% vochtig of meer of niet droger dan
  binnen is "Weinig nut" (laat de ontvochtiger werken); anders "Luchten kan", en bij 5 graden of kouder "Kort luchten" (10 minuten). De redenen om
  dicht te houden staan op één plek (`WindowAdvice.Risks`), het advies en de telefoonmeldingen gebruiken dezelfde lijst. De grenzen staan in
  `automation/Helpers/WindowAdvice.cs`, de app in `automation/apps/General/Household/WindowMonitor.cs`.
- Stroomprijs (Energie → Prijs, onder Historie): de grafiek van de laatste 7 dagen. Tik erop voor de pop-up met Dag, Week, Maand of Jaar, de pijlen om
  terug (en weer vooruit) te gaan in de tijd, "Terug naar nu", en aanwijzen of aantikken van de grafiek voor de prijs op dat uur. Eronder staan het
  gemiddelde, de laagste en de hoogste prijs van de periode (met de verandering ten opzichte van de vorige) en bij Dag de prijzen van de komende uren
  als stippellijn. Een maand en een jaar (het kalenderjaar) tonen per dag het gemiddelde met de laagste en de hoogste prijs als band. De prijzen komen uit de
  langetermijnstatistieken van `sensor.anwb_electricity_all_in_price_current`, dus een jaar toont alleen wat Home Assistant sinds het begin heeft bewaard; het
  element `huis-prijs-historie` staat in `www/prijs-historie.js` (kopieer het naar `/config/www/huis/`; het wordt door de kaart zelf geladen, `?v=` in de
  template `price_history` ophogen na een wijziging).
- Verbruik per kamer (Energie → Overzicht, de kaart Energiestroom): onder het vermogen van nu staat per kamer wat het verbruikt heeft, met het aandeel van alle kamers.
  Kies onder de kamers Vandaag, 7 dagen, 30 dagen of Dit jaar. Het komt uit de tellers (kWh) van de apparaten in de kamer, per uur of per dag uit de langetermijnstatistieken.
  De kamers meten samen maar een deel van het huis (alleen wat aan een gemeten stopcontact of lamp hangt); daarom staat er bij Vandaag ook hoeveel van het hele huis
  dat is. De apparaten en hun tellers staan in `ROOMS` in `www/energiestroom.js`; een nieuw apparaat is een regel met de vermogenssensor en de energiesensor.
  Tik op een kamer voor het detail (`www/kamer.js`, het venster `huis-kamer`): per apparaat het verbruik, de kosten (het verbruik van elk uur maal de stroomprijs van dat uur,
  alles inbegrepen; alleen over de uren met een bekende prijs, dus sinds augustus 2026), het aandeel van de kamer, het gemiddelde vermogen en de piek. Bovenin kies je de periode en
  kun je vergelijken, zoals bij Besparing. Het detail opent met de periode van de kamerkaart.
- Periode kiezen en vergelijken (de pagina Besparing en het kamerdetail, `www/perioden.js`, het element `huis-periode`): Dag, Week, Maand, Jaar, Alles of Eigen (begin- en einddatum),
  met de pijltjes naar eerdere periodes (vorige week, de week daarvoor, ...). Onder Vergelijken met kies je Niet, Vorige periode of Andere periode (eigen datums). Een periode die nog loopt
  (deze week) wordt vergeleken met de vorige periode tot dezelfde tijd, dus een halve week tegen een halve week; bij periodes van ongelijke lengte staat er een melding en komen er regels per dag.
  De weken beginnen op maandag. De regels staan los van het element en hebben tests: `node --test dashboard/www/perioden.test.mjs`. Na een wijziging van `perioden.js` het `?v=` ophogen
  in `besparing.js` en `kamer.js` (waar het geladen wordt).
- Besparing (Energie → Besparing): drie kaarten over de periode die je kiest (zie Periode kiezen en vergelijken; Alles begint bij de eerste ANWB-prijs, nu 2 augustus 2026), uitgerekend uit de uurstatistieken
  van Home Assistant (`www/besparing.js`, het element `huis-besparing`; kopieer het naar `/config/www/huis/`, `?v=` in de template `besparing_pagina` ophogen na een wijziging).
  *Zonnepanelen*: wat je bespaarde doordat je zonnestroom zelf gebruikte (opgewekt min teruggeleverd, maal de stroomprijs inclusief alles van dat uur), wat er aan het net
  werd afgenomen, en wat je zonder panelen had betaald; teruglevering is een schatting tegen de marktprijs, want je vergoeding hangt van je contract af. *Wanneer je stroom
  afneemt*: wat je gemiddeld per kWh afname betaalde tegenover het gemiddelde uurtarief (elk uur even zwaar); een klein plusje is normaal, want de avond is duur.
  *Wasmachine op een ander moment*: per wasbeurt (uren achter elkaar met verbruik van de wasmachine, ten hoogste een uur pauze) wat hij kostte en wat hij op het
  goedkoopste moment van dezelfde dag had gekost. Een beurt gaat als één blok met hetzelfde verloop per uur, niet voor 08:00 beginnen en klaar voor middernacht (zoals het
  wasadvies), want de machine staat aan of uit en kan niet over meerdere dagen verdeeld worden. Een uur waarin de zon meer opwekte dan het huis nodig had kost alleen de
  gemiste teruglevering. De beurten van vandaag tellen pas morgen mee, als de hele dag gemeten is. Bij vergelijken staan de twee periodes en het verschil naast elkaar
  (groen is gunstig, rood ongunstig; meer afname is slechter, meer zonbesparing beter). De rekenregels staan los van het element en hebben tests:
  `node --test dashboard/www/besparing.test.mjs`. Een nieuwe statistiek is een nieuwe functie daar en een regel of kaart in het element.
- Git (pagina Vincent, onder "Waar is..."): per GitHub-repository de open issues en pull requests, de samengevoegde pull requests, sterren, forks, kijkers,
  de laatste release en de laatste commit, met bovenaan de totalen. Groen als er niets openstaat, oranje bij open issues, paars bij open pull requests;
  elk getal is een link naar die lijst op GitHub. Staat er in een repository iets open, dan is er een melding op Home (alleen voor Vincent; tik opent dit
  overzicht), een bolletje bij Vincent in het menu en een regel bovenaan zijn pagina. De gegevens komen uit de integratie GitHub (die ververst zelf
  om de paar minuten) via de sensor `sensor.git_open_items`.
- Rode melding "NetDaemon reageert niet": tik herstart de add-on (alleen met een beheerdersaccount).
- Oranje melding "NetDaemon kan zijn sensoren niet meer bijwerken": NetDaemon draait, maar publiceert niets meer via MQTT.
  Controleer dan de MQTT-gebruiker en het wachtwoord in `appsettings.json` van NetDaemon (de gebruikersnaam in Home
  Assistant is `netdeamon`).
- Beheer → Dashboard: "Ververs dit scherm" laat Home Assistant de dashboardbestanden opnieuw inlezen, gooit de cache van de
  browser weg en laadt de pagina opnieuw (op de tablet is er geen verversknop); "Ververs de tablet" doet dat op de tablet
  vanaf een ander apparaat. Beheer staat ook in het menu van
  de tablet.
- Albert Heijn (pagina `albert-heijn`, alleen zichtbaar voor Vincent en Carleen in zowel `views/albert_heijn.yaml` als `navbar.yaml`):
  toont alle gegevens van de integratie Albert Heijn in vijf tabs (`www/albert-heijn.js`, het element `huis-albert-heijn`; kopieer het naar
  `/config/www/huis/`, `?v=` in de template `albert_heijn_pagina` ophogen na een wijziging): uitgaven en besparingen (met maand- en categorieverdeling),
  bonusaanbiedingen, boodschappenadvies (met knop naar `todo.boodschappen`), Bonus Box, eerder gekochte producten, kassabonnen (met categorie-aanpassing
  en productdetails), koopgewoonten, Bonuskaart-barcode, koopzegels, favoriete winkel en berichten. De rekenregels en barcodegenerator hebben tests:
  `node --test dashboard/www/albert-heijn.test.mjs`.

## Reis live (pagina `reis-live`)

Wie met de trein of de auto naar huis onderweg is, zie je live op `views/reis_live.yaml`: met de trein de trein op de kaart met de haltes,
waar je uitstapt (spoor en kant van de deuren) en de vertraging; met de auto de auto op de kaart, hoeveel kilometer nog en hoe laat die thuis is.
De gegevens komen van de NetDaemon-app `TravelLiveUpdates` (`sensor.reis_live_carleen` en `sensor.reis_live_vincent`; toestand `trein`, `auto`
of `geen`). Dezelfde app stuurt de live notificaties naar de telefoons (Live Activity op iOS, Live Update op Android, vanaf Home Assistant 2026.7
en iOS 17.2 of Android 16); een tik op die notificatie opent deze pagina. De melding bovenaan Weer en verkeer en NS (`cards/reis_live_melding.yaml`)
verschijnt zodra er iemand onderweg is. De trein op de kaart komt van de integratie NS (versie 1.2.0 of nieuwer voor de voortgang naar het uitstapstation).
