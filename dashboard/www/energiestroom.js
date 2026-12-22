// Energiestroom: overzicht van het huidige verbruik als energiefluskaart.
// Zon en net links, in het midden een ring met het verbruik van het huis, rechts de stroomprijs, daaronder de kamers met hun apparaten en hun verbruik over een periode
// (met stippellijnen van de ring naar elke kamer) en onderaan de totalen van vandaag.
// Gebruik: `type: custom:huis-energiestroom` (geladen vanuit de tab-template, ?v= daar ophogen na een wijziging van dit bestand).

const GRID = 'sensor.slimme_meter_active_power';       // + = afnemen van het net, - = terugleveren
const SOLAR = 'sensor.zonnepanelen_meter_vermogen';                // opwek van de zonnepanelen (W)
const PRICE_NOW = 'sensor.anwb_electricity_all_in_price_current';
const PRICE_AVG = 'sensor.anwb_electricity_all_in_price_average_today';
const PRICE_LOW = 'sensor.anwb_electricity_all_in_price_lowest_today';
const PRICE_HIGH = 'sensor.anwb_electricity_all_in_price_highest_today';
const COST_NOW = 'sensor.slimme_meter_active_real_time_energy_cost';
const COST_DAY = 'sensor.slimme_meter_active_daily_energy_cost';
const COST_MONTH = 'sensor.slimme_meter_active_monthly_energy_cost';
const STANDBY = 'sensor.all_standby_power';
const STAT_IMPORT = 'sensor.slimme_meter_total_power_import';
const STAT_EXPORT = 'sensor.slimme_meter_total_power_export';
const STAT_PV = 'sensor.zonnepanelen_meter_energie_export';
const WATER_NOW = 'sensor.watermeter_active_water_usage';   // L/min
const STAT_WATER = 'sensor.watermeter_total_water_usage'; // m³, teller
const COLOR_WATER = '#38bdf8';

/** Onder deze opwek (W) meet de omvormer alleen ruis: dat telt als 0. */
const SOLAR_NOISE = 5;
const COLOR_SOLAR = '#ffc83d';
const COLOR_NET = '#ff5d73';
const COLOR_PRICE = '#5b9dff';
const COLOR_HOME = '#22d3ee';

// Kamers en hun apparaten: [naam, vermogenssensor (W, nu), energiesensor (kWh, teller; voor het verbruik over een periode)]
const ROOMS = [
  { name: 'Woonkamer', icon: 'mdi:sofa', color: '#8b8cff', devices: [
    ['Plafond links', 'sensor.plafond_woonkamer_links_power', 'sensor.plafond_woonkamer_links_energy'],
    ['Plafond midden', 'sensor.plafond_woonkamer_midden_power', 'sensor.plafond_woonkamer_midden_energy'],
    ['Plafond rechts', 'sensor.plafond_woonkamer_rechts_power', 'sensor.plafond_woonkamer_rechts_energy'],
    ['Hue Play links', 'sensor.hue_play_links_power', 'sensor.hue_play_links_energy'],
    ['Hue Play midden', 'sensor.hue_play_midden_power', 'sensor.hue_play_midden_energy'],
    ['Hue Play rechts', 'sensor.hue_play_rechts_power', 'sensor.hue_play_rechts_energy'],
    ['TV kast', 'sensor.tv_kast_power', 'sensor.tv_kast_energy'],
    ['Woonkamer', 'sensor.woonkamer_power', 'sensor.woonkamer_energy'],
    ['Soundbar', 'sensor.soundbar_power_meter', 'sensor.soundbar_energy_meter'],
    ['Gamehoek', 'sensor.energie_gamehoek_active_power', 'sensor.energie_gamehoek_totale_energie_import'],
    ['Koelkast (lamp)', 'sensor.lamp_koelkast_power', 'sensor.lamp_koelkast_energy'],
    ['Buiten deur (lamp)', 'sensor.lamp_buitendeur_power', 'sensor.lamp_buitendeur_energy']] },
  { name: 'Keuken', icon: 'mdi:silverware-fork-knife', color: '#4fd1c5', devices: [
    ['Lampen keuken', 'sensor.lampen_keuken_power', 'sensor.lampen_keuken_energy'],
    ['Keuken Speaker', 'sensor.keuken_speaker_cast_power', 'sensor.keuken_speaker_cast_energy']] },
  { name: 'Slaapkamer', icon: 'mdi:bed-outline', color: '#f6ad55', devices: [
    ['Plafond', 'sensor.plafond_slaapkamer_power', 'sensor.plafond_slaapkamer_energy'],
    ['Nachtkastje', 'sensor.nachtkastje_power', 'sensor.nachtkastje_energy'],
    ['Stekker Bureau', 'sensor.stekker_bureau_power', 'sensor.stekker_bureau_energy']] },
  { name: 'Badkamer', icon: 'mdi:shower-head', color: '#38bdf8', devices: [
    ['Plafond', 'sensor.plafond_badkamer_power', 'sensor.plafond_badkamer_energy'],
    ['Wasmachine', 'sensor.wasmachine_vermogen', 'sensor.badkamer_wasmachine_energie']] },
  { name: 'Gang en berging', icon: 'mdi:door-open', color: '#f472b6', devices: [
    ['Hal lamp', 'sensor.hal_lamp_power', 'sensor.hal_lamp_energy'],
    ['Hal stekker', 'sensor.hal_stekker_power', 'sensor.hal_stekker_energy'],
    ['Plafond berging', 'sensor.plafond_berging_power', 'sensor.plafond_berging_energy'],
    ['Sigaret', 'sensor.sigaret_device_power', 'sensor.sigaret_device_energy'],
    ['Ventilatie', 'sensor.energie_ventilatie_active_power', 'sensor.energie_ventilatie_totale_energie_import'],
    ['Warmtepomp', 'sensor.energie_warmtepomp_active_power', 'sensor.energie_warmtepomp_totale_energie_import']] },
];

