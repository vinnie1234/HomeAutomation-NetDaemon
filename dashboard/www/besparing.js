// Besparing: wat de zonnepanelen opleveren, hoe slim je stroom gebruikt en wat de wasmachine op een ander moment had gescheeld.
//
// Alles komt uit de uurstatistieken van Home Assistant (afname, teruglevering, opwek, de uurprijzen van ANWB en de wasmachine) en wordt hier
// berekend; er is niets van bijgehouden. De prijzen gaan terug tot het begin van de ANWB-sensor, dus dat is ook het begin van "Alles".
//
// Het element <huis-besparing> toont het; de rekenregels staan los als functies, zodat ze getest kunnen worden (besparing.test.mjs).
// Gebruik (zie de template besparing_pagina in templates/button_card_templates.yaml): import('/local/huis/besparing.js?v=1') en <huis-besparing></huis-besparing>.
// ?v= ophogen na een wijziging van dit bestand.

export const IDS = {
  import: 'sensor.p1_meter_3c39e72a64e8_total_power_import',
  export: 'sensor.p1_meter_3c39e72a64e8_total_power_export',
  solar: 'sensor.p1_meter_energie_export', // de opwek van de zonnepanelen (kWh), ondanks de naam
  price: 'sensor.anwb_electricity_all_in_price_current',
  market: 'sensor.anwb_electricity_market_price_current',
  wash: 'sensor.badkamer_wasmachine_energie'
};

export const HOUR = 3600000;

// De regels voor een wasbeurt op een ander moment, dezelfde als het wasadvies (template wash_advice): niet voor 08:00 beginnen en klaar voor middernacht,
// en alles op dezelfde dag. Een beurt is één blok: de machine staat aan of uit, hij kan niet over meerdere dagen verdeeld worden.
export const EARLIEST_START = 8;
export const LATEST_END = 24;

/** Een uur met minstens zoveel verbruik van de wasmachine hoort bij een beurt (de teller loopt in stappen van 0,1 kWh). */
const ACTIVE_KWH = 0.05;
/** Zoveel uur zonder verbruik kan er in een beurt zitten (een pauze tussen wassen en drogen) zonder dat het twee beurten worden. */
const MAX_GAP_HOURS = 1;

const dutchParts = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Amsterdam', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', hourCycle: 'h23' });

/** De Nederlandse dag ("2026-12-02") en het uur (0 tot en met 23) van een tijdstip. */
export function dutch(ts) {
  const parts = Object.fromEntries(dutchParts.formatToParts(ts).map(p => [p.type, p.value]));
  return { day: `${parts.year}-${parts.month}-${parts.day}`, hour: Number(parts.hour) };
}

const toMs = value => (typeof value === 'number' ? (value > 1e11 ? value : value * 1000) : Date.parse(value));
const positive = value => Math.max(0, value);

/**
 * Zet de statistieken van Home Assistant om in uren waarin alles bekend is: prijs, afname, teruglevering en opwek. Een uur waarvan er iets ontbreekt
 * (bijvoorbeeld zonder prijs) telt niet mee, want dan klopt een som niet.
 * @param {Object<string, {start: number|string, change?: number|null, mean?: number|null}[]>} stats per statistiek-id
 * @returns {{t: number, imp: number, exp: number, pv: number, price: number, market: number, wash: number}[]} oplopend op tijd
 */
export function hoursFrom(stats) {
  const series = (id, field) => new Map((stats[id] ?? []).filter(row => row[field] != null).map(row => [toMs(row.start), row[field]]));
  const imp = series(IDS.import, 'change');
  const exp = series(IDS.export, 'change');
  const pv = series(IDS.solar, 'change');
  const price = series(IDS.price, 'mean');
  const market = series(IDS.market, 'mean');
  const wash = series(IDS.wash, 'change');
  return [...price.keys()]
    .filter(t => imp.has(t) && exp.has(t) && pv.has(t) && market.has(t))
    .sort((a, b) => a - b)
    .map(t => ({ t, imp: positive(imp.get(t)), exp: positive(exp.get(t)), pv: positive(pv.get(t)), price: price.get(t), market: market.get(t), wash: positive(wash.get(t) ?? 0) }));
}

