// Advent: de lijst met adventskalenders van 1 tot en met 24 december. Per kalender (meestal) een link, een vinkje voor "vandaag geopend" en onderaan een
// formulier om er snel een bij te zetten (plak de link, Enter; een kalender zonder link krijgt alleen een naam). De lijst staat in NetDaemon
// (AdventCalendars); die publiceert sensor.advent_kalenders.
//
// Het element <huis-advent> leest die sensor en stuurt wat je doet terug via de helpers (een dashboard kan NetDaemon geen gebeurtenis sturen):
//   afvinken, uitvinken, verwijderen   input_text.advent_opdracht krijgt "werkwoord|id|nonce" (de nonce zorgt dat dezelfde opdracht twee keer telt)
//   toevoegen                          input_text.advent_url en advent_naam invullen (een van beide is genoeg) en input_button.advent_toevoegen indrukken
// Een vinkje verschijnt direct, en wordt weer teruggedraaid als NetDaemon niet bevestigt. Na het middernachtelijk uur begint de lijst vanzelf opnieuw:
// een kalender telt als geopend als hij vandaag is afgevinkt.
//
// Gebruik (zie de template advent_lijst in templates/button_card_templates.yaml):
//   import('/local/huis/advent.js?v=1'); en dan <huis-advent></huis-advent>
// ?v= ophogen na een wijziging van dit bestand.

const SENSOR = 'sensor.advent_kalenders';
const HELPER = {
  url: 'input_text.advent_url',
  name: 'input_text.advent_naam',
  command: 'input_text.advent_opdracht',
  add: 'input_button.advent_toevoegen'
};
const MAX_URL = 255;
// Zo lang tonen we wat jij deed al voordat NetDaemon het bevestigt, en zo lang wachten we op het antwoord op een nieuwe kalender
const OPTIMISTIC_MS = 5000;
const ANSWER_MS = 6000;
const POLL_MS = 700;
// Zo lang blijft de vraag "weghalen?" staan voordat hij vanzelf verdwijnt
const ASK_MS = 6000;

const GREEN = '#4ade80';
const ORANGE = '#ffb060';
const RED = '#ff6b6b';
const BLUE = '#5b9dff';

