// Kamer: het detail van een kamer uit de kaart Energiestroom. Per apparaat wat het verbruikte, wat dat kostte en hoe zwaar het was, over een periode die je kiest
// (of twee periodes naast elkaar), met dezelfde periodekiezer als de pagina Besparing (perioden.js).
//
// Het venster <huis-kamer> opent over het dashboard heen; de kaart Energiestroom zet het erbij met de kamer (de apparaten en hun tellers staan daar in ROOMS):
//   const el = document.createElement('huis-kamer'); el.room = { name, icon, color, devices: [[naam, vermogenssensor, energiesensor], ...] };
//   el.value = { spec: { kind: 'maand', offset: 0 } }; document.body.append(el);
// De rekenregels zijn losse functies met tests (kamer.test.mjs). ?v= ophogen na een wijziging van dit bestand, daar waar het geladen wordt (energiestroom.js).

import { lastDays } from './perioden.js?v=2';

export const PRICE_ID = 'sensor.anwb_electricity_all_in_price_current';
export const HOUR = 3600000;

/**
 * De periode waarmee het detail opent, bij de periode die de kamerkaart toont ('dag', 'week' = 7 dagen, 'maand' = 30 dagen, 'jaar' = dit jaar).
 * @returns {{spec: object, compare: object}} in de vorm die het element huis-periode als value neemt
 */
export function specFor(key) {
  const spec = key === 'week' ? lastDays(7) : key === 'maand' ? lastDays(30) : key === 'jaar' ? { kind: 'jaar', offset: 0 } : { kind: 'dag', offset: 0 };
  return { spec, compare: { mode: 'uit' } };
}

const toMs = value => (typeof value === 'number' ? (value > 1e11 ? value : value * 1000) : Date.parse(value));

/**
 * Per apparaat het verbruik, de kosten en de piek over een periode, uit de uurstatistieken.
 * <p>
 * De kosten zijn het verbruik van elk uur maal de stroomprijs (alles inbegrepen) van dat uur. Een uur zonder bekende prijs telt wel mee voor het verbruik maar niet voor de
 * kosten; hoeveel van het verbruik een prijs had staat in <c>covered</c> (0 tot 1), zodat te zien is of de kosten een deel van de periode beslaan.
 * </p>
 * @param {[string, string, string][]} devices naam, vermogenssensor en energiesensor van elk apparaat
 * @param {Object<string, {start: number|string, change?: number|null, mean?: number|null}[]>} stats uurstatistieken per statistiek-id (de energiesensoren en de prijs)
 * @param {{start: number, until: number}} range de periode; een uur telt mee als het erin begint
 * @returns {{rows: {name: string, id: string, kwh: number, cost: number, pricedKwh: number, avgW: number, peakW: number, peakAt: number|null}[], kwh: number, cost: number, covered: number|null, hours: number}}
 */
export function deviceTotals(devices, stats, range) {
  const price = new Map((stats[PRICE_ID] ?? []).filter(row => row.mean != null).map(row => [toMs(row.start), row.mean]));
  const hours = Math.max(0, (range.until - range.start) / HOUR);
  const rows = devices.map(([name, , id]) => {
    let kwh = 0, cost = 0, pricedKwh = 0, peak = 0, peakAt = null;
    for (const row of stats[id] ?? []) {
      const t = toMs(row.start);
      if (t < range.start || t >= range.until) continue;
      const used = Math.max(0, row.change ?? 0);
      kwh += used;
      if (price.has(t)) { cost += used * price.get(t); pricedKwh += used; }
      if (used > peak) { peak = used; peakAt = t; }
    }
    return { name, id, kwh, cost, pricedKwh, avgW: hours > 0 ? (kwh / hours) * 1000 : 0, peakW: peak * 1000, peakAt };
  });
  const kwh = rows.reduce((a, r) => a + r.kwh, 0);
  const pricedKwh = rows.reduce((a, r) => a + r.pricedKwh, 0);
  return { rows, kwh, cost: rows.reduce((a, r) => a + r.cost, 0), covered: kwh > 0 ? pricedKwh / kwh : null, hours };
}

// ---- het venster

const BLUE = '#5b9dff';
const GREEN = '#4ade80';
const RED = '#ff6b6b';

