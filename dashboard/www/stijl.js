// Eén paneel achter de hele pagina: alle secties behalve de eerste (het menu en de tabs, of de weerkaart) staan samen op een donkere
// achtergrond met een zachte gloed en een dunne rand, zoals de kaart Energiestroom. Het paneel is een div achter de secties die
// meegroeit met de secties, zodat de indeling van de pagina zelf niet verandert.
// Geladen vanuit het glass-template (button_card_templates.yaml); ?v= daar ophogen na een wijziging van dit bestand.

const PAD = 16;
const CSS = `
  /* Zonder z-index: een sectie als eigen stapel laat kaarten uit een volgende sectie over een geopend venster heen vallen */
  hui-section { position: relative; }
  .huis-achtergrond {
    position: absolute; z-index: 0; pointer-events: none; box-sizing: border-box;
    border-radius: 24px;
    contain: strict;
    background: var(--huis-paneel-bg, radial-gradient(120% 90% at 50% 15%, rgba(30, 41, 82, 0.50), rgba(8, 12, 28, 0.50)));
    border: 1px solid var(--huis-paneel-rand, rgba(255, 255, 255, 0.08));
  }
`;

// Pop-ups van Bubble Card als dialoog in het midden, hetzelfde als het venster van de auto: donkere afgeronde kaart met een vaste rand.
const POPUP_CSS = `
  .bubble-pop-up.is-popup-opened {
    left: 50% !important; top: 50% !important; right: auto !important; bottom: auto !important;
    transform: translate(-50%, -50%) !important; margin: 0 !important; z-index: 2147483000 !important;
    width: min(540px, calc(100vw - 24px)) !important; height: auto !important; max-height: 88vh !important; max-height: 88dvh !important;
    display: flex !important; flex-direction: column !important; overflow: hidden !important;
    border-radius: 24px !important; border: 1px solid rgba(255, 255, 255, 0.10) !important;
  }
  .bubble-pop-up.is-popup-opened .bubble-pop-up-background {
    background: #121828 !important; opacity: 1 !important; border-radius: 24px !important; backdrop-filter: none !important;
  }
  .bubble-pop-up.is-popup-opened .bubble-header-container { position: relative !important; flex: none !important; padding-bottom: 0 !important; }
  .bubble-pop-up.is-popup-opened .bubble-header { background: transparent !important; box-shadow: none !important; }
  .bubble-pop-up.is-popup-opened .bubble-close-button { border-radius: 14px !important; background: rgba(255, 255, 255, 0.10) !important; }
  .bubble-pop-up.is-popup-opened .bubble-pop-up-container {
    position: relative !important; flex: 0 1 auto !important; height: auto !important; min-height: 0 !important; margin-top: 0 !important;
    max-height: calc(88dvh - 96px) !important; overflow: auto !important; padding-bottom: 16px !important;
  }
`;

const styledPopups = new WeakSet();
const observedNodes = new WeakSet();
const observedViews = new WeakSet();
const watchedCards = new WeakSet();
const datenightViews = new WeakSet();
const pendingLayouts = new WeakSet();

function lovelaceRoot() {
  const ha = document.querySelector('home-assistant');
  const main = ha?.shadowRoot?.querySelector('home-assistant-main');
  const lovelace = main?.shadowRoot?.querySelector('ha-panel-lovelace');
  return lovelace?.shadowRoot?.querySelector('hui-root') ?? null;
}

function* activeSectionsViews() {
  const huiRoot = lovelaceRoot();
  const root = huiRoot?.shadowRoot;
  if (root) {
    for (const v of root.querySelectorAll('hui-sections-view')) yield v;
    for (const hv of root.querySelectorAll('hui-view')) {
      if (hv.shadowRoot) {
        for (const v of hv.shadowRoot.querySelectorAll('hui-sections-view')) yield v;
      }
    }
    return;
  }
  const stack = [document];
  while (stack.length) {
    const node = stack.pop();
    if (node.localName === 'hui-sections-view') yield node;
    if (node.shadowRoot) stack.push(node.shadowRoot);
    for (const child of node.children || []) stack.push(child);
  }
}