/** De periodes waarover het verbruik per kamer getoond kan worden: [sleutel, knop, naam in de kaart]. */
const ROOM_PERIODS = [['dag', 'Vandaag', 'vandaag'], ['week', '7 dagen', 'laatste 7 dagen'], ['maand', '30 dagen', 'laatste 30 dagen'], ['jaar', 'Dit jaar', 'dit jaar']];
const ROOM_STATS_MAX_AGE = 300000;

const fmtW = (w) => (w === null ? '–' : Math.abs(w) >= 1000 ? `${(w / 1000).toFixed(2).replace('.', ',')} kW` : `${Math.round(w)} W`);
const fmtKwh = (v) => `${v.toFixed(v < 10 ? 2 : v < 100 ? 1 : 0).replace('.', ',')} kWh`;
const fmtEur = (v, d = 2) => (v === null ? '–' : `€ ${v.toFixed(d).replace('.', ',')}`);
/** Groot getal met kleine eenheid: 2100 wordt `2,10<small>kW</small>`. */
const big = (w) => {
  if (w === null) return '–';
  return Math.abs(w) >= 1000
    ? `${(w / 1000).toFixed(2).replace('.', ',')}<small>kW</small>`
    : `${Math.round(w)}<small>W</small>`;
};

class HuisEnergiestroom extends HTMLElement {
  setConfig() { this._config = {}; }
  getCardSize() { return 12; }
  getGridOptions() { return { columns: 'full' }; }

  set hass(hass) {
    this._hass = hass;
    if (!this._root) this._build();
    this._cards?.forEach((c) => { c.hass = hass; });
    this._update();
    if (!this._statsAt || Date.now() - this._statsAt > 300000) this._loadStats();
    this._loadRoomStats();
  }

  disconnectedCallback() { this._resize?.disconnect(); this._resize = null; }
  connectedCallback() {
    if (this._root && !this._resize) { this._resize = new ResizeObserver(() => this._drawLines()); this._resize.observe(this._el('wrap')); }
  }

  _num(id) {
    const s = this._hass.states[id];
    if (!s || s.state === 'unavailable' || s.state === 'unknown') return null;
    const v = parseFloat(s.state);
    return Number.isFinite(v) ? v : null;
  }

  _go(path) {
    history.pushState(null, '', path);
    window.dispatchEvent(new CustomEvent('location-changed'));
  }