/**
 * Wat de zonnepanelen opleverden. Zelf gebruikt is wat er opgewekt werd en niet teruggeleverd; dat hoefde je niet van het net te kopen en is dus
 * zoveel waard als de stroomprijs (alles inbegrepen) van dat uur. Teruglevering wordt tegen de marktprijs gerekend: wat je er echt voor krijgt hangt
 * van je contract af, dus dat is een schatting.
 */
export function solarSummary(hours) {
  const sum = fn => hours.reduce((total, h) => total + fn(h), 0);
  const self = h => positive(h.pv - h.exp);
  const pv = sum(h => h.pv);
  const exported = sum(h => h.exp);
  const imported = sum(h => h.imp);
  const selfUsed = sum(self);
  const saved = sum(h => self(h) * h.price);
  const cost = sum(h => h.imp * h.price);
  return {
    hours: hours.length,
    pv,
    selfUsed,
    exported,
    exportValue: sum(h => h.exp * h.market),
    imported,
    saved,
    cost,
    withoutSolar: cost + saved,
    selfShare: pv > 0 ? selfUsed / pv : null,
    homeShare: imported + selfUsed > 0 ? selfUsed / (imported + selfUsed) : null
  };
}

/**
 * Hoe slim de afname over de uren verdeeld was: de gemiddelde prijs die je betaalde per afgenomen kWh, tegenover het gemiddelde uurtarief (elk uur
 * even zwaar). Is het eerste lager, dan nam je vaker af als stroom goedkoop was; het verschil maal de afname is wat dat opleverde (of kostte).
 */
export function priceUsage(hours) {
  const imported = hours.reduce((total, h) => total + h.imp, 0);
  const cost = hours.reduce((total, h) => total + h.imp * h.price, 0);
  if (!hours.length || imported <= 0) return null;
  const paid = cost / imported;
  const average = hours.reduce((total, h) => total + h.price, 0) / hours.length;
  return { paid, average, effect: imported * (average - paid), imported };
}

/**
 * De wasbeurten: uren achter elkaar waarin de wasmachine stroom gebruikt (met ten hoogste een uur pauze ertussen) vormen één beurt.
 * @returns {{first: number, length: number, profile: number[]}[]} per beurt het eerste uur, het aantal uur en het verbruik per uur (kWh)
 */
export function washRuns(hours) {
  const byT = new Map(hours.map(h => [h.t, h]));
  const runs = [];
  let current = null;
  for (const h of hours.filter(x => x.wash >= ACTIVE_KWH)) {
    if (current && h.t - current.last <= (MAX_GAP_HOURS + 1) * HOUR) current.last = h.t;
    else runs.push(current = { first: h.t, last: h.t });
  }
  return runs.map(run => {
    const length = (run.last - run.first) / HOUR + 1;
    const profile = Array.from({ length }, (_, i) => byT.get(run.first + i * HOUR)?.wash ?? null);
    return { first: run.first, length, profile };
  }).filter(run => run.profile.every(x => x !== null));
}

/**
 * Wat een wasbeurt kostte, en wat hij op het goedkoopste moment van dezelfde dag had gekost, met hetzelfde verloop per uur.
 * <p>
 * Een kWh kost de stroomprijs van dat uur, behalve als er in dat uur zonnestroom over was (meer teruggeleverd dan afgenomen, zonder de wasmachine
 * erbij gerekend): dan kost hij alleen de teruglevering die je misloopt, de marktprijs. Zo loont wassen op een zonnig moment ook.
 * </p>
 * @param {{t: number, imp: number, exp: number, price: number, market: number}[]} hours
 * @param {{first: number, length: number, profile: number[]}} run
 * @returns {{first: number, length: number, kwh: number, actual: number, best: number, bestStart: number, saving: number}|null} null als er te weinig prijzen zijn
 */
export function analyseRun(hours, run) {
  const byT = new Map(hours.map(h => [h.t, h]));
  const actualKwh = new Map(run.profile.map((x, i) => [run.first + i * HOUR, x]));
  const costAt = start => {
    let cost = 0;
    for (let i = 0; i < run.length; i++) {
      const h = byT.get(start + i * HOUR);
      if (!h) return null;
      const surplus = positive(h.exp - h.imp + (actualKwh.get(h.t) ?? 0));
      const fromSurplus = Math.min(run.profile[i], surplus);
      cost += fromSurplus * h.market + (run.profile[i] - fromSurplus) * h.price;
    }
    return cost;
  };

  const actual = costAt(run.first);
  if (actual === null) return null;
  const day = dutch(run.first).day;
  let best = { cost: actual, start: run.first };
  for (const h of hours) {
    const local = dutch(h.t);
    if (local.day !== day || local.hour < EARLIEST_START || local.hour + run.length > LATEST_END) continue;
    const cost = costAt(h.t);
    if (cost !== null && cost < best.cost - 1e-9) best = { cost, start: h.t };
  }
  return {
    first: run.first, length: run.length, kwh: run.profile.reduce((a, b) => a + b, 0),
    actual, best: best.cost, bestStart: best.start, saving: actual - best.cost
  };
}