const euro = value => `€ ${value.toLocaleString('nl-NL', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
const kwhText = value => `${value.toLocaleString('nl-NL', { minimumFractionDigits: value < 10 ? 2 : 1, maximumFractionDigits: value < 10 ? 2 : 1 })} kWh`;
const watt = value => value >= 1000 ? `${(value / 1000).toLocaleString('nl-NL', { minimumFractionDigits: 2, maximumFractionDigits: 2 })} kW` : `${Math.round(value)} W`;
const esc = text => String(text ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const when = ts => new Date(ts).toLocaleString('nl-NL', { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit', timeZone: 'Europe/Amsterdam' });
const shortLabel = range => range.label.replace(/ \(.*\)$/, '');
const lower = text => text.charAt(0).toLowerCase() + text.slice(1);

/** Het verschil van twee waarden als tekst met teken en percentage, en of dat goed (minder verbruik) of slecht is. */
export function change(a, b) {
  if (b === null || b === undefined) return { text: '–', tone: 'neutral' };
  const diff = a - b;
  if (Math.abs(diff) < 1e-9) return { text: '=', tone: 'neutral' };
  const sign = diff > 0 ? '+' : '−';
  // Meer verbruik is slechter, minder beter; ten opzichte van niets is er geen percentage
  return { text: Math.abs(b) > 1e-9 ? `${sign}${Math.round(Math.abs(diff / b) * 100)}%` : sign, tone: diff > 0 ? 'bad' : 'good' };
}

const STYLE = `
  :host { position: fixed; inset: 0; z-index: 2147483000; display: block; color: var(--primary-text-color, #fff); font-family: var(--paper-font-body1_-_font-family, Roboto, sans-serif); }
  * { box-sizing: border-box; }
  .achter { position: absolute; inset: 0; background: rgba(4, 7, 18, 0.72); backdrop-filter: blur(4px); }
  .venster { position: absolute; left: 50%; top: 50%; transform: translate(-50%, -50%); width: min(760px, calc(100vw - 16px)); max-height: calc(100dvh - 16px); overflow: auto;
    border-radius: 24px; padding: 16px 18px 20px; background: #121828; border: 1.5px solid color-mix(in srgb, var(--c) 55%, transparent); box-shadow: 0 20px 60px rgba(0,0,0,0.6); text-align: left; white-space: normal; }
  .kop { display: flex; align-items: center; gap: 12px; margin-bottom: 12px; }
  .kop .icoon { width: 42px; height: 42px; border-radius: 12px; display: grid; place-items: center; background: color-mix(in srgb, var(--c) 22%, transparent); color: var(--c); flex: none; }
  .kop h2 { margin: 0; font-size: 20px; flex: 1; }
  .kop button { width: 44px; height: 44px; border-radius: 50%; border: 0; background: rgba(255,255,255,0.1); color: inherit; font-size: 20px; cursor: pointer; }
  button:focus-visible { outline: 2px solid ${BLUE}; outline-offset: 2px; }
  .keuze { border-radius: 16px; padding: 12px 14px; background: rgba(255,255,255,0.04); border: 1px solid rgba(255,255,255,0.1); margin-bottom: 14px; }
  .totaal { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 10px; margin-bottom: 14px; }
  .totaal div { border-radius: 14px; padding: 10px 12px; background: color-mix(in srgb, var(--c) 10%, transparent); border: 1px solid color-mix(in srgb, var(--c) 35%, transparent); }
  .totaal span { display: block; font-size: 12px; opacity: 0.75; }
  .totaal b { font-size: 21px; color: var(--c); font-variant-numeric: tabular-nums; }
  .totaal small { display: block; font-size: 12px; opacity: 0.8; margin-top: 2px; }
  .dev { padding: 10px 2px; border-top: 1px solid rgba(255,255,255,0.08); }
  .dev.leeg { opacity: 0.45; }
  .dev .regel { display: flex; justify-content: space-between; align-items: baseline; gap: 12px; }
  .dev .naam { font-weight: 600; font-size: 15px; }
  .dev .waarde { font-variant-numeric: tabular-nums; white-space: nowrap; }
  .dev .waarde b { font-size: 15px; margin-left: 12px; }
  .balk { height: 6px; border-radius: 3px; background: rgba(255,255,255,0.1); margin: 6px 0 4px; overflow: hidden; }
  .balk i { display: block; height: 100%; border-radius: 3px; background: var(--c); }
  .meta { font-size: 12px; opacity: 0.7; }
  .vgl { display: grid; grid-template-columns: minmax(0, 1fr) 96px 96px 76px; gap: 2px 10px; margin-top: 6px; font-size: 13px; font-variant-numeric: tabular-nums; }
  .vgl .l { opacity: 0.7; } .vgl .r { text-align: right; }
  .vgl .kop2 { font-size: 11.5px; opacity: 0.65; }
  .good { color: ${GREEN}; } .bad { color: ${RED}; } .neutral { opacity: 0.8; }
  .note { font-size: 12px; opacity: 0.65; margin-top: 12px; line-height: 1.4; }
  .state { text-align: center; padding: 22px; opacity: 0.75; }
`;

if (typeof HTMLElement !== 'undefined') {
  class HuisKamer extends HTMLElement {
    constructor() {
      super();
      this._request = 0;
      this._cache = new Map();
      this.attachShadow({ mode: 'open' });
      this._onKey = e => { if (e.key === 'Escape') this.close(); };
    }

    /** De kamer: { name, icon, color, devices: [[naam, vermogenssensor, energiesensor], ...] }. */
    set room(room) { this._room = room; }

    /** De periode om mee te beginnen: { spec, compare } zoals het element huis-periode die kent. */
    set value(value) { this._value = value; }

    get _hass() { return document.querySelector('home-assistant')?.hass; }

    connectedCallback() {
      const room = this._room;
      this._previousOverflow = document.documentElement.style.overflow;
      document.documentElement.style.overflow = 'hidden';
      document.addEventListener('keydown', this._onKey);
      this.setAttribute('role', 'dialog');
      this.setAttribute('aria-modal', 'true');
      this.setAttribute('aria-label', `Verbruik van ${room.name}`);
      this.style.setProperty('--c', room.color ?? BLUE);
      this.shadowRoot.innerHTML = `<style>${STYLE}</style><div class="achter"></div>
        <div class="venster" style="--c:${room.color ?? BLUE}">
          <div class="kop"><span class="icoon"><ha-icon icon="${esc(room.icon ?? 'mdi:home')}"></ha-icon></span><h2>${esc(room.name)}</h2><button type="button" class="sluit" aria-label="Sluiten">✕</button></div>
          <div class="keuze"><huis-periode soorten="dag,week,maand,jaar,eigen" standaard="maand"></huis-periode></div>
          <div class="inhoud" role="status" aria-live="polite"></div></div>`;
      const root = this.shadowRoot;
      this._content = root.querySelector('.inhoud');
      root.querySelector('.achter').addEventListener('click', () => this.close());
      root.querySelector('.sluit').addEventListener('click', () => this.close());
      const picker = root.querySelector('huis-periode');
      if (this._value) picker.value = this._value;
      picker.addEventListener('periode', e => this._choose(e.detail));
      root.querySelector('.sluit').focus();
    }

    disconnectedCallback() {
      document.removeEventListener('keydown', this._onKey);
      document.documentElement.style.overflow = this._previousOverflow ?? '';
    }

    close() { this.remove(); }

    async _statsOf(range) {
      const key = `${range.start}-${range.until}`;
      const hit = this._cache.get(key);
      if (hit && Date.now() - hit.at < 5 * 60000) return hit.stats;
      const ids = [...this._room.devices.map(([, , id]) => id), PRICE_ID];
      const stats = await this._hass.callWS({
        type: 'recorder/statistics_during_period', start_time: new Date(range.start).toISOString(), end_time: new Date(range.until).toISOString(),
        statistic_ids: ids, period: 'hour', types: ['change', 'mean']
      });
      this._cache.set(key, { at: Date.now(), stats });
      return stats;
    }

    async _choose({ a, b, compare }) {
      const request = ++this._request;
      if (!a || (compare.mode !== 'uit' && !b)) { this._content.innerHTML = '<div class="state">Kies een begin- en einddatum.</div>'; return; }
      this._content.innerHTML = '<div class="state">Laden…</div>';
      try {
        const [statsA, statsB] = await Promise.all([this._statsOf(a), b ? this._statsOf(b) : Promise.resolve(null)]);
        if (request !== this._request) return;
        const devices = this._room.devices;
        this._draw(a, deviceTotals(devices, statsA, a), b, b ? deviceTotals(devices, statsB, b) : null);
      } catch (error) {
        if (request === this._request) this._content.innerHTML = `<div class="state">De statistieken zijn niet op te halen: ${esc(error?.message ?? 'onbekende fout')}</div>`;
      }
    }

    _draw(a, ta, b, tb) {
      const labels = { a: shortLabel(a), b: b ? shortLabel(b) : '' };
      const byId = tb ? new Map(tb.rows.map(r => [r.id, r])) : null;
      const rows = [...ta.rows].sort((x, y) => y.kwh - x.kwh);
      const max = Math.max(...ta.rows.map(r => r.kwh), 1e-9);
      const covered = ta.covered;
      const totalCmp = tb ? { kwh: change(ta.kwh, tb.kwh), cost: change(ta.cost, tb.cost) } : null;
      const totals = `<div class="totaal">
        <div><span>Verbruik ${esc(lower(labels.a))}</span><b>${kwhText(ta.kwh)}</b>${tb ? `<small>${esc(labels.b)}: ${kwhText(tb.kwh)} <span class="${totalCmp.kwh.tone}">${totalCmp.kwh.text}</span></small>` : ''}</div>
        <div><span>Kosten ${esc(lower(labels.a))}</span><b>${covered === null ? '–' : euro(ta.cost)}</b>${tb ? `<small>${esc(labels.b)}: ${tb.covered === null ? '–' : euro(tb.cost)} <span class="${totalCmp.cost.tone}">${totalCmp.cost.text}</span></small>` : ''}</div>
        <div><span>Gemiddeld vermogen</span><b>${watt(ta.hours > 0 ? (ta.kwh / ta.hours) * 1000 : 0)}</b>${tb ? `<small>${esc(labels.b)}: ${watt(tb.hours > 0 ? (tb.kwh / tb.hours) * 1000 : 0)}</small>` : ''}</div></div>`;
      const devices = rows.map((r, index) => {
        const other = byId?.get(r.id);
        const share = ta.kwh > 0 ? r.kwh / ta.kwh : 0;
        const costText = r.pricedKwh > 0 || r.kwh === 0 ? euro(r.cost) : '–';
        const empty = r.kwh < 0.0005 && (!other || other.kwh < 0.0005);
        let compare = '';
        if (other) {
          const ck = change(r.kwh, other.kwh), cc = change(r.cost, other.cost);
          compare = `<div class="vgl">${index === 0 ? `<span class="kop2"></span><span class="kop2 r">${esc(labels.a)}</span><span class="kop2 r">${esc(labels.b)}</span><span class="kop2 r">Verschil</span>` : ''}
            <span class="l">Verbruik</span><span class="r">${kwhText(r.kwh)}</span><span class="r">${kwhText(other.kwh)}</span><span class="r ${ck.tone}">${ck.text}</span>
            <span class="l">Kosten</span><span class="r">${costText}</span><span class="r">${other.pricedKwh > 0 || other.kwh === 0 ? euro(other.cost) : '–'}</span><span class="r ${cc.tone}">${cc.text}</span></div>`;
        }
        return `<div class="dev${empty ? ' leeg' : ''}"><div class="regel"><span class="naam">${esc(r.name)}</span><span class="waarde">${kwhText(r.kwh)}<b>${costText}</b></span></div>
          <div class="balk"><i style="width:${Math.round((r.kwh / max) * 100)}%"></i></div>
          <div class="meta">${Math.round(share * 100)}% van de kamer · gemiddeld ${watt(r.avgW)}${r.peakAt !== null ? ` · piek ${watt(r.peakW)} (uurgemiddelde) op ${when(r.peakAt)}` : ''}</div>${compare}</div>`;
      }).join('');
      const note = covered !== null && covered < 0.999
        ? `De kosten tellen alleen de uren met een bekende prijs (${Math.round(covered * 100)}% van het verbruik): de ANWB-prijzen beginnen in augustus 2026.`
        : '';
      this._content.innerHTML = `${totals}${devices || '<div class="state">Geen apparaten.</div>'}
        <p class="note">Kosten zijn het verbruik van elk uur maal de stroomprijs van dat uur, alles inbegrepen; eigen zonnestroom is er niet van afgetrokken. ${note}</p>`;
    }
  }

  if (typeof customElements !== 'undefined' && !customElements.get('huis-kamer')) customElements.define('huis-kamer', HuisKamer);
}
