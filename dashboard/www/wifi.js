// WiFi: standaard ingeklapt tot een knop "WiFi". Na klikken klapt hij open met live gegevens uit ASUS Router Studio (via
// sensor.wifi_netwerken van NetDaemon WifiNetworks) voor Het Kraaiennest en Beunhazen, en een druk op een netwerk toont de QR-code.
// De QR-code wordt lokaal in de browser getekend (geen internet of externe server nodig: het wachtwoord verlaat het huis niet).
//
// Gebruik (zie template wifi_qr in templates/button_card_templates.yaml):
//   import('/local/huis/wifi.js?v=1'); en dan <huis-wifi></huis-wifi>
// ?v= ophogen na een wijziging van dit bestand.

const SENSOR = 'sensor.wifi_netwerken';
const REFRESH_BUTTON = 'input_button.wifi_vernieuwen';
const POLL_MS = 1000;
const REFRESH_THROTTLE_MS = 3000;

const BLUE = '#5b9dff';
const GREEN = '#4ade80';
const AMBER = '#ffb060';
const RED = '#ff6b6b';

const esc = text => String(text ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

/**
 * Bouwt de standaard Wi-Fi QR-payload (`WIFI:T:...;S:...;P:...;H:...;;`) met juiste escaping van speciale tekens.
 */
export function buildWifiQrPayload(network) {
  const escapeField = s => String(s ?? '').replace(/([\\;,:"])/g, '\\$1');
  const password = String(network?.wachtwoord ?? '');
  const auth = password ? (network?.qr_type === 'WEP' ? 'WEP' : 'WPA') : 'nopass';
  const hidden = network?.verborgen ? 'true' : 'false';
  return `WIFI:T:${auth};S:${escapeField(network?.ssid ?? '')};P:${escapeField(password)};H:${hidden};;`;
}

// ---- Standaard ISO/IEC 18004 QR-code generator (Byte-modus, Error Correction M, versie 1 t/m 10) ----

const GF_EXP = new Uint8Array(512);
const GF_LOG = new Uint8Array(256);
(() => {
  let x = 1;
  for (let i = 0; i < 255; i++) {
    GF_EXP[i] = x;
    GF_LOG[x] = i;
    x <<= 1;
    if (x & 0x100) x ^= 0x11d;
  }
  for (let i = 255; i < 512; i++) GF_EXP[i] = GF_EXP[i - 255];
})();

const gfMul = (a, b) => (a === 0 || b === 0 ? 0 : GF_EXP[GF_LOG[a] + GF_LOG[b]]);

export function rsGeneratorPoly(ecCount) {
  let poly = [1];
  for (let i = 0; i < ecCount; i++) {
    const next = new Array(poly.length + 1).fill(0);
    const root = GF_EXP[i];
    for (let j = 0; j < poly.length; j++) {
      next[j] ^= poly[j];
      next[j + 1] ^= gfMul(poly[j], root);
    }
    poly = next;
  }
  return poly;
}

export function rsComputeEc(data, ecCount) {
  const gen = rsGeneratorPoly(ecCount);
  const rem = new Uint8Array(ecCount);
  for (const byte of data) {
    const factor = byte ^ rem[0];
    rem.copyWithin(0, 1);
    rem[ecCount - 1] = 0;
    if (factor === 0) continue;
    for (let j = 0; j < ecCount; j++) rem[j] ^= gfMul(gen[j + 1], factor);
  }
  return rem;
}

// Per versie (1..10) bij EC-niveau M: [totalDataBytes, ecBytesPerBlock, g1Blocks, g1Data, g2Blocks, g2Data, alignCenters]
const QR_M_SPECS = [
  null,
  [16, 10, 1, 16, 0, 0, []],
  [28, 16, 1, 28, 0, 0, [6, 18]],
  [44, 26, 1, 44, 0, 0, [6, 22]],
  [64, 18, 2, 32, 0, 0, [6, 26]],
  [86, 24, 2, 43, 0, 0, [6, 30]],
  [108, 16, 4, 27, 0, 0, [6, 34]],
  [124, 18, 4, 31, 0, 0, [6, 22, 38]],
  [154, 22, 2, 38, 2, 39, [6, 24, 42]],
  [182, 22, 3, 36, 2, 37, [6, 26, 46]],
  [216, 26, 4, 43, 1, 44, [6, 28, 50]]
];

function bchFormatInfo(mask) {
  // Error correction M = 0b00, dus 5-bit payload is gelijk aan mask (0..7)
  const data = mask << 10;
  let rem = data;
  for (let i = 14; i >= 10; i--) {
    if ((rem >> i) & 1) rem ^= 0x537 << (i - 10);
  }
  return ((mask << 10) | rem) ^ 0x5412;
}

function bchVersionInfo(version) {
  let rem = version << 12;
  for (let i = 17; i >= 12; i--) {
    if ((rem >> i) & 1) rem ^= 0x1f25 << (i - 12);
  }
  return (version << 12) | rem;
}

function encodeDataBits(bytes, version, totalDataBytes) {
  const bits = [];
  const push = (val, len) => { for (let i = len - 1; i >= 0; i--) bits.push((val >> i) & 1); };
  push(0b0100, 4); // Byte mode
  push(bytes.length, version <= 9 ? 8 : 16);
  for (const b of bytes) push(b, 8);
  const capBits = totalDataBytes * 8;
  const term = Math.min(4, capBits - bits.length);
  push(0, term);
  while (bits.length % 8 !== 0) bits.push(0);
  const padBytes = [0xec, 0x11];
  let idx = 0;
  while (bits.length < capBits) {
    push(padBytes[idx % 2], 8);
    idx++;
  }
  const out = new Uint8Array(totalDataBytes);
  for (let i = 0; i < totalDataBytes; i++) {
    let val = 0;
    for (let b = 0; b < 8; b++) val = (val << 1) | bits[i * 8 + b];
    out[i] = val;
  }
  return out;
}

function interleaveBlocks(dataBytes, spec) {
  const [, ecLen, g1Count, g1Size, g2Count, g2Size] = spec;
  const dataBlocks = [];
  const ecBlocks = [];
  let offset = 0;
  for (let i = 0; i < g1Count; i++) {
    const slice = dataBytes.subarray(offset, offset + g1Size);
    dataBlocks.push(slice);
    ecBlocks.push(rsComputeEc(slice, ecLen));
    offset += g1Size;
  }
  for (let i = 0; i < g2Count; i++) {
    const slice = dataBytes.subarray(offset, offset + g2Size);
    dataBlocks.push(slice);
    ecBlocks.push(rsComputeEc(slice, ecLen));
    offset += g2Size;
  }

  const maxData = Math.max(g1Size, g2Size);
  const result = [];
  for (let col = 0; col < maxData; col++) {
    for (const blk of dataBlocks) if (col < blk.length) result.push(blk[col]);
  }
  for (let col = 0; col < ecLen; col++) {
    for (const blk of ecBlocks) result.push(blk[col]);
  }
  return result;
}

const MASK_FNS = [
  (r, c) => (r + c) % 2 === 0,
  (r) => r % 2 === 0,
  (_r, c) => c % 3 === 0,
  (r, c) => (r + c) % 3 === 0,
  (r, c) => (Math.floor(r / 2) + Math.floor(c / 3)) % 2 === 0,
  (r, c) => ((r * c) % 2) + ((r * c) % 3) === 0,
  (r, c) => (((r * c) % 2) + ((r * c) % 3)) % 2 === 0,
  (r, c) => (((r + c) % 2) + ((r * c) % 3)) % 2 === 0
];

function penaltyScore(grid, size) {
  let score = 0;
  // N1: 5 of meer opeenvolgende modules in dezelfde kleur
  for (let r = 0; r < size; r++) {
    let runR = 1, runC = 1;
    for (let i = 1; i < size; i++) {
      if (grid[r][i] === grid[r][i - 1]) runR++; else { if (runR >= 5) score += 3 + (runR - 5); runR = 1; }
      if (grid[i][r] === grid[i - 1][r]) runC++; else { if (runC >= 5) score += 3 + (runC - 5); runC = 1; }
    }
    if (runR >= 5) score += 3 + (runR - 5);
    if (runC >= 5) score += 3 + (runC - 5);
  }
  // N2: 2x2 blokken
  for (let r = 0; r < size - 1; r++) {
    for (let c = 0; c < size - 1; c++) {
      const v = grid[r][c];
      if (v === grid[r][c + 1] && v === grid[r + 1][c] && v === grid[r + 1][c + 1]) score += 3;
    }
  }
  // N3: finder-achtige patronen 1011101 met 4 witte modules ervoor of erna
  const p1 = [1, 0, 1, 1, 1, 0, 1, 0, 0, 0, 0];
  const p2 = [0, 0, 0, 0, 1, 0, 1, 1, 1, 0, 1];
  for (let r = 0; r < size; r++) {
    for (let c = 0; c <= size - 11; c++) {
      let m1 = true, m2 = true, c1 = true, c2 = true;
      for (let k = 0; k < 11; k++) {
        if (grid[r][c + k] !== p1[k]) m1 = false;
        if (grid[r][c + k] !== p2[k]) m2 = false;
        if (grid[c + k][r] !== p1[k]) c1 = false;
        if (grid[c + k][r] !== p2[k]) c2 = false;
      }
      if (m1) score += 40;
      if (m2) score += 40;
      if (c1) score += 40;
      if (c2) score += 40;
    }
  }
  // N4: balans tussen donker en licht
  let dark = 0;
  for (let r = 0; r < size; r++) for (let c = 0; c < size; c++) if (grid[r][c]) dark++;
  const pct = (dark * 100) / (size * size);
  const k = Math.min(Math.abs(Math.floor(pct / 5) * 5 - 50), Math.abs(Math.ceil(pct / 5) * 5 - 50));
  return score + Math.floor(k / 5) * 10;
}

/**
 * Genereert een vierkante QR-matrix (0/1 modules) volgens ISO/IEC 18004 (Byte-modus, EC M).
 */
export function encodeQrMatrix(text) {
  const bytes = new TextEncoder().encode(String(text ?? ''));
  let version = 0;
  for (let v = 1; v < QR_M_SPECS.length; v++) {
    const headerBits = 4 + (v <= 9 ? 8 : 16);
    const maxBytes = Math.floor((QR_M_SPECS[v][0] * 8 - headerBits) / 8);
    if (bytes.length <= maxBytes) { version = v; break; }
  }
  if (!version) throw new Error('WiFi-gegevens zijn te lang voor de QR-generator.');

  const spec = QR_M_SPECS[version];
  const size = 17 + version * 4;
  const grid = Array.from({ length: size }, () => new Int8Array(size).fill(-1));
  const reserved = Array.from({ length: size }, () => new Uint8Array(size));

  const setFixed = (r, c, val) => {
    if (r < 0 || c < 0 || r >= size || c >= size) return;
    grid[r][c] = val ? 1 : 0;
    reserved[r][c] = 1;
  };

  const drawFinder = (top, left) => {
    for (let r = -1; r <= 7; r++) {
      for (let c = -1; c <= 7; c++) {
        const inBox = r >= 0 && r <= 6 && c >= 0 && c <= 6;
        const on = inBox && (r === 0 || r === 6 || c === 0 || c === 6 || (r >= 2 && r <= 4 && c >= 2 && c <= 4));
        setFixed(top + r, left + c, on);
      }
    }
  };
  drawFinder(0, 0);
  drawFinder(0, size - 7);
  drawFinder(size - 7, 0);

  // Timing-patronen
  for (let i = 8; i < size - 8; i++) {
    setFixed(6, i, i % 2 === 0);
    setFixed(i, 6, i % 2 === 0);
  }

  // Alignment-patronen
  const centers = spec[6];
  for (const cr of centers) {
    for (const cc of centers) {
      if ((cr <= 8 && cc <= 8) || (cr <= 8 && cc >= size - 8) || (cr >= size - 8 && cc <= 8)) continue;
      for (let r = -2; r <= 2; r++) {
        for (let c = -2; c <= 2; c++) {
          setFixed(cr + r, cc + c, Math.abs(r) === 2 || Math.abs(c) === 2 || (r === 0 && c === 0));
        }
      }
    }
  }

  // Reserveer formaat- en versie-informatie en plaats vaste donkere module
  for (let i = 0; i < 9; i++) {
    if (i !== 6) { reserved[8][i] = 1; reserved[i][8] = 1; }
  }
  for (let i = 0; i < 8; i++) {
    reserved[8][size - 1 - i] = 1;
    if (i < 7) reserved[size - 1 - i][8] = 1;
  }
  setFixed(4 * version + 9, 8, 1);

  if (version >= 7) {
    const vBits = bchVersionInfo(version);
    for (let i = 0; i < 18; i++) {
      const bit = (vBits >> i) & 1;
      const a = Math.floor(i / 3), b = size - 11 + (i % 3);
      setFixed(a, b, bit);
      setFixed(b, a, bit);
    }
  }

  // Data en foutcorrectie plaatsen (zigzag van rechtsonder omhoog/omlaag)
  const dataBytes = encodeDataBits(bytes, version, spec[0]);
  const codewords = interleaveBlocks(dataBytes, spec);
  let bitIdx = 0;
  const totalBits = codewords.length * 8;
  for (let col = size - 1; col > 0; col -= 2) {
    if (col === 6) col--;
    const upward = ((size - 1 - col) >> 1) % 2 === 0;
    for (let step = 0; step < size; step++) {
      const r = upward ? size - 1 - step : step;
      for (const c of [col, col - 1]) {
        if (reserved[r][c]) continue;
        let bit = 0;
        if (bitIdx < totalBits) bit = (codewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1;
        grid[r][c] = bit;
        bitIdx++;
      }
    }
  }

  const placeFormat = (g, mask) => {
    const fmt = bchFormatInfo(mask);
    for (let i = 0; i <= 5; i++) g[8][i] = (fmt >> (14 - i)) & 1;
    g[8][7] = (fmt >> 8) & 1;
    g[8][8] = (fmt >> 7) & 1;
    g[7][8] = (fmt >> 6) & 1;
    for (let i = 0; i <= 5; i++) g[5 - i][8] = (fmt >> (5 - i)) & 1;
    for (let i = 0; i < 8; i++) g[8][size - 1 - i] = (fmt >> i) & 1;
    for (let i = 0; i < 7; i++) g[size - 1 - i][8] = (fmt >> (14 - i)) & 1;
  };

  let bestMask = 0, bestScore = Infinity, bestGrid = null;
  for (let mask = 0; mask < 8; mask++) {
    const candidate = grid.map(row => new Int8Array(row));
    const fn = MASK_FNS[mask];
    for (let r = 0; r < size; r++) {
      for (let c = 0; c < size; c++) {
        if (!reserved[r][c] && fn(r, c)) candidate[r][c] ^= 1;
      }
    }
    placeFormat(candidate, mask);
    const sc = penaltyScore(candidate, size);
    if (sc < bestScore) { bestScore = sc; bestMask = mask; bestGrid = candidate; }
  }

  return { size, version, mask: bestMask, grid: bestGrid };
}

/** Zet de QR-matrix om naar een scherpe SVG met witte rand (4 modules quiet zone). */
export function renderQrSvg(text, quiet = 4) {
  const { size, grid } = encodeQrMatrix(text);
  const full = size + quiet * 2;
  const parts = [];
  for (let r = 0; r < size; r++) {
    for (let c = 0; c < size; c++) {
      if (grid[r][c]) parts.push(`M${c + quiet},${r + quiet}h1v1h-1z`);
    }
  }
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${full} ${full}" shape-rendering="crispEdges" role="img" aria-label="WiFi QR-code"><rect width="${full}" height="${full}" fill="#ffffff"/><path d="${parts.join('')}" fill="#0f172a"/></svg>`;
}

// ---- Het dashboard-element <huis-wifi> ----

const STYLE = `
  :host { display: block; pointer-events: auto; color: var(--primary-text-color, #fff); text-align: left; white-space: normal; }
  * { box-sizing: border-box; }
  .wrap { display: flex; flex-direction: column; gap: 12px; }
  button { font: inherit; color: inherit; cursor: pointer; background: none; border: 0; text-align: left; }
  button:focus-visible { outline: 2px solid ${BLUE}; outline-offset: 2px; }

  .trigger { display: grid; grid-template-columns: 44px 1fr auto; align-items: center; gap: 12px; width: 100%; padding: 4px; border-radius: 14px; }
  .trigger .icoon { width: 42px; height: 42px; border-radius: 12px; display: grid; place-items: center;
    background: color-mix(in srgb, ${BLUE} 22%, transparent); color: ${BLUE}; }
  .trigger .titel { font-size: 15px; font-weight: 700; }
  .trigger .sub { font-size: 12px; opacity: 0.7; margin-top: 1px; }
  .trigger .chev { width: 32px; height: 32px; border-radius: 10px; display: grid; place-items: center;
    background: rgba(255, 255, 255, 0.06); transition: transform 0.2s ease; }
  .trigger[aria-expanded="true"] .chev { transform: rotate(180deg); }

  .panel { display: flex; flex-direction: column; gap: 10px; padding-top: 6px; border-top: 1px solid rgba(255, 255, 255, 0.08); }
  .toolbar { display: flex; align-items: center; justify-content: space-between; gap: 8px; font-size: 12px; opacity: 0.72; }
  .refresh-btn { display: inline-flex; align-items: center; gap: 5px; padding: 6px 10px; border-radius: 10px;
    background: rgba(255, 255, 255, 0.07); border: 1px solid rgba(255, 255, 255, 0.12); font-size: 12px; font-weight: 600; }
  .refresh-btn:hover { border-color: rgba(91, 157, 255, 0.45); }

  .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 10px; }
  .net-btn { display: flex; flex-direction: column; gap: 8px; padding: 12px 14px; border-radius: 16px; width: 100%;
    background: rgba(255, 255, 255, 0.05); border: 1.5px solid rgba(255, 255, 255, 0.12); transition: border-color 0.2s, background 0.2s; }
  .net-btn:hover { background: rgba(255, 255, 255, 0.08); }
  .net-btn[aria-expanded="true"] { background: color-mix(in srgb, ${BLUE} 14%, transparent); border-color: color-mix(in srgb, ${BLUE} 60%, transparent); }
  .net-top { display: flex; align-items: center; justify-content: space-between; gap: 8px; width: 100%; }
  .net-name { font-size: 15px; font-weight: 700; display: flex; align-items: center; gap: 8px; min-width: 0; }
  .net-name ha-icon { color: ${BLUE}; --mdc-icon-size: 20px; flex: none; }
  .net-name span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .badge { font-size: 11px; font-weight: 700; padding: 2px 8px; border-radius: 999px; flex: none;
    background: rgba(255, 255, 255, 0.08); color: rgba(255, 255, 255, 0.8); }
  .badge.on { background: rgba(74, 222, 128, 0.16); color: ${GREEN}; }
  .badge.off { background: rgba(255, 107, 107, 0.16); color: ${RED}; }
  .badge.guest { background: rgba(255, 176, 96, 0.16); color: ${AMBER}; }
  .net-meta { display: flex; align-items: center; justify-content: space-between; gap: 8px; font-size: 12px; opacity: 0.72; width: 100%; }
  .qr-pill { display: inline-flex; align-items: center; gap: 4px; color: ${BLUE}; font-weight: 600; opacity: 1; }
  .qr-pill ha-icon { --mdc-icon-size: 15px; }

  .qr-box { display: flex; flex-wrap: wrap; align-items: center; gap: 16px; padding: 14px; border-radius: 18px;
    background: rgba(8, 12, 26, 0.65); border: 1px solid color-mix(in srgb, ${BLUE} 38%, transparent); }
  .qr-frame { width: 184px; height: 184px; flex: none; padding: 8px; border-radius: 14px; background: #ffffff;
    box-shadow: 0 10px 26px rgba(0, 0, 0, 0.35); margin: 0 auto; }
  .qr-frame svg { width: 100%; height: 100%; display: block; }
  .qr-info { flex: 1 1 200px; min-width: 0; display: flex; flex-direction: column; gap: 8px; }
  .qr-title { font-size: 16px; font-weight: 700; }
  .qr-sub { font-size: 12.5px; opacity: 0.75; }
  .pass-row { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
  .pass-chip { display: inline-flex; align-items: center; gap: 6px; padding: 6px 10px; border-radius: 10px;
    background: rgba(255, 255, 255, 0.06); border: 1px solid rgba(255, 255, 255, 0.12); font-size: 13px; max-width: 100%; word-break: break-all; }
  .icon-btn { width: 34px; height: 34px; border-radius: 10px; display: grid; place-items: center;
    background: rgba(255, 255, 255, 0.07); border: 1px solid rgba(255, 255, 255, 0.12); }
  .icon-btn ha-icon { --mdc-icon-size: 18px; }
  .status-msg { font-size: 12.5px; padding: 8px 10px; border-radius: 12px; background: rgba(255, 176, 96, 0.12); color: ${AMBER}; }
  .empty { font-size: 13px; opacity: 0.72; padding: 6px 2px; }
`;

const BaseElement = globalThis.HTMLElement ?? class {};

export class HuisWifi extends BaseElement {
  constructor() {
    super();
    this._open = false;
    this._selectedId = null;
    this._showPass = false;
    this._copiedId = null;
    this._lastRefreshAt = 0;
    this._signature = '';
    this.attachShadow?.({ mode: 'open' });
  }

  get _hass() { return document.querySelector('home-assistant')?.hass; }

  connectedCallback() {
    for (const type of ['touchstart', 'touchend', 'touchcancel']) this.addEventListener(type, e => e.stopPropagation());
    this._build();
    this._render();
    this._timer = setInterval(() => this._render(false), POLL_MS);
  }

  disconnectedCallback() { clearInterval(this._timer); }

  _build() {
    this.shadowRoot.innerHTML = `<style>${STYLE}</style><div class="wrap"></div>`;
    this._wrap = this.shadowRoot.querySelector('.wrap');
    this._wrap.addEventListener('click', e => this._onClick(e));
  }

  _model() {
    const entity = this._hass?.states?.[SENSOR];
    const attrs = entity?.attributes ?? {};
    const networks = Array.isArray(attrs.netwerken) ? attrs.netwerken : [];
    return {
      state: entity?.state ?? 'unknown',
      networks,
      updatedAt: attrs.bijgewerkt ?? null,
      error: attrs.fout ?? null
    };
  }

  _triggerLiveRefresh(force = false) {
    const now = Date.now();
    if (!force && now - this._lastRefreshAt < REFRESH_THROTTLE_MS) return;
    this._lastRefreshAt = now;
    this._hass?.callService('input_button', 'press', { entity_id: REFRESH_BUTTON });
  }

  async _onClick(e) {
    const btn = e.target.closest('button');
    if (!btn) return;

    if (btn.dataset.action === 'toggle-open') {
      this._open = !this._open;
      if (this._open) this._triggerLiveRefresh(false);
      else {
        this._selectedId = null;
        this._showPass = false;
      }
      this._render(true);
      return;
    }

    if (btn.dataset.action === 'refresh') {
      this._triggerLiveRefresh(true);
      this._render(true);
      return;
    }

    if (btn.dataset.netId) {
      const id = btn.dataset.netId;
      this._selectedId = this._selectedId === id ? null : id;
      this._showPass = false;
      this._copiedId = null;
      this._render(true);
      return;
    }

    if (btn.dataset.action === 'toggle-pass') {
      this._showPass = !this._showPass;
      this._render(true);
      return;
    }

    if (btn.dataset.action === 'copy-pass') {
      const { networks } = this._model();
      const selected = networks.find(n => n.id === this._selectedId);
      if (selected?.wachtwoord && navigator?.clipboard?.writeText) {
        try {
          await navigator.clipboard.writeText(selected.wachtwoord);
          this._copiedId = selected.id;
          this._render(true);
          setTimeout(() => {
            if (this._copiedId === selected.id) {
              this._copiedId = null;
              this._render(true);
            }
          }, 2000);
        } catch { /* klembord geblokkeerd */ }
      }
    }
  }

  _render(force = true) {
    if (!this._wrap) return;
    const model = this._model();
    const sig = JSON.stringify([this._open, this._selectedId, this._showPass, this._copiedId, model]);
    if (!force && sig === this._signature) return;
    this._signature = sig;

    const triggerHtml = `<button type="button" class="trigger" data-action="toggle-open" aria-expanded="${this._open}">
      <span class="icoon"><ha-icon icon="mdi:wifi"></ha-icon></span>
      <span>
        <div class="titel">WiFi</div>
        <div class="sub">${this._open ? 'Tik opnieuw om te verbergen' : 'Tik voor netwerken en QR-code'}</div>
      </span>
      <span class="chev"><ha-icon icon="mdi:chevron-down"></ha-icon></span>
    </button>`;

    if (!this._open) {
      this._wrap.innerHTML = triggerHtml;
      return;
    }

    const updatedLabel = model.updatedAt
      ? `Live: ${new Date(model.updatedAt).toLocaleTimeString('nl-NL', { hour: '2-digit', minute: '2-digit' })}`
      : 'Live via ASUS Router';

    const selected = model.networks.find(n => n.id === this._selectedId) ?? null;

    const cardsHtml = model.networks.length
      ? `<div class="grid">${model.networks.map(n => {
          const isOpen = selected?.id === n.id;
          const bands = Array.isArray(n.banden) && n.banden.length ? n.banden.join(' · ') : '';
          return `<button type="button" class="net-btn" data-net-id="${esc(n.id)}" aria-expanded="${isOpen}">
            <div class="net-top">
              <div class="net-name"><ha-icon icon="mdi:wifi"></ha-icon><span>${esc(n.naam || n.ssid)}</span></div>
              ${n.gast ? '<span class="badge guest">Gast</span>' : ''}
              <span class="badge ${n.aan ? 'on' : 'off'}">${n.aan ? 'Actief' : 'Uit'}</span>
            </div>
            <div class="net-meta">
              <span>${esc(bands || (n.gast ? 'Gastnetwerk' : 'Hoofdnetwerk'))}</span>
              <span class="qr-pill"><ha-icon icon="mdi:qrcode"></ha-icon>${isOpen ? 'Verberg QR' : 'Toon QR'}</span>
            </div>
          </button>`;
        }).join('')}</div>`
      : `<div class="empty">${model.state === 'unknown' ? 'WiFi-gegevens worden opgehaald…' : 'Geen WiFi-netwerken ontvangen van ASUS Router Studio.'}</div>`;

    let qrHtml = '';
    if (selected) {
      let svg = '';
      try {
        svg = renderQrSvg(buildWifiQrPayload(selected));
      } catch (err) {
        svg = `<div style="padding:12px;color:#0f172a;font-size:12px">${esc(err.message)}</div>`;
      }
      const hasPass = Boolean(selected.wachtwoord);
      qrHtml = `<div class="qr-box">
        <div class="qr-frame">${svg}</div>
        <div class="qr-info">
          <div class="qr-title">${esc(selected.naam || selected.ssid)}</div>
          <div class="qr-sub">Scan met de camera van je telefoon om direct te verbinden.${selected.beveiliging ? ` (${esc(selected.beveiliging)})` : ''}</div>
          ${hasPass ? `<div class="pass-row">
            <span class="pass-chip">${this._showPass ? esc(selected.wachtwoord) : '••••••••••••'}</span>
            <button type="button" class="icon-btn" data-action="toggle-pass" aria-label="Toon of verberg wachtwoord" title="Toon of verberg wachtwoord">
              <ha-icon icon="${this._showPass ? 'mdi:eye-off-outline' : 'mdi:eye-outline'}"></ha-icon>
            </button>
            <button type="button" class="icon-btn" data-action="copy-pass" aria-label="Kopieer wachtwoord" title="Kopieer wachtwoord">
              <ha-icon icon="${this._copiedId === selected.id ? 'mdi:check' : 'mdi:content-copy'}"></ha-icon>
            </button>
          </div>` : '<div class="qr-sub">Open netwerk (geen wachtwoord).</div>'}
        </div>
      </div>`;
    }

    const errHtml = model.error ? `<div class="status-msg">${esc(model.error)}</div>` : '';

    this._wrap.innerHTML = `${triggerHtml}
      <div class="panel">
        <div class="toolbar">
          <span>${esc(updatedLabel)}</span>
          <button type="button" class="refresh-btn" data-action="refresh"><ha-icon icon="mdi:refresh" style="--mdc-icon-size:15px"></ha-icon>Vernieuw</button>
        </div>
        ${errHtml}
        ${cardsHtml}
        ${qrHtml}
      </div>`;
  }
}

if (typeof customElements !== 'undefined' && !customElements.get('huis-wifi')) customElements.define('huis-wifi', HuisWifi);