/**
 * De wasbeurten van volle dagen met wat ze hadden kunnen schelen. De dag van vandaag telt niet mee: de rest van de dag is nog niet gemeten.
 * @param {number} now het huidige tijdstip, voor de dag van vandaag
 */
export function washSummary(hours, now = Date.now()) {
  const today = dutch(now).day;
  const runs = washRuns(hours).filter(run => dutch(run.first).day < today);
  const analysed = runs.map(run => analyseRun(hours, run)).filter(Boolean);
  return {
    runs: analysed,
    kwh: analysed.reduce((a, r) => a + r.kwh, 0),
    actual: analysed.reduce((a, r) => a + r.actual, 0),
    best: analysed.reduce((a, r) => a + r.best, 0),
    saving: analysed.reduce((a, r) => a + r.saving, 0)
  };
}

// ---- vergelijken

/**
 * Het verschil tussen twee waarden en of dat goed of slecht is.
 * @param {number|null} a de periode die je bekijkt
 * @param {number|null} b de periode waarmee je vergelijkt
 * @param {'higher'|'lower'|null} good wat beter is: hoger, lager, of geen oordeel
 * @returns {{diff: number, pct: number|null, tone: 'good'|'bad'|'neutral'}|null} null als een van beide ontbreekt
 */
export function delta(a, b, good = null) {
  if (a === null || a === undefined || b === null || b === undefined || Number.isNaN(a) || Number.isNaN(b)) return null;
  const diff = a - b;
  const pct = Math.abs(b) > 1e-9 ? diff / Math.abs(b) : null;
  const tone = Math.abs(diff) < 1e-9 || !good ? 'neutral' : (diff > 0) === (good === 'higher') ? 'good' : 'bad';
  return { diff, pct, tone };
}

/** Een waarde per dag: de periodes hoeven niet even lang te zijn. Null zonder uren met gegevens. */
export const perDay = (value, hours) => (hours > 0 && value !== null && value !== undefined ? value / (hours / 24) : null);

/** Of twee periodes zo verschillend van lengte zijn dat de totalen niet direct te vergelijken zijn (meer dan 5%). */
export const unequalLength = (hoursA, hoursB) => Math.max(hoursA, hoursB) > 0 && Math.abs(hoursA - hoursB) / Math.max(hoursA, hoursB) > 0.05;

/** Alles wat de kaarten laten zien over een reeks uren. */
export function metricsOf(hours, now = Date.now()) {
  return { hours: hours.length, solar: solarSummary(hours), usage: priceUsage(hours), wash: washSummary(hours, now) };
}

// ---- het element

import './perioden.js?v=2';

const GOLD = '#ffc83d';
const GREEN = '#4ade80';
const RED = '#ff6b6b';
const BLUE = '#5b9dff';