  _build() {
    this._root = this.attachShadow({ mode: 'open' });
    this._root.innerHTML = `
      <style>
        :host { display:block; color:var(--primary-text-color); }
        * { box-sizing:border-box; }
        .wrap { position:relative; display:flex; flex-direction:column; gap:22px; padding:4px; }
        svg.lijnen { position:absolute; inset:0; width:100%; height:100%; pointer-events:none; overflow:visible; }
        svg.lijnen path { fill:none; stroke-linecap:round; stroke-width:3; stroke-dasharray:0.1 10; opacity:.22; }
        svg.lijnen path.aan { opacity:.95; animation:stroom var(--d,2.2s) linear infinite; }
        svg.lijnen path.terug { animation-direction:reverse; }
        @keyframes stroom { from { stroke-dashoffset:0; } to { stroke-dashoffset:-20.2; } }
        .kop { display:flex; align-items:center; justify-content:space-between; gap:10px; flex-wrap:wrap; position:relative; }
        .kop h2 { margin:0; font-size:19px; font-weight:600; display:flex; align-items:center; gap:10px; }
        .kop h2 i { width:8px; height:8px; border-radius:50%; background:#34d399; box-shadow:0 0 8px #34d399; }
        .kop h2 span { font-size:14px; font-weight:400; opacity:.65; }
        .pillen { display:flex; gap:8px; flex-wrap:wrap; }
        .pil { padding:6px 14px; border-radius:999px; font-size:13px; background:rgba(255,255,255,.05); border:1px solid rgba(255,255,255,.14); opacity:.9; }
        .pil b { font-weight:700; }
        .top { display:grid; grid-template-columns:minmax(220px,360px) 300px minmax(220px,360px); justify-content:space-between; gap:0 40px; align-items:center; position:relative; }
        .links { display:flex; flex-direction:column; gap:22px; }
        .kaart { border-radius:18px; padding:16px 18px; min-width:0; position:relative;
                 background:linear-gradient(160deg, color-mix(in srgb, var(--c) 10%, rgba(10,14,32,.85)), rgba(10,14,32,.85));
                 border:1.5px solid color-mix(in srgb, var(--c) 55%, transparent); }
        .kaart.klik { cursor:pointer; pointer-events:auto; }
        .kaart .kk { display:flex; align-items:center; gap:12px; margin-bottom:10px; }
        .kaart .ic { width:38px; height:38px; border-radius:10px; display:flex; align-items:center; justify-content:center; flex:none;
                     background:color-mix(in srgb, var(--c) 20%, transparent); color:var(--c); }
        .kaart .lb { font-size:12.5px; letter-spacing:.14em; text-transform:uppercase; font-weight:600; opacity:.7; }
        .kaart .gr { font-size:40px; font-weight:700; line-height:1.05; color:var(--c); }
        .kaart .gr small { font-size:18px; font-weight:500; opacity:.8; margin-left:5px; }
        .chip { display:inline-block; margin-top:10px; padding:3px 12px; border-radius:8px; font-size:11.5px; letter-spacing:.1em; font-weight:700;
                text-transform:uppercase; color:var(--c); background:color-mix(in srgb, var(--c) 18%, transparent); }
        .vandaag { font-size:14px; margin-top:6px; opacity:.9; }
        .vandaag b { font-weight:700; color:var(--c); }
        .reg { font-size:13px; opacity:.78; margin-top:10px; }
        .reg b { font-weight:700; }
        .balk { height:7px; border-radius:4px; background:rgba(255,255,255,.12); margin:14px 0 6px; position:relative; }
        .balk i { position:absolute; top:-3px; width:3px; height:13px; border-radius:2px; background:var(--c); box-shadow:0 0 6px var(--c); transform:translateX(-50%); }
        .balk-l { display:flex; justify-content:space-between; font-size:12px; opacity:.7; }
        .rechts { display:flex; flex-direction:column; gap:22px; }
        .ringkolom { position:relative; width:300px; height:300px; margin:0 auto; }
        .legenda { position:absolute; left:0; right:0; top:-26px; text-align:center; font-size:12.5px; opacity:.85; white-space:nowrap; }
        .legenda span { margin:0 6px; }
        .ringkolom svg { width:100%; height:100%; }
        .mid { position:absolute; inset:0; display:flex; flex-direction:column; align-items:center; justify-content:center; text-align:center; pointer-events:none; }
        .mid .v { font-size:46px; font-weight:700; line-height:1.05; color:${COLOR_HOME}; }
        .mid .v small { font-size:20px; font-weight:500; margin-left:4px; opacity:.85; }
        .mid .l { font-size:12.5px; letter-spacing:.16em; margin-top:6px; opacity:.8; }
        .mid .dag { margin-top:10px; font-size:13px; opacity:.85; padding:3px 12px; border-radius:999px; background:rgba(34,211,238,.12); }
        .mid .dag b { font-weight:700; }
        .mid ha-icon { --mdc-icon-size:30px; color:${COLOR_HOME}; margin-bottom:6px; }
        .kamers { display:grid; grid-template-columns:repeat(auto-fit,minmax(190px,1fr)); gap:16px; position:relative; }
        .kamer { padding:14px 14px 12px; cursor:pointer; pointer-events:auto; }
        .kamer:hover { border-color:var(--c); }
        .kamer:focus-visible { outline:2px solid ${COLOR_PRICE}; outline-offset:2px; }
        .kamer .meer { --mdc-icon-size:20px; margin-left:auto; opacity:.5; flex:none; }
        .kamer .kk { margin-bottom:6px; }
        .kamer .gr { font-size:30px; margin-bottom:8px; }
        .kamer .gr small { font-size:15px; }
        .kamer .reg { margin:0; padding:4px 0; display:flex; align-items:center; gap:8px; font-size:12.5px; opacity:.9; }
        .kamer .reg i { width:7px; height:7px; border-radius:50%; background:var(--c); flex:none; }
        .kamer .reg.nul { opacity:.4; } .kamer .reg.nul i { background:#64748b; }
        .kamer .reg span { flex:1; min-width:0; overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
        .kamer .reg b { font-variant-numeric:tabular-nums; }
        .kamerbalk { display:flex; align-items:center; justify-content:space-between; gap:10px 14px; flex-wrap:wrap; position:relative; margin-top:-6px; font-size:12.5px; }
        .kamerbalk > span { opacity:.7; }
        .kamerbalk .seg { display:flex; gap:6px; flex-wrap:wrap; pointer-events:auto; }
        .kamerbalk button { min-height:34px; padding:0 14px; border-radius:999px; font:inherit; font-size:12.5px; color:inherit; cursor:pointer;
                            background:rgba(255,255,255,.05); border:1px solid rgba(255,255,255,.16); }
        .kamerbalk button[aria-pressed="true"] { background:${COLOR_HOME}; border-color:${COLOR_HOME}; color:#04202a; font-weight:700; }
        .kamerbalk button:focus-visible { outline:2px solid ${COLOR_PRICE}; outline-offset:2px; }
        .kamer .kwh { font-size:13px; margin:-2px 0 8px; opacity:.9; }
        .kamer .kwh b { font-weight:700; color:var(--c); font-variant-numeric:tabular-nums; }
        .kamer .kwh span { opacity:.7; }
        .tegels { display:grid; grid-template-columns:repeat(auto-fit,minmax(135px,1fr)); gap:12px; position:relative; border-top:1px solid rgba(255,255,255,.08); padding-top:18px; }
        .tegel { padding:11px 14px; border-radius:12px; background:rgba(255,255,255,.04); border:1px solid rgba(255,255,255,.07); cursor:pointer; }
        .tegel .t { font-size:11px; letter-spacing:.14em; text-transform:uppercase; opacity:.7; display:flex; align-items:center; gap:7px; }
        .tegel .t i { width:7px; height:7px; border-radius:50%; background:var(--c); }
        .tegel .w { font-size:22px; font-weight:700; margin-top:4px; }
        .tegel .w small { font-size:12px; font-weight:400; opacity:.65; margin-left:3px; }
        .kamers { margin-top:38px; }
        .extra { display:grid; grid-template-columns:repeat(auto-fit,minmax(300px,1fr)); gap:16px; align-items:start; position:relative; }
        .extra > * { min-width:0; }
        @media (max-width:1100px) {
          .kamers { margin-top:0; }
          .top { grid-template-columns:1fr; gap:22px; }
          .ringkolom { order:-1; margin-top:22px; }
          svg.lijnen { display:none; }
          .wrap { padding:14px; }
        }
        @media (prefers-reduced-motion: reduce) { svg.lijnen path.aan { animation:none; } }
      </style>
      <div class="wrap" id="wrap">
        <svg class="lijnen" id="lijnen"></svg>
        <div class="kop"><h2><i></i>Energiestroom <span id="klok"></span></h2><div class="pillen" id="pillen"></div></div>
        <div class="top">
          <div class="links"><div class="kaart" id="zon"></div><div class="kaart" id="net"></div></div>
          <div class="ringkolom" id="ringkolom">
            <div class="legenda" id="legenda"></div>
            <svg viewBox="0 0 300 300" id="ring"></svg>
            <div class="mid" id="mid"></div>
          </div>
          <div class="rechts"><div class="kaart klik" id="prijs"></div><div class="kaart klik" id="water"></div></div>
        </div>
        <div class="kamers" id="kamers"></div>
        <div class="kamerbalk" id="kamerbalk"></div>
        <div class="tegels" id="tegels"></div>
        <div class="extra" id="extra"></div>
      </div>`;
    this._el = (id) => this._root.getElementById(id);
    this._el('prijs').addEventListener('click', () => this._go('/dashboard-huis/energie-prijs'));
    this._el('water').addEventListener('click', () => this._go('/dashboard-huis/energie-water'));
    this._el('tegels').addEventListener('click', (e) => {
      const t = e.target.closest('[data-pad]');
      if (t) this._go(t.dataset.pad);
    });
    this._roomPeriod = 'dag';
    this._roomStats = {};
    this._el('kamers').addEventListener('click', (e) => { const k = e.target.closest('.kamer'); if (k) this._openRoom(Number(k.dataset.kamer)); });
    this._el('kamers').addEventListener('keydown', (e) => {
      const k = e.target.closest?.('.kamer');
      if (k && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); this._openRoom(Number(k.dataset.kamer)); }
    });
    this._el('kamerbalk').innerHTML =
      `<span id="kamerlabel">Verbruik per kamer</span><div class="seg" role="group" aria-label="Periode van het verbruik per kamer">${ROOM_PERIODS.map(([key, label]) =>
        `<button type="button" data-p="${key}" aria-pressed="${key === this._roomPeriod}">${label}</button>`).join('')}</div>`;
    this._el('kamerbalk').addEventListener('click', (e) => {
      const b = e.target.closest('button');
      if (!b) return;
      this._roomPeriod = b.dataset.p;
      this._el('kamerbalk').querySelectorAll('button').forEach((x) => x.setAttribute('aria-pressed', String(x === b)));
      this._loadRoomStats();
      this._update();
    });
    this._resize = new ResizeObserver(() => this._drawLines());
    this._resize.observe(this._el('wrap'));
    this._embed();
  }

  /** Het verloop van 24 uur, het wasadvies en thuiswerken: bestaande kaarten, hier in het overzicht gezet. */
  async _embed() {
    try {
      const helpers = await window.loadCardHelpers();
      const configs = [
        { type: 'custom:mini-graph-card', name: 'Laatste 24 uur', icon: 'mdi:chart-areaspline', hours_to_show: 24, points_per_hour: 4,
          line_width: 2, smoothing: true, show: { fill: 'fade', labels: false, extrema: true },
          color_thresholds: [{ value: 0, color: '#4ade80' }, { value: 1500, color: '#ffb060' }, { value: 2500, color: '#ff6b6b' }],
          entities: [{ entity: GRID, name: 'Verbruik' }] },
        { type: 'custom:button-card', template: 'wash_advice' },
        { type: 'custom:button-card', template: 'homework_tile' },
      ];
      this._cards = configs.map((c) => { const el = helpers.createCardElement(c); el.hass = this._hass; this._el('extra').appendChild(el); return el; });
      this._washCard = this._cards[1];
      this._updateWashCard();
    } catch (e) {
      console.warn('huis-energiestroom: kaarten niet geladen', e);
    }
  }

  _update() {
    const grid = this._num(GRID);
    const zonRaw = this._num(SOLAR);
    let zon = zonRaw === null ? 0 : Math.abs(zonRaw);
    if (zon < SOLAR_NOISE) zon = 0;
    const huis = grid === null ? null : Math.max(0, grid + zon);
    const uitvoer = grid !== null && grid < 0 ? -grid : 0;
    const afname = grid !== null && grid > 0 ? grid : 0;

    // Aandeel van het verbruik dat uit eigen zon komt, en van de opwek dat zelf gebruikt wordt
    const zonDeel = huis && huis > 0 ? Math.min(1, zon / huis) : 0;
    const eigen = zon > 0 ? Math.min(1, Math.max(0, (zon - uitvoer) / zon)) : 0;
    this._geo = { zon, afname, uitvoer, huis, zonDeel };

    const nu = new Date();
    this._el('klok').textContent = `${String(nu.getHours()).padStart(2, '0')}:${String(nu.getMinutes()).padStart(2, '0')}`;
    this._el('pillen').innerHTML =
      `<span class="pil" title="Welk deel van het verbruik nu uit je eigen zonnepanelen komt">Eigen stroom nu <b>${Math.round(zonDeel * 100)} %</b></span>` +
      `<span class="pil" title="Welk deel van de opwek je zelf gebruikt in plaats van terug te leveren">Zon zelf gebruikt <b>${zon > 0 ? Math.round(eigen * 100) + ' %' : '0 %'}</b></span>`;

    // Zon en net
    this._el('zon').style.setProperty('--c', COLOR_SOLAR);
    this._el('zon').innerHTML =
      `<div class="kk"><span class="ic"><ha-icon icon="mdi:solar-power-variant"></ha-icon></span><span class="lb">Zonnepanelen</span></div>` +
      `<div class="gr">${big(zonRaw === null ? null : zon)}</div>` +
      `<span class="chip">${zon > 0 ? 'Opwek' : 'Geen opwek'}</span>` +
      (zon > 0 ? `<div class="reg">→ ${uitvoer > 0 ? `Huis <b>${fmtW(zon - uitvoer)}</b> · Net <b>${fmtW(uitvoer)}</b>` : `Huis <b>${fmtW(zon)}</b>`}</div>` : '');
    const netKleur = grid !== null && grid < 0 ? '#34d399' : COLOR_NET;
    this._el('net').style.setProperty('--c', netKleur);
    this._el('net').innerHTML =
      `<div class="kk"><span class="ic"><ha-icon icon="mdi:transmission-tower"></ha-icon></span><span class="lb">Net</span></div>` +
      `<div class="gr">${big(grid === null ? null : Math.abs(grid))}</div>` +
      `<span class="chip">${grid === null ? 'Onbekend' : grid < 0 ? 'Teruglevering' : 'Afname'}</span>`;

    // Prijs
    const prijs = this._num(PRICE_NOW), gem = this._num(PRICE_AVG), laag = this._num(PRICE_LOW), hoog = this._num(PRICE_HIGH);
    const kostNu = this._num(COST_NOW);
    const oordeel = prijs === null || gem === null ? '' : prijs < gem * 0.95 ? 'Goedkoop' : prijs > gem * 1.05 ? 'Duur' : 'Normaal';
    const prijsKleur = oordeel === 'Goedkoop' ? '#34d399' : oordeel === 'Duur' ? COLOR_NET : COLOR_PRICE;
    const pos = prijs !== null && laag !== null && hoog !== null && hoog > laag ? Math.min(100, Math.max(0, ((prijs - laag) / (hoog - laag)) * 100)) : null;
    this._el('prijs').style.setProperty('--c', prijsKleur);
    this._el('prijs').innerHTML =
      `<div class="kk"><span class="ic"><ha-icon icon="mdi:currency-eur"></ha-icon></span><span class="lb">Stroomprijs</span></div>` +
      `<div class="gr">${prijs === null ? '–' : fmtEur(prijs)}<small>/kWh</small></div>` +
      (oordeel ? `<span class="chip">${oordeel}</span>` : '') +
      (pos !== null ? `<div class="balk"><i style="left:${pos}%"></i></div><div class="balk-l"><span>Laagste ${fmtEur(laag)}</span><span>Gem. ${fmtEur(gem)}</span><span>Hoogste ${fmtEur(hoog)}</span></div>` : '') +
      (kostNu !== null ? `<div class="reg">Kost nu <b>${fmtEur(kostNu)}</b> per uur</div>` : '');

    // Water
    const waterNu = this._num(WATER_NOW);
    const waterVandaag = this._stats?.water ?? null;
    this._el('water').style.setProperty('--c', COLOR_WATER);
    this._el('water').innerHTML =
      `<div class="kk"><span class="ic"><ha-icon icon="mdi:water-outline"></ha-icon></span><span class="lb">Water</span></div>` +
      `<div class="gr">${waterNu === null ? '–' : waterNu.toFixed(waterNu < 10 ? 1 : 0).replace('.', ',')}<small>L/min</small></div>` +
      (waterVandaag !== null ? `<div class="vandaag"><b>${Math.round(waterVandaag * 1000)} L</b> vandaag</div>` : '') +
      `<span class="chip">${waterNu === null ? 'Onbekend' : waterNu > 0 ? 'Water loopt' : 'Dicht'}</span>`;

    const st = this._stats || {};
    const huisVandaag = st.imp != null ? Math.max(0, st.imp + (st.pv ?? 0) - (st.exp ?? 0)) : null;

    // Ring: aandeel zon en net van het verbruik, met kleine tussenruimtes
    const cx = 150, cy = 150, R = 124, C = 2 * Math.PI * R;
    const delen = huis ? [[zonDeel, COLOR_SOLAR], [1 - zonDeel, COLOR_NET]].filter(([d]) => d > 0.004) : [];
    let start = 0;
    const gap = delen.length > 1 ? 10 : 0;
    this._el('ring').innerHTML =
      `<circle cx="${cx}" cy="${cy}" r="${R + 17}" fill="none" stroke="rgba(255,255,255,.12)" stroke-width="1" stroke-dasharray="1 5"/>` +
      `<circle cx="${cx}" cy="${cy}" r="${R - 20}" fill="rgba(6,10,28,.75)" stroke="rgba(255,255,255,.1)" stroke-width="1.5"/>` +
      `<circle cx="${cx}" cy="${cy}" r="${R}" fill="none" stroke="rgba(255,255,255,.07)" stroke-width="13"/>` +
      delen.map(([d, kleur]) => {
        const len = Math.max(1, d * C - gap);
        const el = `<circle cx="${cx}" cy="${cy}" r="${R}" fill="none" stroke="${kleur}" stroke-width="13" stroke-linecap="round"
          stroke-dasharray="${len} ${C}" stroke-dashoffset="${-(start + gap / 2)}" transform="rotate(-90 ${cx} ${cy})"/>`;
        start += d * C;
        return el;
      }).join('');
    this._el('legenda').innerHTML =
      `<span><b style="color:${COLOR_SOLAR}">●</b> Zon ${Math.round(zonDeel * 100)} %</span><span><b style="color:${COLOR_NET}">●</b> Net ${Math.round((1 - zonDeel) * 100)} %</span>`;
    this._el('mid').innerHTML =
      `<ha-icon icon="mdi:home-lightning-bolt-outline"></ha-icon><div class="v">${big(huis)}</div><div class="l">HUISVERBRUIK</div>` +
      (huisVandaag !== null ? `<div class="dag"><b>${huisVandaag.toFixed(1).replace('.', ',')} kWh</b> vandaag</div>` : '');

    // Kamers
    this._rooms = ROOMS.map((room) => {
      const items = room.devices
        .map(([n, id]) => [n, this._num(id)])
        .filter(([, v]) => v !== null)
        .sort((a, b) => b[1] - a[1]);
      return { room, items, totaal: items.reduce((a, [, v]) => a + v, 0), kwh: this._roomKwh(room) };
    });
    const alleKwh = this._rooms.reduce((a, r) => a + (r.kwh ?? 0), 0);
    const periodeNaam = ROOM_PERIODS.find(([key]) => key === this._roomPeriod)?.[2] ?? '';
    // De kamers meten samen maar een deel van het huis (de rest hangt niet aan een gemeten stopcontact of lamp): dat erbij, zodat ze niet voor het huis doorgaan
    const gemeten = this._rooms.some((r) => r.kwh !== undefined && r.kwh !== null);
    const huisDag = this._roomPeriod === 'dag' && this._stats?.imp != null ? Math.max(0, this._stats.imp + (this._stats.pv ?? 0) - (this._stats.exp ?? 0)) : null;
    this._el('kamerlabel').textContent = gemeten
      ? `Verbruik per kamer · samen ${fmtKwh(alleKwh)}${huisDag !== null ? ` van de ${fmtKwh(huisDag)} van het huis` : ''}`
      : 'Verbruik per kamer';
    const kamersHtml = this._rooms.map(({ room, items, totaal, kwh }) => {
      const regels = items.slice(0, 4).map(([n, v]) =>
        `<div class="reg${v < 0.5 ? ' nul' : ''}"><i></i><span>${n}</span><b>${v < 10 ? v.toFixed(v < 0.5 ? 0 : 1).replace('.', ',') + ' W' : fmtW(v)}</b></div>`).join('');
      return `<div class="kaart kamer" style="--c:${room.color}" data-kamer="${ROOMS.indexOf(room)}" role="button" tabindex="0" aria-label="Details van ${room.name}">
        <div class="kk"><span class="ic"><ha-icon icon="${room.icon}"></ha-icon></span><span class="lb">${room.name}</span><ha-icon class="meer" icon="mdi:chevron-right"></ha-icon></div>
        <div class="gr">${big(totaal)}</div>
        <div class="kwh">${kwh === undefined ? '<span>verbruik laden…</span>' : kwh === null ? '<span>geen gegevens</span>' : `<b>${fmtKwh(kwh)}</b> <span>${periodeNaam}${alleKwh > 0 ? ` · ${Math.round((kwh / alleKwh) * 100)}%` : ''}</span>`}</div>
        ${regels || '<div class="reg nul">Geen metingen</div>'}</div>`;
    }).join('');
    // Alleen opnieuw tekenen als er iets anders staat: een kaart die de focus heeft (toetsenbord) moet die houden
    if (kamersHtml !== this._kamersHtml) { this._kamersHtml = kamersHtml; this._el('kamers').innerHTML = kamersHtml; }

    this._renderTiles();
    this._updateWashCard();
    this._drawLines();
  }

  _updateWashCard() {
    if (!this._washCard || !this._hass) return;
    const s = this._hass.states;
    const st = s['sensor.badkamer_wasmachine_machinestatus']?.state;
    const running = ['active', 'pause'].includes(st) || s['binary_sensor.badkamer_wasmachine_actief']?.state === 'on';
    const hide = running || s['binary_sensor.wasadvies_verbergen']?.state === 'on';
    this._washCard.style.display = hide ? 'none' : '';
  }

  /** Stippellijnen: zon en net naar de ring, van de ring naar elke kamer. Het element blijft staan zodat de animatie doorloopt. */
  _drawLines() {
    const svg = this._el?.('lijnen');
    if (!svg || !this._geo || !this._rooms) return;
    const wrap = this._el('wrap').getBoundingClientRect();
    if (!wrap.width || getComputedStyle(svg).display === 'none') return;
    const rel = (el) => {
      const r = el.getBoundingClientRect();
      return { l: r.left - wrap.left, r: r.right - wrap.left, t: r.top - wrap.top, b: r.bottom - wrap.top,
               cx: (r.left + r.right) / 2 - wrap.left, cy: (r.top + r.bottom) / 2 - wrap.top };
    };
    const ring = rel(this._el('ringkolom'));
    const rr = 150 * (ring.r - ring.l) / 300; // straal waar de lijnen de ring raken
    const at = (deg) => [ring.cx + Math.cos(deg * Math.PI / 180) * rr * 0.97, ring.cy + Math.sin(deg * Math.PI / 180) * rr * 0.97];
    const { zon, afname, uitvoer } = this._geo;
    const defs = [];

    const zonR = rel(this._el('zon')), netR = rel(this._el('net'));
    defs.push({ k: 'zon', a: [zonR.r, zonR.cy], b: at(205), h: 'h', kleur: COLOR_SOLAR, w: zon, terug: false });
    defs.push({ k: 'net', a: [netR.r, netR.cy], b: at(155), h: 'h', kleur: uitvoer > 0 ? '#34d399' : COLOR_NET, w: Math.max(afname, uitvoer), terug: uitvoer > 0 });

    const n = this._rooms.length;
    this._rooms.forEach(({ room, totaal }, i) => {
      const card = this._el('kamers').children[i];
      if (!card) return;
      const kr = rel(card);
      const deg = n === 1 ? 90 : 132 - (84 * i) / (n - 1); // schermhoek: 90 = onderaan, groter = links
      defs.push({ k: `r${i}`, a: at(deg), b: [kr.cx, kr.t], h: 'v', kleur: room.color, w: totaal, terug: false });
    });

    for (const d of defs) {
      let p = svg.querySelector(`path[data-k="${d.k}"]`);
      if (!p) { p = document.createElementNS('http://www.w3.org/2000/svg', 'path'); p.dataset.k = d.k; svg.appendChild(p); }
      const [x1, y1] = d.a, [x2, y2] = d.b;
      const c = d.h === 'h'
        ? [(x2 - x1) * 0.55, 0, -(x2 - x1) * 0.15, (y2 - y1) * 0.1]
        : [0, (y2 - y1) * 0.5, 0, -(y2 - y1) * 0.5];
      p.setAttribute('d', `M${x1.toFixed(1)} ${y1.toFixed(1)} C${(x1 + c[0]).toFixed(1)} ${(y1 + c[1]).toFixed(1)} ${(x2 + c[2]).toFixed(1)} ${(y2 + c[3]).toFixed(1)} ${x2.toFixed(1)} ${y2.toFixed(1)}`);
      p.setAttribute('stroke', d.kleur);
      p.classList.toggle('aan', d.w >= 1);
      p.classList.toggle('terug', d.terug);
      p.style.setProperty('--d', `${Math.max(0.9, 3.4 - d.w / 1200).toFixed(2)}s`);
    }
  }

  _renderTiles() {
    const s = this._stats || {};
    const imp = s.imp ?? null, exp = s.exp ?? null, pv = s.pv ?? null;
    const huis = imp !== null ? imp + (pv ?? 0) - (exp ?? 0) : null;
    const eigen = huis && huis > 0 && imp !== null ? Math.max(0, Math.min(1, 1 - imp / huis)) : null;
    const standby = this._num(STANDBY);
    const t = (kleur, label, val, pad) =>
      `<div class="tegel" style="--c:${kleur}" data-pad="${pad}"><div class="t"><i></i>${label}</div><div class="w">${val}</div></div>`;
    const kwh = (v) => (v === null ? '–' : `${v.toFixed(1).replace('.', ',')}<small>kWh</small>`);
    this._el('tegels').innerHTML =
      t(COLOR_SOLAR, 'Zon vandaag', kwh(pv), '/dashboard-huis/energie-verbruik') +
      t(COLOR_NET, 'Van het net', kwh(imp), '/dashboard-huis/energie-verbruik') +
      t('#34d399', 'Teruggeleverd', kwh(exp), '/dashboard-huis/energie-verbruik') +
      t(COLOR_HOME, 'Verbruik huis', kwh(huis), '/dashboard-huis/energie-verbruik') +
      t('#8b8cff', 'Eigen stroom', eigen === null ? '–' : `${Math.round(eigen * 100)}<small>%</small>`, '/dashboard-huis/energie-verbruik') +
      t(COLOR_PRICE, 'Kosten vandaag', fmtEur(this._num(COST_DAY)), '/dashboard-huis/energie-kosten') +
      t(COLOR_PRICE, 'Kosten maand', fmtEur(this._num(COST_MONTH)), '/dashboard-huis/energie-kosten') +
      t('#94a3b8', 'Sluipverbruik', standby === null ? '–' : `${Math.round(standby)}<small>W</small>`, '/dashboard-huis/energie-verbruik');
  }

  /** Opent het detail van een kamer (per apparaat verbruik en kosten, met een periode om te kiezen en te vergelijken): www/kamer.js, pas geladen bij de eerste keer. */
  async _openRoom(i) {
    const room = ROOMS[i];
    if (!room || document.querySelector('huis-kamer')) return;
    try {
      const module = await import('/local/huis/kamer.js?v=2');
      const el = document.createElement('huis-kamer');
      el.room = { name: room.name, icon: room.icon, color: room.color, devices: room.devices };
      el.value = module.specFor(this._roomPeriod);
      document.body.append(el);
    } catch (e) {
      console.warn('huis-energiestroom: het detail van de kamer is niet te laden', e);
    }
  }

  /** Het verbruik van een kamer over de gekozen periode (kWh): undefined zolang dat geladen wordt, null als er geen gegevens van zijn. */
  _roomKwh(room) {
    const stats = this._roomStats?.[this._roomPeriod];
    if (!stats) return undefined;
    const values = room.devices.map(([, , energy]) => stats.kwh[energy]).filter((v) => v !== null && v !== undefined);
    return values.length ? values.reduce((a, v) => a + v, 0) : null;
  }

  /** Haalt het verbruik per apparaat over de gekozen periode op (de teller van elk apparaat, per uur of per dag) en onthoudt het even. */
  async _loadRoomStats() {
    const period = this._roomPeriod;
    const cached = this._roomStats?.[period];
    if ((cached && Date.now() - cached.at < ROOM_STATS_MAX_AGE) || this._roomLoading === period) return;
    this._roomLoading = period;
    try {
      const start = new Date(); start.setHours(0, 0, 0, 0);
      if (period === 'week') start.setDate(start.getDate() - 6);
      else if (period === 'maand') start.setDate(start.getDate() - 29);
      else if (period === 'jaar') start.setMonth(0, 1);
      const ids = ROOMS.flatMap((r) => r.devices.map(([, , energy]) => energy));
      const r = await this._hass.callWS({
        type: 'recorder/statistics_during_period', start_time: start.toISOString(),
        statistic_ids: ids, period: period === 'dag' ? 'hour' : 'day', types: ['change'],
      });
      const kwh = {};
      ids.forEach((id) => { kwh[id] = r[id] ? r[id].reduce((a, x) => a + (x.change || 0), 0) : null; });
      this._roomStats[period] = { at: Date.now(), kwh };
      this._update();
    } catch (e) {
      console.warn('huis-energiestroom: verbruik per kamer niet beschikbaar', e);
      this._roomStats[period] = { at: Date.now(), kwh: {} };
    } finally {
      this._roomLoading = null;
    }
  }

  async _loadStats() {
    this._statsAt = Date.now();
    try {
      const start = new Date(); start.setHours(0, 0, 0, 0);
      const r = await this._hass.callWS({
        type: 'recorder/statistics_during_period', start_time: start.toISOString(),
        statistic_ids: [STAT_IMPORT, STAT_EXPORT, STAT_PV, STAT_WATER], period: 'hour', types: ['change'],
      });
      const sum = (id) => (r[id] ? r[id].reduce((a, x) => a + (x.change || 0), 0) : null);
      this._stats = { imp: sum(STAT_IMPORT), exp: sum(STAT_EXPORT), pv: sum(STAT_PV), water: sum(STAT_WATER) };
      this._renderTiles();
      this._update();
    } catch (e) {
      console.warn('huis-energiestroom: statistieken niet beschikbaar', e);
    }
  }
}

if (!customElements.get('huis-energiestroom')) customElements.define('huis-energiestroom', HuisEnergiestroom);