function stylePopupsIn(scope) {
  if (!scope) return;
  const stack = [scope];
  while (stack.length) {
    const node = stack.pop();
    if (node.localName === 'bubble-card' && node.shadowRoot && !styledPopups.has(node)) {
      const root = node.shadowRoot;
      if (root.querySelector('.bubble-pop-up') && !root.querySelector('style[data-huis-popup]')) {
        const style = document.createElement('style');
        style.dataset.huisPopup = '1';
        style.textContent = POPUP_CSS;
        root.appendChild(style);
      }
      styledPopups.add(node);
    }
    if (node.shadowRoot) stack.push(node.shadowRoot);
    for (const child of node.children || []) stack.push(child);
  }
}

function layout(view) {
  const root = view.shadowRoot;
  if (!root) return;
  if (!root.querySelector('style[data-huis-paneel]')) {
    const style = document.createElement('style');
    style.dataset.huisPaneel = '1';
    style.textContent = CSS;
    root.appendChild(style);
  }
  // Lees eerst alle afmetingen in één batch voordat iets geschreven wordt (voorkomt layout thrashing)
  const allSections = [...root.querySelectorAll('hui-section')];
  const visible = [];
  for (let i = 1; i < allSections.length; i++) {
    const rect = allSections[i].getBoundingClientRect();
    if (rect.height > 40) visible.push({ section: allSections[i], rect });
  }
  const container = visible[0]?.section.parentElement;
  let back = root.querySelector('.huis-achtergrond');
  if (!container || !visible.length) { back?.remove(); return; }
  const c = container.getBoundingClientRect();
  const containerStatic = !container.dataset.huisPos && getComputedStyle(container).position === 'static';

  if (!back || back.parentElement !== container) {
    back?.remove();
    back = document.createElement('div');
    back.className = 'huis-achtergrond';
    container.insertBefore(back, container.firstChild);
  }
  if (containerStatic) {
    container.style.position = 'relative';
    container.dataset.huisPos = '1';
  }
  const left = Math.min(...visible.map((v) => v.rect.left));
  const top = Math.min(...visible.map((v) => v.rect.top));
  const right = Math.max(...visible.map((v) => v.rect.right));
  const bottom = Math.max(...visible.map((v) => v.rect.bottom));
  const l = Math.round(left - c.left - PAD);
  const t = Math.round(top - c.top - PAD);
  const w = Math.round(right - left + 2 * PAD);
  const h = Math.round(bottom - top + 2 * PAD);
  const prev = back._huisRect;
  if (!prev || prev.l !== l || prev.t !== t || prev.w !== w || prev.h !== h) {
    back._huisRect = { l, t, w, h };
    back.style.left = `${l}px`;
    back.style.top = `${t}px`;
    back.style.width = `${w}px`;
    back.style.height = `${h}px`;
  }
}

function scheduleLayout(view) {
  if (!view || pendingLayouts.has(view)) return;
  pendingLayouts.add(view);
  requestAnimationFrame(() => {
    pendingLayouts.delete(view);
    if (view.isConnected) layout(view);
  });
}

const waker = new WeakMap();

// Date night: een rustig, romantisch dashboard. De achtergrond en de accentkleur worden roze/paars; op Home blijft alleen de kop over
// (de klok en de knop om date night te stoppen), de kamers en de muziek; de chips en de rest verdwijnen. Meldingen verbergen zichzelf (zie het alert-template).
const ROMANTISCH = 'radial-gradient(1200px 700px at 0% 0%, rgba(255, 90, 140, 0.38), transparent 60%), radial-gradient(1000px 700px at 100% 100%, rgba(170, 70, 210, 0.45), transparent 60%), #1a0814 fixed';
const DATE_VARS = { '--lovelace-background': ROMANTISCH, '--accent-color': '#ff7a9c', '--primary-color': '#ff7a9c' };
let datenightWas = null;

function datenightOn() {
  const ha = document.querySelector('home-assistant');
  return ha?.hass?.states?.['input_boolean.datenight']?.state === 'on';
}

// Een playlist afspelen: met Music Assistant aan (Beheer) via Music Assistant op de speler van dezelfde speaker, anders geeft dit false terug en
// speelt de kaart zelf via Spotcast. Zelfde indeling als Spotcast.cs in NetDaemon.
const MA_SPELERS = {
  'media_player.keuken_speaker_cast': 'media_player.keuken_keuken',
  'media_player.woonkamer': 'media_player.woonkamer_woonkamer',
  'media_player.badkamer_speaker_cast': 'media_player.badkamer_badkamer_speaker',
  'media_player.friends_speakers': 'media_player.gang_friends_speakers',
  'media_player.hele_huis': 'media_player.hele_huis_2',
  'media_player.hub_vincent': 'media_player.slaapkamer_hub_vincent'
};

