// Perioden: een periode kiezen en die met een andere vergelijken. Gedeeld door de pagina Besparing en het detail van een kamer.
//
// Een periode is een soort (dag, week, maand, jaar, alles of eigen) met een stap terug in de tijd: offset 0 is deze week, -1 vorige week, -2 de week daarvoor.
// "Eigen" is een begin- en einddatum. Vergelijken kan met de vorige periode van dezelfde soort of met een eigen periode.
//
// Is een periode nog bezig (deze week, vandaag), dan wordt de vorige periode even lang genomen (ook tot woensdagmiddag), anders vergelijk je een halve week met een hele.
//
// De rekenregels zijn functies die je kunt testen (perioden.test.mjs, met TZ=Europe/Amsterdam). Het element <huis-periode> is de kiezer zelf; het stuurt een
// gebeurtenis "periode" met { a, b } waarin elke periode { label, start, end, until, running, spec } heeft (tijden in milliseconden; end is het eerste moment erna,
// until is het einde van wat er al geweest is).
//
// Gebruik: import('/local/huis/perioden.js?v=2'), dan <huis-periode standaard="maand"></huis-periode>. ?v= ophogen na een wijziging van dit bestand, en ook in de
// bestanden die het laden (besparing.js, kamer.js).

export const KINDS = [
  ['dag', 'Dag'],
  ['week', 'Week'],
  ['maand', 'Maand'],
  ['jaar', 'Jaar'],
  ['alles', 'Alles'],
  ['eigen', 'Eigen']
];

const DAY_NAMES = ['zo', 'ma', 'di', 'wo', 'do', 'vr', 'za'];
const MONTH_NAMES = ['jan', 'feb', 'mrt', 'apr', 'mei', 'jun', 'jul', 'aug', 'sep', 'okt', 'nov', 'dec'];
const MONTH_FULL = ['januari', 'februari', 'maart', 'april', 'mei', 'juni', 'juli', 'augustus', 'september', 'oktober', 'november', 'december'];

const addDays = (date, days) => new Date(date.getFullYear(), date.getMonth(), date.getDate() + days);
const startOfDay = date => new Date(date.getFullYear(), date.getMonth(), date.getDate());
const pad = n => String(n).padStart(2, '0');