const euro = value => `€ ${value.toLocaleString('nl-NL', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
const kwh = value => `${value.toLocaleString('nl-NL', { minimumFractionDigits: 1, maximumFractionDigits: 1 })} kWh`;
const cents = value => `${(value * 100).toLocaleString('nl-NL', { minimumFractionDigits: 1, maximumFractionDigits: 1 })} ct`;
const percent = value => `${Math.round(value * 100)}%`;
const count = value => String(Math.round(value));
const esc = text => String(text ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const dayLabel = ts => new Date(ts).toLocaleDateString('nl-NL', { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'Europe/Amsterdam' });
const timeLabel = ts => new Date(ts).toLocaleTimeString('nl-NL', { hour: '2-digit', minute: '2-digit', timeZone: 'Europe/Amsterdam' });
const shortLabel = range => range.label.replace(/ \(.*\)$/, '');

/** Een verschil als tekst met teken: "+ € 3,20 (+12%)". */
export function deltaText(d, fmt, points = false) {
  if (!d) return '–';
  const sign = d.diff > 0 ? '+' : d.diff < 0 ? '−' : '';
  const amount = points ? `${Math.round(Math.abs(d.diff) * 100)} pp` : fmt(Math.abs(d.diff));
  const pct = !points && d.pct !== null && Math.abs(d.diff) >= 1e-9 ? ` (${d.pct > 0 ? '+' : '−'}${Math.round(Math.abs(d.pct) * 100)}%)` : '';
  return `${sign}${sign ? ' ' : ''}${amount}${pct}`;
}

// De regels van de kaarten: wat er staat, waar het vandaan komt, hoe het getoond wordt en wat beter is (om het verschil groen of rood te kleuren).
const SOLAR_ROWS = [
  { label: 'Opgewekt', get: m => m.solar.pv, fmt: kwh },
  { label: 'Zelf gebruikt', get: m => m.solar.selfUsed, fmt: kwh, good: 'higher' },
  { label: 'Aandeel zelf gebruikt', get: m => m.solar.selfShare, fmt: percent, good: 'higher', points: true },
  { label: 'Teruggeleverd', get: m => m.solar.exported, fmt: kwh },
  { label: 'Teruglevering (schatting)', get: m => m.solar.exportValue, fmt: euro },
  { label: 'Van het net afgenomen', get: m => m.solar.imported, fmt: kwh, good: 'lower' },
  { label: 'Kosten van de afname', get: m => m.solar.cost, fmt: euro, good: 'lower' },
  { label: 'Zonder zonnepanelen betaald', get: m => m.solar.withoutSolar, fmt: euro },
  { label: 'Bespaard per dag', get: m => perDay(m.solar.saved, m.hours), fmt: euro, good: 'higher', onlyUnequal: true },
  { label: 'Kosten afname per dag', get: m => perDay(m.solar.cost, m.hours), fmt: euro, good: 'lower', onlyUnequal: true }
];
const USAGE_ROWS = [
  { label: 'Betaald per kWh afname', get: m => m.usage?.paid ?? null, fmt: cents, good: 'lower' },
  { label: 'Gemiddeld uurtarief', get: m => m.usage?.average ?? null, fmt: cents },
  { label: 'Verschil met het gemiddelde', get: m => (m.usage ? m.usage.paid - m.usage.average : null), fmt: cents, good: 'lower' }
];
const WASH_ROWS = [
  { label: 'Wasbeurten', get: m => m.wash.runs.length, fmt: count },
  { label: 'Verbruik', get: m => m.wash.kwh, fmt: kwh },
  { label: 'Kostte', get: m => m.wash.actual, fmt: euro },
  { label: 'Had te besparen', get: m => m.wash.saving, fmt: euro, good: 'lower' }
];

const STYLE = `
  /* pointer-events: een button-card zonder eigen tik-actie is 'disabled' en zet klikken uit voor alles erin; de knoppen moeten werken */
  :host { display: block; pointer-events: auto; color: var(--primary-text-color, #fff); text-align: left; white-space: normal; }
  * { box-sizing: border-box; }
  .wrap { display: flex; flex-direction: column; gap: 16px; }
  .keuze { border-radius: 16px; padding: 12px 14px; background: rgba(255,255,255,0.04); border: 1px solid rgba(255,255,255,0.1); }
  /* De kaarten naast elkaar zolang er plek is (minstens 340px breed, bij vergelijken 440px), anders onder elkaar; altijd met ruimte ertussen */
  .body { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(340px, 100%), 1fr)); gap: 16px; align-items: start; }
  .body.vergelijk { grid-template-columns: repeat(auto-fit, minmax(min(440px, 100%), 1fr)); }
  .card { border-radius: 16px; padding: 14px 16px; background: color-mix(in srgb, var(--c) 9%, transparent); border: 1px solid color-mix(in srgb, var(--c) 40%, transparent); }
  .card h3 { margin: 0 0 6px; font-size: 12.5px; letter-spacing: 0.12em; text-transform: uppercase; opacity: 0.75; display: flex; align-items: center; gap: 8px; }
  .card h3 ha-icon { --mdc-icon-size: 18px; color: var(--c); }
  .big { font-size: 30px; font-weight: 700; color: var(--c); line-height: 1.15; }
  .big small { font-size: 13px; font-weight: 400; opacity: 0.75; margin-left: 8px; color: var(--primary-text-color, #fff); }
  .sub { font-size: 13px; opacity: 0.8; margin-top: 2px; }
  .rows { margin-top: 10px; display: flex; flex-direction: column; gap: 4px; font-size: 14px; }
  .rows > div { display: flex; justify-content: space-between; gap: 12px; }
  .rows b { font-variant-numeric: tabular-nums; }
  .rows.cmp > div { display: grid; grid-template-columns: minmax(0, 1fr) 92px 92px minmax(96px, auto); gap: 8px; align-items: baseline; }
  .rows.cmp b, .rows.cmp .kop span { text-align: right; }
  .rows.cmp .kop { font-size: 12px; opacity: 0.7; border-bottom: 1px solid rgba(255,255,255,0.12); padding-bottom: 4px; }
  .rows.cmp .kop span { font-weight: 600; }
  .rows.cmp b.b { font-weight: 500; opacity: 0.85; }
  .rows.cmp b.d { font-size: 13px; }
  .good { color: ${GREEN}; } .bad { color: ${RED}; } .neutral { opacity: 0.8; }
  .note { font-size: 12px; opacity: 0.65; margin-top: 10px; line-height: 1.4; }
  .body > .note { grid-column: 1 / -1; margin: 0; }
  .waarschuwing { grid-column: 1 / -1; font-size: 13px; padding: 10px 12px; border-radius: 12px; background: rgba(255,176,96,0.12); border: 1px solid rgba(255,176,96,0.4); }
  .runs { margin-top: 10px; display: flex; flex-direction: column; gap: 6px; }
  .run { display: grid; grid-template-columns: 1fr auto; gap: 2px 10px; padding: 8px 10px; border-radius: 12px; background: rgba(255,255,255,0.05); font-size: 13px; }
  .run .when { font-weight: 600; }
  .run .gain { text-align: right; font-weight: 700; color: ${GREEN}; font-variant-numeric: tabular-nums; }
  .run .gain.none { color: inherit; opacity: 0.6; font-weight: 400; }
  .run .detail { grid-column: 1 / -1; opacity: 0.75; font-size: 12px; }
  .state { grid-column: 1 / -1; text-align: center; padding: 18px; opacity: 0.75; }
`;

if (typeof HTMLElement !== 'undefined') {
  class HuisBesparing extends HTMLElement {
    constructor() {
      super();
      this._cache = new Map();
      this._request = 0;
      this.attachShadow({ mode: 'open' });
    }

    get _hass() { return document.querySelector('home-assistant')?.hass; }

    connectedCallback() {
      this.shadowRoot.innerHTML = `<style>${STYLE}</style><div class="wrap">
        <div class="keuze"><huis-periode standaard="maand"></huis-periode></div>
        <div class="body" role="status" aria-live="polite"></div></div>`;
      this._body = this.shadowRoot.querySelector('.body');
      // De kiezer geeft de eerste keuze door zodra hij er is; dat start het laden
      this.shadowRoot.querySelector('huis-periode').addEventListener('periode', e => this._choose(e.detail));
    }

    /** Het begin van een periode als tijdstip; bij "alles" het begin van de prijzen. */
    async _startOf(range) {
      if (range.start !== null) return range.start;
      const first = await this._hass.callWS({ type: 'recorder/statistics_during_period', start_time: '2024-01-01T00:00:00Z', statistic_ids: [IDS.price], period: 'month', types: ['mean'] });
      const start = first[IDS.price]?.[0]?.start;
      return start ? toMs(start) : Date.now() - 30 * 24 * HOUR;
    }

    /** De uren van een periode (met prijs en metingen), een paar minuten onthouden. */
    async _hoursOf(range) {
      const start = await this._startOf(range);
      const key = `${start}-${range.until}`;
      const hit = this._cache.get(key);
      if (hit && Date.now() - hit.at < 5 * 60000) return hit.hours;
      const stats = await this._hass.callWS({
        type: 'recorder/statistics_during_period', start_time: new Date(start).toISOString(), end_time: new Date(range.until).toISOString(),
        statistic_ids: Object.values(IDS), period: 'hour', types: ['change', 'mean']
      });
      const hours = hoursFrom(stats);
      this._cache.set(key, { at: Date.now(), hours });
      return hours;
    }

    async _choose({ a, b }) {
      const request = ++this._request;
      if (!a || (!b && this.shadowRoot.querySelector('huis-periode').current().compare.mode !== 'uit')) {
        this._body.className = 'body';
        this._body.innerHTML = '<div class="state">Kies een begin- en einddatum.</div>';
        return;
      }
      this._body.innerHTML = '<div class="state">Laden…</div>';
      try {
        const [hoursA, hoursB] = await Promise.all([this._hoursOf(a), b ? this._hoursOf(b) : Promise.resolve(null)]);
        if (request !== this._request) return;
        this._draw({ range: a, hours: hoursA }, b ? { range: b, hours: hoursB } : null);
      } catch (error) {
        if (request === this._request) this._body.innerHTML = `<div class="state">De statistieken zijn niet op te halen: ${esc(error?.message ?? 'onbekende fout')}</div>`;
      }
    }

    _draw(a, b) {
      this._body.className = b ? 'body vergelijk' : 'body';
      if (!a.hours.length) { this._body.innerHTML = `<div class="state">Er zijn geen uren met prijs en meting in ${esc(shortLabel(a.range))}.</div>`; return; }
      const ma = metricsOf(a.hours);
      const mb = b?.hours.length ? metricsOf(b.hours) : null;
      const labels = { a: shortLabel(a.range), b: b ? shortLabel(b.range) : '' };
      const warnings = [];
      if (b && !mb) warnings.push(`Er zijn geen uren met prijs en meting in ${esc(labels.b)}, dus er valt niets mee te vergelijken.`);
      if (mb && unequalLength(ma.hours, mb.hours)) {
        warnings.push(`${esc(labels.a)} beslaat ${(ma.hours / 24).toLocaleString('nl-NL', { maximumFractionDigits: 1 })} dagen en ${esc(labels.b)} ${(mb.hours / 24).toLocaleString('nl-NL', { maximumFractionDigits: 1 })} dagen aan gegevens: kijk naar de regels per dag.`);
      }
      this._body.innerHTML = [
        ...warnings.map(text => `<div class="waarschuwing">${text}</div>`),
        this._solarCard(ma, mb, labels),
        this._usageCard(ma, mb, labels),
        this._washCard(ma, mb, labels),
        `<p class="note">${ma.hours} uur aan metingen en prijzen in ${esc(labels.a)}, van ${dayLabel(a.hours[0].t)} tot ${dayLabel(a.hours[a.hours.length - 1].t)}${mb ? `; ${mb.hours} uur in ${esc(labels.b)}` : ''}.</p>`
      ].join('');
    }

    /** De regels van een kaart: één kolom, of bij vergelijken de periode, de andere periode en het verschil. */
    _rows(defs, ma, mb, labels) {
      const used = defs.filter(def => !def.onlyUnequal || (mb && unequalLength(ma.hours, mb.hours)));
      const value = (def, m) => { const v = def.get(m); return v === null || v === undefined || Number.isNaN(v) ? null : v; };
      if (!mb) {
        return `<div class="rows">${used.map(def => { const v = value(def, ma); return `<div><span>${def.label}</span><b>${v === null ? '–' : def.fmt(v)}</b></div>`; }).join('')}</div>`;
      }
      const head = `<div class="kop"><span></span><span>${esc(labels.a)}</span><span>${esc(labels.b)}</span><span>Verschil</span></div>`;
      return `<div class="rows cmp">${head}${used.map(def => {
        const va = value(def, ma), vb = value(def, mb), d = delta(va, vb, def.good);
        return `<div><span>${def.label}</span><b>${va === null ? '–' : def.fmt(va)}</b><b class="b">${vb === null ? '–' : def.fmt(vb)}</b><b class="d ${d?.tone ?? 'neutral'}">${deltaText(d, def.fmt, def.points)}</b></div>`;
      }).join('')}</div>`;
    }

    _solarCard(ma, mb, labels) {
      const s = ma.solar;
      const d = mb ? delta(s.saved, mb.solar.saved, 'higher') : null;
      return `<div class="card" style="--c:${GOLD}"><h3><ha-icon icon="mdi:solar-power-variant"></ha-icon>Zonnepanelen</h3>
        <div class="big">${euro(s.saved)}${mb ? `<small>${esc(labels.b)}: ${euro(mb.solar.saved)}</small>` : ''}</div>
        <div class="sub">bespaard doordat je eigen zonnestroom gebruikte${mb ? ` · <span class="${d?.tone ?? 'neutral'}">${deltaText(d, euro)}</span> ten opzichte van ${esc(labels.b)}` : ''}</div>
        ${this._rows(SOLAR_ROWS, ma, mb, labels)}
        <div class="note">Bespaard is de zelf gebruikte zonnestroom maal de stroomprijs van dat uur, alles inbegrepen. Teruglevering is gerekend tegen de marktprijs; wat je er echt voor krijgt hangt van je contract af.</div></div>`;
    }

    _usageCard(ma, mb, labels) {
      const u = ma.usage;
      if (!u) return '';
      const difference = u.paid - u.average; // positief: je afname was gemiddeld duurder dan het gemiddelde uurtarief
      const cheaper = difference <= 0;
      return `<div class="card" style="--c:${cheaper ? GREEN : BLUE}"><h3><ha-icon icon="mdi:clock-check-outline"></ha-icon>Wanneer je stroom afneemt</h3>
        <div class="big">${cheaper ? '−' : '+'} ${cents(Math.abs(difference))}${mb?.usage ? `<small>${esc(labels.b)}: ${mb.usage.paid - mb.usage.average <= 0 ? '−' : '+'} ${cents(Math.abs(mb.usage.paid - mb.usage.average))}</small>` : ''}</div>
        <div class="sub">per kWh ${cheaper ? 'goedkoper' : 'duurder'} dan het gemiddelde uurtarief${Math.abs(u.effect) >= 0.005 ? `, dat is ${euro(Math.abs(u.effect))} ${cheaper ? 'voordeel' : 'extra'} in deze periode` : ''}</div>
        ${this._rows(USAGE_ROWS, ma, mb, labels)}
        <div class="note">Zo vergeleken met stroom die gelijkmatig over alle uren is afgenomen. Een klein plusje is gewoon normaal: de avond is duur en dan gebruikt iedereen het meest. Wat je overdag zelf opwekt en gebruikt telt hier niet mee.</div></div>`;
    }

    _washCard(ma, mb, labels) {
      const w = ma.wash;
      const runs = [...w.runs].sort((x, y) => y.first - x.first).slice(0, 8);
      const list = runs.map(r => {
        const better = r.saving >= 0.005;
        return `<div class="run"><span class="when">${dayLabel(r.first)} · ${timeLabel(r.first)} · ${r.length} uur</span>
          <span class="gain${better ? '' : ' none'}">${better ? `− ${euro(r.saving)}` : 'al goed'}</span>
          <span class="detail">${kwh(r.kwh)} kostte ${euro(r.actual)}${better ? `; om ${timeLabel(r.bestStart)} starten had ${euro(r.best)} gekost` : ', het goedkoopste moment van die dag'}</span></div>`;
      }).join('');
      return `<div class="card" style="--c:${BLUE}"><h3><ha-icon icon="mdi:washing-machine"></ha-icon>Wasmachine op een ander moment</h3>
        ${w.runs.length ? `<div class="big">${euro(w.saving)}${mb ? `<small>${esc(labels.b)}: ${euro(mb.wash.saving)}</small>` : ''}</div><div class="sub">had je kunnen besparen over ${w.runs.length} ${w.runs.length === 1 ? 'beurt' : 'beurten'} die samen ${euro(w.actual)} kostten (${kwh(w.kwh)})${w.actual > 0 && w.saving / w.actual < 0.1 ? '. Je draait al op goede momenten.' : ''}</div>
        ${this._rows(WASH_ROWS, ma, mb, labels)}
        <div class="runs">${list}</div>` : '<div class="sub">Geen volledige wasbeurten in deze periode. De beurten van vandaag tellen morgen mee, als de hele dag gemeten is.</div>'}
        <div class="note">Per beurt is gekeken naar elk moment van dezelfde dag waarop hij helemaal had kunnen draaien: niet voor ${EARLIEST_START}:00 beginnen, klaar voor middernacht, en in één stuk, want de machine staat aan of uit. Het stroomverbruik per uur blijft hetzelfde. Een uur met zonnestroom over kost alleen de gemiste teruglevering.</div></div>`;
    }
  }

  if (typeof customElements !== 'undefined' && !customElements.get('huis-besparing')) customElements.define('huis-besparing', HuisBesparing);
}