function naarMusicAssistant(uri, instantie) {
  const m = String(uri).match(/(?:open\.spotify\.com\/(?:intl-[a-z]+\/)?|spotify:)(playlist|album|track|artist)[\/:]([A-Za-z0-9]+)/);
  return m ? `${instantie || 'spotify'}://${m[1]}/${m[2]}` : uri;
}

window.huisSpeel = (hass, entityId, uri) => {
  const speler = hass.states['input_boolean.gebruik_music_assistant']?.state === 'on' ? MA_SPELERS[entityId] : null;
  if (!speler || !uri) return false;
  // Het Spotify-account in Music Assistant van wie dit scherm bedient (Carleen heeft haar eigen account, anders is het van Vincent)
  const persoon = /carleen/i.test(hass.user?.name ?? '') ? 'carleen' : 'vincent';
  const instantie = hass.states[`input_text.ma_spotify_${persoon}`]?.state;
  hass.callService('media_player', 'shuffle_set', { entity_id: speler, shuffle: true });
  const mediaId = naarMusicAssistant(uri, ['', 'unknown', 'unavailable'].includes(instantie) ? '' : instantie);
  const soort = (String(mediaId).match(/:\/\/(playlist|album|artist|track|radio)\//) ?? [])[1] ?? 'playlist';
  hass.callService('music_assistant', 'play_media', { entity_id: speler, media_id: mediaId, media_type: soort, enqueue: 'replace', radio_mode: false });
  return true;
};

// De vraag bij het aanzetten van date night: "Muziek aanpassen?" met Ja en Nee, 30 seconden lang. Ja drukt de knop die NetDaemon volgt
// (input_button.datenight_muziek) en start de playlist; Nee en geen antwoord laten de muziek zoals hij is.
const VRAAG_SECONDEN = 30;
let vraag = null;

function sluitVraag() {
  if (!vraag) return;
  clearInterval(vraag.timer);
  vraag.el.remove();
  vraag = null;
}

function toonVraag() {
  sluitVraag();
  const ha = document.querySelector('home-assistant');
  const start = ha?.hass?.states?.['input_button.datenight_muziek']?.state;
  const el = document.createElement('div');
  el.style.cssText = 'position:fixed;inset:0;z-index:2147483600;display:flex;align-items:center;justify-content:center;background:rgba(10,3,8,0.6);padding:16px;box-sizing:border-box';
  el.innerHTML = `<div style="width:min(420px,100%);box-sizing:border-box;background:#121828;border:1px solid rgba(255,122,156,0.45);border-radius:24px;padding:22px;color:#f2f4f8;font-family:inherit;box-shadow:0 0 40px rgba(255,90,140,0.25)">
      <div style="display:flex;align-items:center;gap:12px;margin-bottom:10px">
        <span style="width:42px;height:42px;border-radius:12px;display:flex;align-items:center;justify-content:center;background:rgba(255,122,156,0.2);color:#ff7a9c"><ha-icon icon="mdi:heart" style="--mdc-icon-size:24px"></ha-icon></span>
        <div><div style="font-size:18px;font-weight:700">Date night</div><div style="opacity:.7;font-size:13px">Muziek aanpassen naar de date night playlist?</div></div></div>
      <div style="display:grid;grid-template-columns:1fr 1fr;gap:10px;margin-top:16px">
        <span data-ja style="cursor:pointer;text-align:center;padding:14px;border-radius:14px;font-weight:700;background:rgba(255,122,156,0.25);border:1px solid rgba(255,122,156,0.6)">Ja</span>
        <span data-nee style="cursor:pointer;text-align:center;padding:14px;border-radius:14px;font-weight:700;background:rgba(255,255,255,0.08);border:1px solid transparent">Nee</span></div>
      <div data-tijd style="margin-top:12px;text-align:center;font-size:12px;opacity:.55"></div></div>`;
  document.body.appendChild(el);
  let rest = VRAAG_SECONDEN;
  const tijd = el.querySelector('[data-tijd]');
  const toon = () => { tijd.textContent = `Dit verdwijnt over ${rest} seconden`; };
  toon();
  const timer = setInterval(() => {
    rest -= 1;
    if (rest <= 0) return sluitVraag();
    toon();
    // Beantwoord op een ander scherm (de knop is ingedrukt) of date night is alweer uit: dan hoeft het hier niet meer
    const nu = document.querySelector('home-assistant')?.hass?.states;
    if (nu?.['input_button.datenight_muziek']?.state !== start || nu?.['input_boolean.datenight']?.state !== 'on') sluitVraag();
  }, 1000);
  vraag = { el, timer };
  el.addEventListener('click', (e) => {
    if (e.target.closest('[data-ja]')) {
      document.querySelector('home-assistant')?.hass?.callService('input_button', 'press', { entity_id: 'input_button.datenight_muziek' });
      sluitVraag();
    } else if (e.target.closest('[data-nee]')) {
      sluitVraag();
    }
  });
}

// Elke pagina heeft het thema (theme: Glass Home) op zichzelf staan: de waarden op <html> verliezen het daar van. Dus zetten we ze ook op de pagina-elementen.
function* themaDoelen() {
  yield document.documentElement;
  const ha = document.querySelector('home-assistant');
  if (!ha?.shadowRoot) return;
  const main = ha.shadowRoot.querySelector('home-assistant-main');
  if (!main) return;
  yield main;
  const sidebar = main.shadowRoot?.querySelector('ha-sidebar');
  if (sidebar) yield sidebar;
  const lovelace = main.shadowRoot?.querySelector('ha-panel-lovelace');
  if (!lovelace) return;
  yield lovelace;
  const huiRoot = lovelace.shadowRoot?.querySelector('hui-root');
  if (!huiRoot) return;
  yield huiRoot;
  const bg = huiRoot.shadowRoot?.querySelector('hui-view-background');
  if (bg) yield bg;
  for (const el of huiRoot.shadowRoot?.querySelectorAll('hui-view, hui-sections-view') ?? []) {
    yield el;
    for (const s of el.shadowRoot?.querySelectorAll('hui-sections-view') ?? []) yield s;
  }
}

function zetThema(vars, aan) {
  for (const el of themaDoelen()) {
    for (const [naam, waarde] of Object.entries(vars)) {
      if (aan) { if (el.style.getPropertyValue(naam) !== waarde) el.style.setProperty(naam, waarde); }
      else el.style.removeProperty(naam);
    }
  }
}

function applyDatenight(force = false) {
  const on = datenightOn();
  const changed = on !== datenightWas;
  if (changed) {
    // Alleen als het net aangezet wordt, niet als de pagina opent terwijl date night al aan staat
    if (on && datenightWas === false) toonVraag();
    if (!on) sluitVraag();
    datenightWas = on;
    zetThema(DATE_VARS, on);
  }
  if (!on && !changed && !force) return;
  if (on) zetThema(DATE_VARS, true);

  const home = location.pathname.endsWith('/home');
  for (const view of activeSectionsViews()) {
    if (!changed && !force && !on && datenightViews.has(view)) continue;
    datenightViews.add(view);
    const shadow = view.shadowRoot;
    if (!shadow) continue;
    // Blijven staan: de kop (0), de kamers om de lampen te bedienen (1), wat er nu speelt om de muziek te bedienen (5) en de pop-ups van de kamers (6)
    const HOME_BLIJFT = [0, 1, 5, 6];
    const sections = shadow.querySelectorAll('hui-section');
    sections.forEach((section, i) => {
      if (HOME_BLIJFT.includes(i)) return;
      const wrapper = section.parentElement?.classList.contains('section-container') ? section.parentElement : section;
      const nextDisplay = on && home ? 'none' : '';
      if (wrapper.style.display !== nextDisplay) wrapper.style.display = nextDisplay;
    });
    const chips = shadow.querySelectorAll('hui-card');
    for (const card of chips) {
      const chipEl = card.shadowRoot?.querySelector('mushroom-chips-card') ?? card.querySelector('mushroom-chips-card');
      if (chipEl) {
        const nextDisplay = on ? 'none' : '';
        if (chipEl.style.display !== nextDisplay) chipEl.style.display = nextDisplay;
      }
    }
  }
}

// Alle hui-card's onder een knoop, ook in de schaduw van andere elementen
function* kaarten(start) {
  const stack = [start];
  while (stack.length) {
    const node = stack.pop();
    if (node.localName === 'hui-card') yield node;
    if (node.shadowRoot) stack.push(node.shadowRoot);
    for (const child of node.children || []) stack.push(child);
  }
}

// Een button-card die zichzelf verbergt (display: none, zoals de meldingen op Home) laat zijn plek in het raster van de sectie staan:
// een lege rij met 8px tussenruimte erboven. Zes verborgen meldingen zijn een gat van ruim 50px onder de weerkaart. Daarom gaat het
// omhulsel van zo'n kaart ook weg, en komt terug zodra de kaart weer iets toont.
function syncCardVisibility(plek, binnen, view) {
  const inline = binnen.style.display;
  const leeg = inline ? inline === 'none' : getComputedStyle(binnen).display === 'none';
  if (leeg && plek.dataset.huisLeeg !== '1') {
    plek.dataset.huisLeeg = '1';
    plek.style.display = 'none';
    scheduleLayout(view);
  } else if (!leeg && plek.dataset.huisLeeg === '1') {
    delete plek.dataset.huisLeeg;
    plek.style.display = '';
    scheduleLayout(view);
  }
}

function klapLegeKaartenIn(view) {
  if (!view.shadowRoot) return;
  const pending = [];
  for (const kaart of kaarten(view.shadowRoot)) {
    const plek = kaart.parentElement;
    if (!plek?.parentElement) continue;
    if (!plek.dataset.huisGrid) {
      plek.dataset.huisGrid = getComputedStyle(plek.parentElement).display === 'grid' ? '1' : '0';
    }
    if (plek.dataset.huisGrid !== '1') continue;
    // Alleen een button-card die zelf de kaart is (geen stapel met meer kaarten erin)
    const knop = [...(kaart.shadowRoot ?? kaart).children].find((k) => k.localName === 'button-card');
    const binnen = knop?.shadowRoot?.querySelector('ha-card');
    if (!binnen) continue;
    if (!watchedCards.has(binnen)) {
      watchedCards.add(binnen);
      new MutationObserver(() => syncCardVisibility(plek, binnen, view))
        .observe(binnen, { attributes: true, attributeFilter: ['style'] });
    }
    const inline = binnen.style.display;
    const leeg = inline ? inline === 'none' : getComputedStyle(binnen).display === 'none';
    pending.push({ plek, leeg });
  }
  // Pas alle schrijfacties na de leesacties toe
  for (const { plek, leeg } of pending) {
    if (leeg && plek.dataset.huisLeeg !== '1') { plek.dataset.huisLeeg = '1'; plek.style.display = 'none'; }
    else if (!leeg && plek.dataset.huisLeeg === '1') { delete plek.dataset.huisLeeg; plek.style.display = ''; }
  }
}

function setupView(view) {
  const root = view.shadowRoot;
  if (!root) return;
  stylePopupsIn(root);
  klapLegeKaartenIn(view);
  layout(view);
  let ro = waker.get(view);
  if (!ro) {
    ro = new ResizeObserver(() => scheduleLayout(view));
    waker.set(view, ro);
  }
  if (!observedNodes.has(view)) {
    observedNodes.add(view);
    ro.observe(view);
  }
  for (const section of root.querySelectorAll('hui-section')) {
    if (!observedNodes.has(section)) {
      observedNodes.add(section);
      ro.observe(section);
    }
  }
  if (!observedViews.has(view)) {
    observedViews.add(view);
    new MutationObserver(() => schedule()).observe(root, { childList: true, subtree: false });
  }
}

function apply() {
  applyDatenight();
  for (const view of activeSectionsViews()) {
    setupView(view);
  }
}

let timer = null;
const schedule = () => { clearTimeout(timer); timer = setTimeout(apply, 150); };

// Alleen reageren op wisselingen van de Lovelace-weergave of actieve root (niet op elke mutatie in de hele body)
function observeRoot() {
  const huiRoot = lovelaceRoot();
  if (huiRoot?.shadowRoot && !observedNodes.has(huiRoot)) {
    observedNodes.add(huiRoot);
    new MutationObserver(schedule).observe(huiRoot.shadowRoot, { childList: true, subtree: true });
  }
}

window.addEventListener('resize', schedule);
window.addEventListener('location-changed', () => { observeRoot(); schedule(); applyDatenight(true); });
window.addEventListener('hashchange', apply);
observeRoot();
schedule();
// Alleen lichtgewicht O(1)-check of date night aan/uit ging (zonder DOM-wandeling)
setInterval(() => {
  if (datenightOn() !== datenightWas) applyDatenight(true);
  if (!lovelaceRoot()) return;
  observeRoot();
}, 1500);