/** "2026-11-30" van een datum, in de tijd van de klok. */
export const isoDate = date => `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;

/** De datum (om middernacht) van "2026-11-30", of null als het geen datum is. */
export function parseDate(text) {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(text ?? '');
  if (!m) return null;
  const date = new Date(Number(m[1]), Number(m[2]) - 1, Number(m[3]));
  return Number.isNaN(date.getTime()) || date.getMonth() !== Number(m[2]) - 1 ? null : date;
}

/** Het weeknummer van de week (maandag begint, week 1 is de week met de eerste donderdag), zoals in Nederland. */
export function isoWeek(date) {
  const thursday = new Date(date.getFullYear(), date.getMonth(), date.getDate() + 3 - ((date.getDay() + 6) % 7));
  const firstThursday = new Date(thursday.getFullYear(), 0, 4);
  return 1 + Math.round(((thursday - firstThursday) / 86400000 - 3 + ((firstThursday.getDay() + 6) % 7)) / 7);
}

const short = date => `${DAY_NAMES[date.getDay()]} ${date.getDate()} ${MONTH_NAMES[date.getMonth()]}`;

/** De begin- en einddatum (het eerste moment erna) van een periode, in de tijd van de klok. */
function bounds(spec, now) {
  const today = startOfDay(now);
  switch (spec.kind) {
    case 'dag': { const start = addDays(today, spec.offset); return [start, addDays(start, 1)]; }
    case 'week': {
      const start = addDays(addDays(today, -((today.getDay() + 6) % 7)), 7 * spec.offset);
      return [start, addDays(start, 7)];
    }
    case 'maand': { const start = new Date(now.getFullYear(), now.getMonth() + spec.offset, 1); return [start, new Date(start.getFullYear(), start.getMonth() + 1, 1)]; }
    case 'jaar': { const start = new Date(now.getFullYear() + spec.offset, 0, 1); return [start, new Date(start.getFullYear() + 1, 0, 1)]; }
    case 'alles': return [null, addDays(today, 1)];
    case 'eigen': {
      const from = parseDate(spec.from);
      const to = parseDate(spec.to);
      if (!from || !to) return null;
      return [from, addDays(to < from ? from : to, 1)];
    }
    default: return null;
  }
}

/** De naam van een periode: "Deze week", "Vorige week", "Week 47 · 16 nov – 22 nov". */
export function labelOf(spec, now = new Date()) {
  const b = bounds(spec, now);
  if (!b) return '';
  const [start, end] = b;
  const last = end ? addDays(end, -1) : null;
  switch (spec.kind) {
    case 'dag': return spec.offset === 0 ? 'Vandaag' : spec.offset === -1 ? 'Gisteren' : `${short(start)}`;
    case 'week': return spec.offset === 0 ? 'Deze week' : spec.offset === -1 ? 'Vorige week' : `Week ${isoWeek(start)} · ${short(start)} – ${short(last)}`;
    case 'maand': return spec.offset === 0 ? 'Deze maand' : spec.offset === -1 ? 'Vorige maand' : `${MONTH_FULL[start.getMonth()]} ${start.getFullYear()}`;
    case 'jaar': return spec.offset === 0 ? 'Dit jaar' : spec.offset === -1 ? 'Vorig jaar' : String(start.getFullYear());
    case 'alles': return 'Alles';
    default: return `${short(start)} – ${short(last)}`;
  }
}

/** De datums waar een periode van loopt, om onder de naam te zetten ("ma 30 nov – zo 6 dec"); leeg bij een dag. */
export function spanOf(spec, now = new Date()) {
  const b = bounds(spec, now);
  if (!b || !b[0] || spec.kind === 'dag') return '';
  return `${short(b[0])} – ${short(addDays(b[1], -1))}`;
}

/**
 * De periode als tijden. until is het einde van wat er al geweest is: een periode die nog loopt eindigt nu.
 * Bij "alles" is start null: het begin is dan het begin van de gegevens.
 * @returns {{label: string, start: number|null, end: number, until: number, running: boolean, spec: object}|null} null als de periode niet klopt (een datum ontbreekt)
 */
export function rangeOf(spec, now = new Date()) {
  const b = bounds(spec, now);
  if (!b) return null;
  const end = b[1].getTime();
  return { label: labelOf(spec, now), start: b[0] ? b[0].getTime() : null, end, until: Math.min(end, now.getTime()), running: end > now.getTime(), spec: { ...spec } };
}

/**
 * De periode om mee te vergelijken: dezelfde soort een stap terug, of bij een eigen periode even lang er direct voor. "Alles" heeft er geen.
 * Loopt de periode nog, dan wordt de vorige even lang genomen als wat er van deze al geweest is.
 */
export function previousOf(spec, now = new Date()) {
  if (spec.kind === 'alles') return null;
  const a = rangeOf(spec, now);
  if (!a) return null;
  let b;
  if (spec.kind === 'eigen') {
    const from = parseDate(spec.from);
    const to = parseDate(spec.to) ?? from;
    const days = Math.round((startOfDay(to) - startOfDay(from)) / 86400000) + 1;
    b = rangeOf({ kind: 'eigen', from: isoDate(addDays(from, -days)), to: isoDate(addDays(from, -1)) }, now);
  } else {
    b = rangeOf({ kind: spec.kind, offset: spec.offset - 1 }, now);
    if (a.running) {
      const elapsed = a.until - a.start;
      b = { ...b, until: Math.min(b.end, b.start + elapsed), running: false };
      b.label = `${b.label} (tot dezelfde tijd)`;
    }
  }
  return b;
}

/** Een eigen periode van de laatste n dagen, tot en met vandaag. */
export function lastDays(n, now = new Date()) {
  const today = startOfDay(now);
  return { kind: 'eigen', from: isoDate(addDays(today, -(n - 1))), to: isoDate(today) };
}

/** Hoeveel dagen een periode duurt (tot nu toe bij een periode die nog loopt). */
export const daysIn = range => (range.until - range.start) / 86400000;

// ---- de kiezer

const BLUE = '#5b9dff';

const STYLE = `
  /* pointer-events: een button-card zonder eigen tik-actie is 'disabled' en zet klikken uit voor alles erin; de knoppen en velden moeten werken */
  :host { display: block; pointer-events: auto; color: var(--primary-text-color, #fff); text-align: left; white-space: normal; }
  * { box-sizing: border-box; }
  .wrap { display: flex; flex-direction: column; gap: 10px; }
  .rij { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
  .rij > label { font-size: 12.5px; opacity: 0.75; }
  button, input { font: inherit; color: inherit; }
  /* De keuzes als knoppen die je direct aantikt, geen uitklapmenu: dat is in een donker thema slecht leesbaar en kost een tik extra */
  .knoppen { display: flex; gap: 6px; flex-wrap: wrap; }
  .knoppen button { flex: 1 1 auto; min-width: 64px; min-height: 40px; padding: 0 14px; border-radius: 12px; border: 1px solid rgba(255,255,255,0.18); background: rgba(255,255,255,0.05); cursor: pointer; }
  .knoppen button[aria-pressed="true"] { background: ${BLUE}; border-color: ${BLUE}; color: #07101f; font-weight: 700; }
  .knoppen.klein button { min-height: 36px; font-size: 13px; }
  .knoppen.klein button[aria-pressed="true"] { background: rgba(91,157,255,0.25); border-color: ${BLUE}; color: inherit; font-weight: 600; }
  button.stap { width: 44px; height: 44px; border-radius: 12px; border: 1px solid rgba(255,255,255,0.18); background: rgba(255,255,255,0.05); cursor: pointer; font-size: 18px; flex: none; }
  button.stap[disabled] { opacity: 0.3; cursor: default; }
  input[type=date] { flex: 1 1 140px; min-width: 0; min-height: 44px; padding: 0 12px; border-radius: 12px; border: 1px solid rgba(255,255,255,0.22); background: rgba(255,255,255,0.07); color-scheme: dark; }
  button:focus-visible, input:focus-visible { outline: 2px solid ${BLUE}; outline-offset: 2px; }
  .naam { font-size: 14px; font-weight: 600; }
  .span { font-size: 12.5px; opacity: 0.7; }
  .tekst { display: flex; flex-direction: column; gap: 1px; min-width: 0; flex: 1 1 140px; }
  .vergelijk { display: flex; flex-direction: column; gap: 8px; padding-top: 10px; border-top: 1px solid rgba(255,255,255,0.1); }
  .vergelijk > .kop { font-size: 12.5px; opacity: 0.75; }
  .fout { color: #ff6b6b; font-size: 12.5px; }
`;

if (typeof HTMLElement !== 'undefined') {
  class HuisPeriode extends HTMLElement {
    constructor() {
      super();
      this._spec = { kind: 'maand', offset: 0 };
      this._compare = { mode: 'uit' };
      this.attachShadow({ mode: 'open' });
    }

    /** De soorten die gekozen mogen worden: alle, of die van het attribuut soorten ("dag,week,maand"). */
    _kinds() {
      const allowed = (this.getAttribute('soorten') ?? '').split(',').map(x => x.trim()).filter(Boolean);
      return allowed.length ? KINDS.filter(([key]) => allowed.includes(key)) : KINDS;
    }

    /** De gekozen periode en vergelijking, om van buiten in te stellen: { spec, compare }. */
    set value(value) {
      if (value?.spec) { this._spec = { ...value.spec }; this._valueSet = true; }
      if (value?.compare) this._compare = { ...value.compare };
      if (this.isConnected) { this._build(); this._emit(); }
    }

    get value() { return { spec: { ...this._spec }, compare: { ...this._compare } }; }

    connectedCallback() {
      const kind = this.getAttribute('standaard');
      if (kind && this._kinds().some(([key]) => key === kind) && !this._valueSet) this._spec = kind === 'eigen' ? lastDays(7) : { kind, offset: 0 };
      this._build();
      // Eerst de eigenaar laten luisteren, dan de eerste keuze doorgeven
      queueMicrotask(() => this._emit());
    }

    /** De periodes die nu gekozen zijn: { a, b } met b null zonder vergelijking. */
    current() {
      const now = new Date();
      const a = rangeOf(this._spec, now);
      let b = null;
      if (a && this._compare.mode === 'vorige') b = previousOf(this._spec, now);
      else if (a && this._compare.mode === 'eigen') b = rangeOf({ kind: 'eigen', from: this._compare.from, to: this._compare.to }, now);
      return { a, b, spec: { ...this._spec }, compare: { ...this._compare } };
    }

    _emit() { this.dispatchEvent(new CustomEvent('periode', { detail: this.current(), bubbles: true, composed: true })); }

    _build() {
      const now = new Date();
      const today = isoDate(now);
      const kind = this._spec.kind;
      const stepping = !['alles', 'eigen'].includes(kind);
      const compare = this._compare;
      const prev = compare.mode === 'vorige' ? previousOf(this._spec, now) : null;
      const kindButtons = this._kinds().map(([key, label]) => `<button type="button" data-soort="${key}" aria-pressed="${key === kind}">${label}</button>`).join('');
      const compareButtons = [['uit', 'Niet'], ...(kind === 'alles' ? [] : [['vorige', 'Vorige periode']]), ['eigen', 'Andere periode']]
        .map(([key, label]) => `<button type="button" data-vergelijk="${key}" aria-pressed="${key === compare.mode}">${label}</button>`).join('');
      this.shadowRoot.innerHTML = `<style>${STYLE}</style><div class="wrap">
        <div class="knoppen" role="group" aria-label="Periode">${kindButtons}</div>
        <div class="rij">
          ${stepping ? `<button type="button" class="stap" data-stap="-1" aria-label="Eerdere periode">‹</button>
            <div class="tekst"><span class="naam">${labelOf(this._spec, now)}</span><span class="span">${spanOf(this._spec, now)}</span></div>
            <button type="button" class="stap" data-stap="1" aria-label="Latere periode"${this._spec.offset >= 0 ? ' disabled' : ''}>›</button>`
          : kind === 'eigen' ? `<label for="van">Van</label><input type="date" id="van" max="${today}" value="${this._spec.from ?? ''}">
            <label for="tot">Tot en met</label><input type="date" id="tot" max="${today}" value="${this._spec.to ?? ''}">`
          : '<div class="tekst"><span class="naam">Alles</span><span class="span">vanaf de eerste prijs</span></div>'}
        </div>
        <div class="vergelijk">
          <span class="kop">Vergelijken met</span>
          <div class="knoppen klein" role="group" aria-label="Vergelijken met">${compareButtons}</div>
          ${prev || compare.mode === 'eigen' ? `<div class="rij">${prev ? `<div class="tekst"><span class="naam">${prev.label}</span></div>`
            : `<label for="bvan">Van</label><input type="date" id="bvan" max="${today}" value="${compare.from ?? ''}">
               <label for="btot">Tot en met</label><input type="date" id="btot" max="${today}" value="${compare.to ?? ''}">`}</div>` : ''}
        </div>
        ${kind === 'eigen' && !rangeOf(this._spec, now) ? '<div class="fout">Kies een begin- en einddatum.</div>' : ''}
        ${compare.mode === 'eigen' && !rangeOf({ kind: 'eigen', from: compare.from, to: compare.to }, now) ? '<div class="fout">Kies een begin- en einddatum voor de andere periode.</div>' : ''}
      </div>`;
      const root = this.shadowRoot;
      root.querySelectorAll('[data-soort]').forEach(b => b.addEventListener('click', () => this._setKind(b.dataset.soort)));
      root.querySelectorAll('[data-vergelijk]').forEach(b => b.addEventListener('click', () => this._setCompare(b.dataset.vergelijk)));
      root.querySelectorAll('.stap').forEach(b => b.addEventListener('click', () => this._step(Number(b.dataset.stap))));
      for (const [id, key, target] of [['van', 'from', '_spec'], ['tot', 'to', '_spec'], ['bvan', 'from', '_compare'], ['btot', 'to', '_compare']]) {
        root.getElementById(id)?.addEventListener('change', e => { this[target] = { ...this[target], [key]: e.target.value }; this._build(); this._emit(); });
      }
    }

    _setKind(kind) {
      this._spec = kind === 'eigen' ? lastDays(7) : { kind, offset: 0 };
      if (kind === 'alles' && this._compare.mode === 'vorige') this._compare = { mode: 'uit' };
      this._build();
      this._emit();
    }

    _step(direction) {
      this._spec = { ...this._spec, offset: Math.min(0, this._spec.offset + direction) };
      this._build();
      this._emit();
    }

    _setCompare(mode) {
      if (mode === 'eigen') {
        const b = previousOf(this._spec, new Date()) ?? rangeOf(lastDays(7), new Date());
        this._compare = { mode, from: isoDate(new Date(b.start)), to: isoDate(addDays(new Date(b.end), -1)) };
      } else {
        this._compare = { mode };
      }
      this._build();
      this._emit();
    }
  }

  if (typeof customElements !== 'undefined' && !customElements.get('huis-periode')) customElements.define('huis-periode', HuisPeriode);
}