const esc = text => String(text ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
/** Alleen http en https komen in een link terecht, wat NetDaemon ook zou publiceren. */
export const safeLink = link => /^https?:\/\//i.test(link ?? '') ? link : '#';
/** "https://www.lego.com/nl-nl/advent" wordt "lego.com". */
export const hostOf = link => { try { return new URL(link).hostname.replace(/^www\./, ''); } catch { return ''; } };

/**
 * Wat de kop van de pagina zegt, uit de sensor en wat je net hebt afgevinkt.
 * @param {{status: string, list: {geopend: boolean}[], dag: number|null, dagen: number, vanaf: string}} model
 * @returns {{tone: string, icon: string, title: string, sub: string, done: number, total: number}}
 */
export function summaryOf(model) {
  const total = model.list.length;
  const done = model.list.filter(c => c.geopend).length;
  const open = total - done;
  const day = model.dag ? `Dag ${model.dag} van ${model.dagen}` : '';
  const from = model.vanaf ?? '21:00';
  if (model.status === 'uit') return { tone: 'idle', icon: 'mdi:calendar-star', title: 'De advent is voorbij', sub: 'De lijst staat klaar voor volgend jaar', done, total };
  if (total === 0) return { tone: 'idle', icon: 'mdi:calendar-plus', title: 'Nog geen kalenders', sub: 'Voeg hieronder je eerste kalender toe', done, total };
  if (model.status === 'wacht') return { tone: 'idle', icon: 'mdi:calendar-clock', title: 'De advent begint op 1 december', sub: `${total} ${total === 1 ? 'kalender' : 'kalenders'} staan klaar`, done, total };
  if (open === 0) return { tone: 'done', icon: 'mdi:calendar-check', title: 'Alles geopend voor vandaag', sub: day, done, total };
  const left = `Nog ${open} te openen`;
  return model.status === 'melding'
    ? { tone: 'alert', icon: 'mdi:calendar-alert', title: left, sub: `${day ? `${day} · ` : ''}open ze vandaag nog, tot middernacht`, done, total }
    : { tone: 'open', icon: 'mdi:calendar-star', title: left, sub: `${day ? `${day} · ` : ''}na ${from} komt er een melding op Home als er nog een openstaat`, done, total };
}

const STYLE = `
  /* button-card geeft nowrap en gecentreerde tekst door aan zijn velden: hier niet */
  /* pointer-events: een button-card zonder eigen tik-actie is 'disabled' en zet klikken uit voor alles erin; de knoppen en velden moeten werken */
  :host { display: block; pointer-events: auto; color: var(--primary-text-color, #fff); text-align: left; white-space: normal; }
  * { box-sizing: border-box; }
  .wrap { display: flex; flex-direction: column; gap: 16px; }
  .summary { display: grid; grid-template-columns: auto 1fr; gap: 4px 14px; align-items: center; padding: 14px 16px; border-radius: 16px;
    background: color-mix(in srgb, var(--tone) 14%, transparent); border: 1px solid color-mix(in srgb, var(--tone) 45%, transparent); }
  .summary ha-icon { --mdc-icon-size: 30px; color: var(--tone); grid-row: span 2; }
  .summary .title { font-size: 18px; font-weight: 700; }
  .summary .sub { font-size: 13px; opacity: 0.8; }
  .bar { grid-column: 1 / -1; height: 6px; border-radius: 3px; background: rgba(255, 255, 255, 0.12); overflow: hidden; margin-top: 8px; }
  .bar > div { height: 100%; border-radius: 3px; background: var(--tone); transition: width 0.3s ease; }
  ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
  li { display: grid; grid-template-columns: 44px 1fr auto; align-items: center; gap: 8px; min-height: 60px; padding: 4px 6px 4px 8px; border-radius: 16px;
    background: rgba(255, 255, 255, 0.05); border: 1px solid rgba(255, 255, 255, 0.10); }
  li.done { background: color-mix(in srgb, ${GREEN} 8%, transparent); border-color: color-mix(in srgb, ${GREEN} 35%, transparent); }
  button { font: inherit; color: inherit; cursor: pointer; }
  button:focus-visible, a:focus-visible, input:focus-visible { outline: 2px solid ${BLUE}; outline-offset: 2px; }
  .check { width: 44px; height: 44px; border-radius: 50%; display: grid; place-items: center; padding: 0;
    background: transparent; border: 2px solid rgba(255, 255, 255, 0.45); transition: background 0.2s, border-color 0.2s; }
  .check ha-icon { --mdc-icon-size: 26px; color: #08121f; opacity: 0; }
  .check[aria-checked="true"] { background: ${GREEN}; border-color: ${GREEN}; }
  .check[aria-checked="true"] ha-icon { opacity: 1; }
  .link { display: flex; flex-direction: column; min-width: 0; padding: 6px 4px; color: inherit; text-decoration: none; border-radius: 10px; }
  .link .n { font-size: 16px; font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .link .h { font-size: 12px; opacity: 0.7; display: flex; align-items: center; gap: 4px; }
  .link .h ha-icon { --mdc-icon-size: 13px; }
  li.done .n { text-decoration: line-through; opacity: 0.75; }
  .del { width: 44px; height: 44px; border: 0; border-radius: 50%; background: transparent; display: grid; place-items: center; padding: 0; opacity: 0.55; }
  .del:hover, .del:focus-visible { opacity: 1; background: rgba(255, 107, 107, 0.18); }
  .confirm { display: flex; gap: 6px; }
  .confirm button { min-width: 52px; min-height: 44px; padding: 0 12px; border-radius: 12px; font-weight: 700; border: 1px solid rgba(255, 255, 255, 0.25); background: rgba(255, 255, 255, 0.08); }
  .confirm .yes { background: ${RED}; border-color: ${RED}; color: #1a0608; }
  li.asking { border-color: color-mix(in srgb, ${RED} 55%, transparent); }
  .hint { font-size: 12px; opacity: 0.65; margin: 0; text-align: center; }
  form { display: flex; flex-direction: column; gap: 6px; padding: 14px 16px 16px; border-radius: 16px; background: rgba(255, 255, 255, 0.04);
    border: 1px dashed rgba(255, 255, 255, 0.25); }
  form h3 { margin: 0 0 4px; font-size: 15px; display: flex; align-items: center; gap: 8px; }
  label { font-size: 13px; opacity: 0.85; margin-top: 6px; }
  label span { opacity: 0.7; }
  input { width: 100%; min-height: 48px; padding: 10px 14px; font: inherit; font-size: 16px; color: inherit; border-radius: 12px;
    background: rgba(255, 255, 255, 0.07); border: 1px solid rgba(255, 255, 255, 0.22); }
  input::placeholder { color: inherit; opacity: 0.45; }
  .primary { margin-top: 12px; min-height: 48px; border: 0; border-radius: 12px; font-size: 16px; font-weight: 700; color: #07101f; background: ${BLUE};
    display: flex; align-items: center; justify-content: center; gap: 8px; }
  .primary[disabled] { opacity: 0.6; cursor: progress; }
  .msg { min-height: 20px; font-size: 13px; margin-top: 6px; }
  .msg.error { color: ${RED}; }
  .msg.ok { color: ${GREEN}; }
  @media (prefers-reduced-motion: reduce) { * { transition: none !important; } }
`;

export class HuisAdvent extends HTMLElement {
  constructor() {
    super();
    /** Wat jij net deed en NetDaemon nog niet bevestigde: id -> { done } of { removed }, met het moment. */
    this._pending = new Map();
    /** Een kalender die net is toegevoegd: waar we op wachten. */
    this._adding = null;
    /** De kalender waarvoor "weghalen?" gevraagd is (en wanneer), want een bevestigingsvenster van de browser werkt niet in elke app. */
    this._asking = null;
    this._signature = '';
    this.attachShadow({ mode: 'open' });
  }

  get _hass() { return document.querySelector('home-assistant')?.hass; }

  connectedCallback() {
    // Op een scherm met aanraking vangt de kaart om dit element een tik op (voor een lange tik) en zet daar preventDefault op, waardoor de klik
    // nooit komt: met de muis werkt alles, op de telefoon deed het vinkje niets. De aanraking blijft daarom in dit element (zoals op de hockeypagina).
    for (const type of ['touchstart', 'touchend', 'touchcancel']) this.addEventListener(type, e => e.stopPropagation());
    this._build();
    this._update();
    this._timer = setInterval(() => this._update(), POLL_MS);
  }

  disconnectedCallback() { clearInterval(this._timer); }

  _build() {
    this.shadowRoot.innerHTML = `<style>${STYLE}</style><div class="wrap">
      <div class="summary" role="status" aria-live="polite"></div>
      <ul aria-label="Adventskalenders"></ul>
      <p class="hint">Tik op het rondje om af te vinken. Tik op een naam met een link om de kalender te openen.</p>
      <form novalidate>
        <h3><ha-icon icon="mdi:plus-circle-outline"></ha-icon>Kalender toevoegen</h3>
        <label for="url">Link naar de kalender <span>(mag leeg als er geen is)</span></label>
        <input id="url" name="url" type="text" inputmode="url" autocomplete="off" autocapitalize="off" spellcheck="false" enterkeyhint="done" maxlength="${MAX_URL}" placeholder="Plak hier de link">
        <label for="name">Naam <span>(mag leeg bij een link: dan de naam van de site)</span></label>
        <input id="name" name="name" type="text" autocomplete="off" enterkeyhint="done" maxlength="100" placeholder="Bijvoorbeeld Lego">
        <button class="primary" type="button"><ha-icon icon="mdi:plus"></ha-icon><span>Toevoegen</span></button>
        <div class="msg" role="status" aria-live="polite"></div>
      </form></div>`;
    const root = this.shadowRoot;
    this._summary = root.querySelector('.summary');
    this._list = root.querySelector('ul');
    this._form = root.querySelector('form');
    this._msg = root.querySelector('.msg');
    this._submit = root.querySelector('.primary');
    this._list.addEventListener('click', e => this._onList(e));
    // Niet via het versturen van het formulier: Home Assistant zet preventDefault op een klik die door de kaart omhoog gaat, en dan wordt het
    // formulier nooit verstuurd. De knop en Enter roepen het toevoegen daarom zelf aan.
    this._form.addEventListener('submit', e => e.preventDefault());
    this._submit.addEventListener('click', () => this._add());
    this._form.addEventListener('keydown', e => { if (e.key === 'Enter' && !e.isComposing && e.target.tagName === 'INPUT') { e.preventDefault(); this._add(); } });
  }

  /** De sensor, met wat jij net deed er al in verwerkt. */
  _model() {
    const state = this._hass?.states?.[SENSOR];
    if (!state || ['unavailable', 'unknown'].includes(state.state)) return null;
    const attributes = state.attributes ?? {};
    const calendars = attributes.kalenders ?? [];
    const now = Date.now();
    for (const [id, pending] of this._pending) {
      const real = calendars.find(c => c.id === id);
      const confirmed = pending.removed ? !real : real?.geopend === pending.done;
      if (confirmed || now - pending.at > OPTIMISTIC_MS) this._pending.delete(id);
    }
    const list = calendars
      .filter(c => !this._pending.get(c.id)?.removed)
      .map(c => ({ id: c.id, naam: c.naam, link: c.link, geopend: this._pending.get(c.id)?.done ?? c.geopend }));
    return { status: state.state, list, dag: attributes.dag ?? null, dagen: attributes.dagen ?? 24, vanaf: attributes.melding_vanaf, fout: attributes.fout ?? null, totaal: calendars.length };
  }

  _update() {
    const model = this._model();
    if (!model) {
      this._summary.style.setProperty('--tone', ORANGE);
      this._summary.innerHTML = `<ha-icon icon="mdi:cloud-alert"></ha-icon><div class="title">De lijst is er nog niet</div><div class="sub">NetDaemon moet de kalenders nog doorgeven. Probeer het zo nog eens.</div>`;
      this._signature = '';
      return;
    }
    this._followAdding(model);
    if (this._asking && Date.now() - this._asking.at > ASK_MS) this._asking = null;
    const signature = JSON.stringify([model.status, model.list, model.dag, this._asking?.id]);
    if (signature === this._signature) return;
    this._signature = signature;
    this._draw(model);
  }

  _draw(model) {
    const summary = summaryOf(model);
    const tone = { done: GREEN, alert: RED, open: BLUE, idle: BLUE }[summary.tone];
    const percent = summary.total ? Math.round(100 * summary.done / summary.total) : 0;
    this._summary.style.setProperty('--tone', tone);
    this._summary.innerHTML = `<ha-icon icon="${summary.icon}"></ha-icon><div class="title">${esc(summary.title)}</div><div class="sub">${esc(summary.sub)}</div>
      ${summary.total ? `<div class="bar" role="progressbar" aria-label="Geopend vandaag" aria-valuemin="0" aria-valuemax="${summary.total}" aria-valuenow="${summary.done}"><div style="width:${percent}%"></div></div>` : ''}`;
    this._list.innerHTML = model.list.map(c => this._row(c)).join('');
  }

  /** Een regel: het rondje, de naam (met een link als die er is) en het kruisje, of de vraag of hij weg mag. */
  _row(c) {
    const check = `<button class="check" type="button" role="checkbox" aria-checked="${c.geopend}" aria-label="${esc(c.naam)}: ${c.geopend ? 'geopend, tik om terug te zetten' : 'nog niet geopend, tik als geopend'}" data-id="${esc(c.id)}"><ha-icon icon="mdi:check"></ha-icon></button>`;
    if (this._asking?.id === c.id) {
      return `<li class="asking ${c.geopend ? 'done' : ''}">${check}
        <div class="link plain"><span class="n">${esc(c.naam)}</span><span class="h">Van de lijst halen?</span></div>
        <div class="confirm"><button class="yes" type="button" data-id="${esc(c.id)}">Ja</button><button class="no" type="button">Nee</button></div></li>`;
    }
    const link = c.link
      ? `<a class="link" href="${esc(safeLink(c.link))}" target="_blank" rel="noopener noreferrer" aria-label="Open ${esc(c.naam)} in een nieuw tabblad"><span class="n">${esc(c.naam)}</span><span class="h">${esc(hostOf(c.link))}<ha-icon icon="mdi:open-in-new"></ha-icon></span></a>`
      : `<div class="link plain"><span class="n">${esc(c.naam)}</span><span class="h">zonder link</span></div>`;
    return `<li class="${c.geopend ? 'done' : ''}">${check}${link}
      <button class="del" type="button" aria-label="${esc(c.naam)} van de lijst halen" data-id="${esc(c.id)}"><ha-icon icon="mdi:close"></ha-icon></button></li>`;
  }

  _onList(e) {
    const button = e.target.closest('button');
    if (!button) return;
    if (button.classList.contains('check')) this._toggle(button.dataset.id);
    else if (button.classList.contains('del')) this._ask(button.dataset.id);
    else if (button.classList.contains('yes')) this._remove(button.dataset.id);
    else if (button.classList.contains('no')) this._ask(null);
  }

  /** Vraagt of een kalender weg mag (id), of laat de vraag los (null). */
  _ask(id) {
    this._asking = id ? { id, at: Date.now() } : null;
    this._update();
  }

  async _toggle(id) {
    const calendar = this._model()?.list.find(c => c.id === id);
    if (!calendar) return;
    const done = !calendar.geopend;
    this._pending.set(id, { done, at: Date.now() });
    this._update();
    try {
      await this._command(done ? 'afvinken' : 'uitvinken', id);
    } catch (error) {
      this._pending.delete(id);
      this._update();
      this._say(`Dat lukte niet: ${error?.message ?? error}`, 'error');
    }
  }

  async _remove(id) {
    this._asking = null;
    this._pending.set(id, { removed: true, at: Date.now() });
    this._update();
    try {
      await this._command('verwijderen', id);
    } catch (error) {
      this._pending.delete(id);
      this._update();
      this._say(`Dat lukte niet: ${error?.message ?? error}`, 'error');
    }
  }

  _command(verb, id) {
    return this._hass.callService('input_text', 'set_value', { entity_id: HELPER.command, value: `${verb}|${id}|${Date.now().toString(36)}` });
  }

  async _add() {
    if (this._adding) return;
    const url = this._form.elements.url.value.trim();
    const name = this._form.elements.name.value.trim();
    if (!url && !name) { this._say('Vul een naam in of plak een link.', 'error'); this._form.elements.url.focus(); return; }
    if (url.length > MAX_URL) { this._say(`Die link is te lang (meer dan ${MAX_URL} tekens).`, 'error'); return; }
    const model = this._model();
    this._adding = { at: Date.now(), total: model?.totaal ?? 0, error: model?.fout?.tijd ?? null };
    this._busy(true);
    this._say('', '');
    try {
      const hass = this._hass;
      await hass.callService('input_text', 'set_value', { entity_id: HELPER.url, value: url });
      await hass.callService('input_text', 'set_value', { entity_id: HELPER.name, value: name });
      await hass.callService('input_button', 'press', { entity_id: HELPER.add });
    } catch (error) {
      this._adding = null;
      this._busy(false);
      this._say(`Dat lukte niet: ${error?.message ?? error}`, 'error');
    }
  }

  /** Kijkt of NetDaemon de nieuwe kalender heeft opgenomen of heeft geweigerd (met de reden). */
  _followAdding(model) {
    if (!this._adding) return;
    const { at, total, error } = this._adding;
    if (model.fout && model.fout.tijd !== error) {
      this._finishAdding();
      this._say(model.fout.tekst, 'error');
    } else if (model.totaal > total) {
      this._finishAdding();
      this._form.reset();
      this._say(`Toegevoegd: ${model.list[model.list.length - 1]?.naam ?? 'de kalender'}. Plak gerust de volgende.`, 'ok');
      this._form.elements.url.focus();
    } else if (Date.now() - at > ANSWER_MS) {
      this._finishAdding();
      this._say('NetDaemon antwoordt niet. Probeer het zo nog eens.', 'error');
    }
  }

  _finishAdding() { this._adding = null; this._busy(false); }

  _busy(busy) {
    this._submit.disabled = busy;
    this._submit.querySelector('span').textContent = busy ? 'Toevoegen…' : 'Toevoegen';
  }

  _say(text, kind) {
    this._msg.textContent = text;
    this._msg.className = `msg ${kind}`;
  }
}

if (typeof customElements !== 'undefined' && !customElements.get('huis-advent')) customElements.define('huis-advent', HuisAdvent);
