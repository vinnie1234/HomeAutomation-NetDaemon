// Albert Heijn: compleet overzicht van de Albert Heijn-integratie voor Vincent en Carleen.
// Toont alle sensoren, binaire sensoren, attributen en service-resultaten (bonnen, eerder gekochte producten en productdetails):
//   Overzicht, Bonus & Advies, Kassabonnen (+ categorie wijzigen), Koopgewoonten en Kaart/Zegels/Winkel/Berichten.
//
// Gebruik (zie de template albert_heijn_pagina in templates/03_huis_en_meldingen.yaml):
//   import('/local/huis/albert-heijn.js?v=10'); en dan <huis-albert-heijn tab="..."></huis-albert-heijn>
// ?v= ophogen na een wijziging van dit bestand.

const BLUE = '#00ade6';
const ACCENT = '#5b9dff';
const GREEN = '#4ade80';
const AMBER = '#ffb060';
const RED = '#ff6b6b';
const PURPLE = '#a78bfa';

const POLL_MS = 2000;
const OFFERS_PAGE_SIZE = 36;
const KNOWN_CATEGORIES = [
  'Aardappel, groente, fruit',
  'Vlees, vis',
  'Kaas, vleeswaren',
  'Zuivel, eieren',
  'Brood, bakkerij',
  'Ontbijt, beleg',
  'Pasta, rijst, wereldkeuken',
  'Snoep, koek, chips',
  'Frisdrank, sap, koffie, thee',
  'Bier, wijn',
  'Diepvries',
  'Huishouden',
  'Drogisterij',
  'Baby, kind',
  'Huisdier',
  'Statiegeld',
  'Overig'
];

export const esc = text => String(text ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

export const safeUrl = url => (/^https?:\/\//i.test(String(url ?? '').trim()) ? String(url).trim() : null);

export function formatEuro(value) {
  const num = Number(value);
  if (!Number.isFinite(num)) return '–';
  return `€ ${num.toLocaleString('nl-NL', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
}

export function formatNumber(value, decimals = 0) {
  const num = Number(value);
  if (!Number.isFinite(num)) return '–';
  return num.toLocaleString('nl-NL', { minimumFractionDigits: decimals, maximumFractionDigits: decimals });
}

export function formatDate(value, withYear = false) {
  if (!value) return '–';
  const d = new Date(String(value).length === 10 ? `${value}T12:00:00` : value);
  if (Number.isNaN(d.getTime())) return String(value);
  return d.toLocaleDateString('nl-NL', {
    day: 'numeric',
    month: 'short',
    ...(withYear ? { year: 'numeric' } : {}),
    timeZone: 'Europe/Amsterdam'
  });
}

export function formatDateTime(value) {
  if (!value) return '–';
  const d = new Date(value);
  if (Number.isNaN(d.getTime())) return String(value);
  return d.toLocaleString('nl-NL', {
    weekday: 'short',
    day: 'numeric',
    month: 'short',
    hour: '2-digit',
    minute: '2-digit',
    timeZone: 'Europe/Amsterdam'
  });
}

export function formatMonthLabel(ym) {
  if (!/^\d{4}-\d{2}$/.test(String(ym ?? ''))) return String(ym ?? '');
  const d = new Date(`${ym}-01T12:00:00`);
  return d.toLocaleDateString('nl-NL', { month: 'short', year: '2-digit', timeZone: 'Europe/Amsterdam' });
}

/**
 * Combineert maandtotalen van uitgaven en besparingen tot een gesorteerde lijst (alleen maanden met gegevens, ten hoogste de laatste 12).
 */
export function monthRows(spentMonths, savedMonths) {
  const spent = spentMonths && typeof spentMonths === 'object' ? spentMonths : {};
  const saved = savedMonths && typeof savedMonths === 'object' ? savedMonths : {};
  const keys = [...new Set([...Object.keys(spent), ...Object.keys(saved)])].sort();
  const nonZero = keys.filter(k => (Number(spent[k]) || 0) > 0 || (Number(saved[k]) || 0) > 0);
  const used = (nonZero.length ? nonZero : keys).slice(-12);
  return used.map(month => ({
    month,
    label: formatMonthLabel(month),
    spent: Number(spent[month]) || 0,
    saved: Number(saved[month]) || 0
  }));
}

/**
 * Geeft aan of een productnaam nu openstaat op de boodschappenlijst.
 */
export function isItemOnList(name, todoItems) {
  const norm = s => String(s ?? '').trim().replace(/\s+/g, ' ').toLowerCase();
  const target = norm(name);
  if (!target || !Array.isArray(todoItems)) return false;
  return todoItems.some(it => norm(typeof it === 'string' ? it : it?.summary) === target);
}

/**
 * Zet een categoriedict om naar een gesorteerde lijst met bedragen en percentages.
 */
export function formatCategories(dict) {
  if (!dict || typeof dict !== 'object') return [];
  const entries = Object.entries(dict)
    .map(([name, amount]) => ({ name, amount: Number(amount) || 0 }))
    .filter(item => item.amount > 0)
    .sort((a, b) => b.amount - a.amount);
  const total = entries.reduce((sum, item) => sum + item.amount, 0);
  return entries.map(item => ({ ...item, share: total > 0 ? (item.amount / total) * 100 : 0 }));
}

// ---- Kassabonstatistieken (tijden, weekdagen, topproducten, mandgroottes) ----

const WEEKDAY_NAMES = ['Ma', 'Di', 'Wo', 'Do', 'Vr', 'Za', 'Zo'];
const WEEKDAY_FULL = ['Maandag', 'Dinsdag', 'Woensdag', 'Donderdag', 'Vrijdag', 'Zaterdag', 'Zondag'];
const NL_PARTS_FMT = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Europe/Amsterdam',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
  weekday: 'short',
  hour: '2-digit',
  hourCycle: 'h23'
});
const WEEKDAY_MAP = { Mon: 0, Tue: 1, Wed: 2, Thu: 3, Fri: 4, Sat: 5, Sun: 6 };

export function dutchDateParts(value) {
  const ts = typeof value === 'number' ? value : Date.parse(value);
  if (!Number.isFinite(ts)) return null;
  const parts = Object.fromEntries(NL_PARTS_FMT.formatToParts(ts).map(p => [p.type, p.value]));
  const hour = Number(parts.hour) % 24;
  return {
    ts,
    day: `${parts.year}-${parts.month}-${parts.day}`,
    year: Number(parts.year),
    month: Number(parts.month),
    dayOfMonth: Number(parts.day),
    weekday: WEEKDAY_MAP[parts.weekday] ?? 0,
    hour
  };
}

export function filterReceiptsByPeriod(receipts, period, nowMs = Date.now()) {
  const list = Array.isArray(receipts) ? receipts : [];
  if (period === 'all') return list;
  const nowParts = dutchDateParts(nowMs);
  if (!nowParts) return list;

  // Bereken Nederlandse dagstart (YYYY-MM-DD) als vergelijking op kalenderdag
  const nowDayDate = new Date(Date.UTC(nowParts.year, nowParts.month - 1, nowParts.dayOfMonth));
  const isoDay = d => d.toISOString().slice(0, 10);

  let minDay = null;
  let minTs = null;
  if (period === 'week') {
    const monday = new Date(nowDayDate);
    monday.setUTCDate(nowDayDate.getUTCDate() - nowParts.weekday);
    minDay = isoDay(monday);
  } else if (period === '7d') {
    minTs = nowMs - 7 * 86400000;
  } else if (period === '30d') {
    minTs = nowMs - 30 * 86400000;
  } else if (period === 'year') {
    minDay = `${nowParts.year}-01-01`;
  }

  return list.filter(r => {
    const p = dutchDateParts(r.date);
    if (!p) return false;
    if (minDay && p.day < minDay) return false;
    if (minTs != null && p.ts < minTs) return false;
    return p.ts <= nowMs + 60000;
  });
}

export function computeReceiptStats(receipts, nowMs = Date.now()) {
  const list = (Array.isArray(receipts) ? receipts : []).filter(r => dutchDateParts(r.date));
  if (!list.length) {
    return {
      count: 0,
      totalSpent: 0,
      totalDiscount: 0,
      personalDiscount: 0,
      discountRate: 0,
      avgReceipt: 0,
      avgProducts: 0,
      totalProducts: 0,
      byHour: [],
      byWeekday: WEEKDAY_NAMES.map((label, dayIndex) => ({ dayIndex, label, full: WEEKDAY_FULL[dayIndex], count: 0, spent: 0, avg: 0 })),
      peakHour: null,
      peakDay: null,
      biggestReceipt: null,
      bestDiscountReceipt: null,
      avgIntervalDays: null,
      daysSinceLast: null,
      stores: [],
      basketSizes: []
    };
  }

  const hourBuckets = Array.from({ length: 24 }, (_, hour) => ({ hour, label: `${String(hour).padStart(2, '0')}:00`, count: 0, spent: 0, avg: 0 }));
  const dayBuckets = WEEKDAY_NAMES.map((label, dayIndex) => ({ dayIndex, label, full: WEEKDAY_FULL[dayIndex], count: 0, spent: 0, avg: 0 }));
  const storeMap = new Map();
  let small = 0;
  let medium = 0;
  let large = 0;
  let totalSpent = 0;
  let totalDiscount = 0;
  let personalDiscount = 0;
  let totalProducts = 0;
  let biggestReceipt = list[0];
  let bestDiscountReceipt = list[0];
  const timestamps = [];

  for (const r of list) {
    const p = dutchDateParts(r.date);
    const total = Number(r.total) || 0;
    const disc = Number(r.discount) || 0;
    const pDisc = Number(r.personal_discount) || 0;
    const prods = Number(r.products) || 0;

    timestamps.push(p.ts);
    totalSpent += total;
    totalDiscount += disc;
    personalDiscount += pDisc;
    totalProducts += prods;

    hourBuckets[p.hour].count += 1;
    hourBuckets[p.hour].spent += total;
    dayBuckets[p.weekday].count += 1;
    dayBuckets[p.weekday].spent += total;

    const rawStore = String(r.store || 'Onbekende winkel').trim().replace(/\s+/g, ' ').replace(/\s*,\s*/g, ', ');
    const storeKey = rawStore.toLowerCase();
    const curStore = storeMap.get(storeKey) ?? { store: rawStore, count: 0, spent: 0 };
    // Kies de mooist geschreven variant (niet volledig in hoofdletters zoals VEENENDAAL)
    if (/\b[A-Z]{2,}\b/.test(curStore.store) && !/\b[A-Z]{2,}\b/.test(rawStore)) {
      curStore.store = rawStore;
    }
    curStore.count += 1;
    curStore.spent += total;
    storeMap.set(storeKey, curStore);

    if (total < 15) small += 1;
    else if (total < 50) medium += 1;
    else large += 1;

    if (total > (Number(biggestReceipt.total) || 0)) biggestReceipt = r;
    if (disc > (Number(bestDiscountReceipt.discount) || 0)) bestDiscountReceipt = r;
  }

  for (const b of hourBuckets) b.avg = b.count ? b.spent / b.count : 0;
  for (const b of dayBuckets) b.avg = b.count ? b.spent / b.count : 0;

  const activeHours = hourBuckets.filter(b => b.count > 0).map(b => b.hour);
  const minHour = Math.min(8, ...activeHours);
  const maxHour = Math.max(21, ...activeHours);
  const byHour = hourBuckets.slice(minHour, maxHour + 1);

  const peakHour = [...hourBuckets].sort((a, b) => b.count - a.count || b.spent - a.spent)[0];
  const peakDay = [...dayBuckets].sort((a, b) => b.count - a.count || b.spent - a.spent)[0];

  timestamps.sort((a, b) => a - b);
  let avgIntervalDays = null;
  if (timestamps.length >= 2) {
    avgIntervalDays = (timestamps[timestamps.length - 1] - timestamps[0]) / ((timestamps.length - 1) * 86400000);
  }
  const daysSinceLast = Math.max(0, Math.floor((nowMs - timestamps[timestamps.length - 1]) / 86400000));
  const gross = totalSpent + totalDiscount;

  return {
    count: list.length,
    totalSpent,
    totalDiscount,
    personalDiscount,
    discountRate: gross > 0 ? (totalDiscount / gross) * 100 : 0,
    avgReceipt: totalSpent / list.length,
    avgProducts: totalProducts / list.length,
    totalProducts,
    byHour,
    byWeekday: dayBuckets,
    peakHour: peakHour.count > 0 ? peakHour : null,
    peakDay: peakDay.count > 0 ? peakDay : null,
    biggestReceipt,
    bestDiscountReceipt: (Number(bestDiscountReceipt.discount) || 0) > 0 ? bestDiscountReceipt : null,
    avgIntervalDays,
    daysSinceLast,
    stores: [...storeMap.values()].sort((a, b) => b.count - a.count || b.spent - a.spent),
    basketSizes: [
      { label: 'Klein (< € 15)', count: small, share: (small / list.length) * 100 },
      { label: 'Normaal (€ 15 – € 50)', count: medium, share: (medium / list.length) * 100 },
      { label: 'Groot (€ 50+)', count: large, share: (large / list.length) * 100 }
    ]
  };
}

export function aggregateReceiptLines(detailedReceipts) {
  const map = new Map();
  let totalLines = 0;
  let bonusLines = 0;

  for (const receipt of detailedReceipts ?? []) {
    const seenOnReceipt = new Set();
    for (const line of receipt?.lines ?? []) {
      const name = String(line.product ?? '').trim();
      const amount = Number(line.amount) || 0;
      if (!name || amount <= 0 || line.category === 'Statiegeld') continue;
      const key = name.toUpperCase();
      const qty = Number(line.quantity) || 1;
      totalLines += 1;
      if (line.bonus) bonusLines += 1;

      const entry = map.get(key) ?? {
        product: name,
        category: line.category || 'Overig',
        quantity: 0,
        times: 0,
        spent: 0,
        bonusCount: 0,
        productId: line.product_id ?? null,
        image: line.image ?? null
      };
      entry.quantity += qty;
      entry.spent += amount;
      if (!seenOnReceipt.has(key)) {
        entry.times += 1;
        seenOnReceipt.add(key);
      }
      if (line.bonus) entry.bonusCount += 1;
      if (!entry.productId && line.product_id) entry.productId = line.product_id;
      if (!entry.image && line.image) entry.image = line.image;
      map.set(key, entry);
    }
  }

  const all = [...map.values()];
  return {
    uniqueProducts: all.length,
    bonusLineShare: totalLines > 0 ? (bonusLines / totalLines) * 100 : 0,
    topByCount: [...all].sort((a, b) => b.quantity - a.quantity || b.times - a.times || b.spent - a.spent).slice(0, 10),
    topBySpent: [...all].sort((a, b) => b.spent - a.spent || b.quantity - a.quantity).slice(0, 10)
  };
}

// ---- EAN-13 barcode generator voor de Bonuskaart ----

const EAN_PARITY = ['LLLLLL', 'LLGLGG', 'LLGGLG', 'LLGGGL', 'LGLLGG', 'LGGLLG', 'LGGGLL', 'LGLGLG', 'LGLGGL', 'LGGLGL'];
const EAN_L = ['0001101', '0011001', '0010011', '0111101', '0100011', '0110001', '0101111', '0111011', '0110111', '0001011'];
const EAN_G = ['0100111', '0110011', '0011011', '0100001', '0011101', '0111001', '0000101', '0010001', '0001001', '0010111'];
const EAN_R = ['1110010', '1100110', '1101100', '1000010', '1011100', '1001110', '1010000', '1000100', '1001000', '1010100'];

export function ean13CheckDigit(digits12) {
  let sum = 0;
  for (let i = 0; i < 12; i++) {
    sum += Number(digits12[i]) * (i % 2 === 0 ? 1 : 3);
  }
  return (10 - (sum % 10)) % 10;
}

export function encodeEan13Bits(rawCode) {
  const clean = String(rawCode ?? '').replace(/\D/g, '');
  if (clean.length !== 12 && clean.length !== 13) return null;
  const code = clean.length === 12 ? `${clean}${ean13CheckDigit(clean)}` : clean;
  if (ean13CheckDigit(code.slice(0, 12)) !== Number(code[12])) return null;
  const parity = EAN_PARITY[Number(code[0])];
  let bits = '101';
  for (let i = 1; i <= 6; i++) {
    const d = Number(code[i]);
    bits += parity[i - 1] === 'L' ? EAN_L[d] : EAN_G[d];
  }
  bits += '01010';
  for (let i = 7; i <= 12; i++) {
    bits += EAN_R[Number(code[i])];
  }
  bits += '101';
  return { code, bits };
}

export function renderEan13Svg(rawCode) {
  const encoded = encodeEan13Bits(rawCode);
  if (!encoded) return '';
  const { code, bits } = encoded;
  const quiet = 10;
  const width = quiet * 2 + bits.length;
  const height = 56;
  let paths = '';
  let i = 0;
  while (i < bits.length) {
    if (bits[i] === '1') {
      let len = 1;
      while (bits[i + len] === '1') len++;
      const isGuard = i < 3 || (i >= 45 && i < 50) || i >= 92;
      const barH = isGuard ? 44 : 38;
      paths += `<rect x="${quiet + i}" y="4" width="${len}" height="${barH}" fill="#0f172a"/>`;
      i += len;
    } else {
      i++;
    }
  }
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${width} ${height}" role="img" aria-label="Bonuskaart barcode ${esc(code)}">
    <rect width="${width}" height="${height}" rx="4" fill="#ffffff"/>
    ${paths}
    <text x="5" y="53" font-family="ui-monospace,monospace" font-size="8.5" font-weight="700" fill="#0f172a">${esc(code[0])}</text>
    <text x="${quiet + 24}" y="53" text-anchor="middle" font-family="ui-monospace,monospace" font-size="8.5" font-weight="700" fill="#0f172a">${esc(code.slice(1, 7))}</text>
    <text x="${quiet + 71}" y="53" text-anchor="middle" font-family="ui-monospace,monospace" font-size="8.5" font-weight="700" fill="#0f172a">${esc(code.slice(7, 13))}</text>
  </svg>`;
}

// ---- Filters en modelopbouw uit HA-states ----

const SEGMENT_ORDER = ['AH', 'AH_ONLINE_ONLY', 'ETOS', 'GALL', 'GALL_CUSTOMER_CARD', 'GALL_ONLINE_ONLY', 'FESTIVE_FAVOURITE', 'BONUS_BOX'];
const SEGMENT_META = {
  AH: { label: 'AH', short: 'AH', tone: 'seg-ah' },
  AH_ONLINE_ONLY: { label: 'AH Online', short: 'AH Online', tone: 'seg-online' },
  ETOS: { label: 'Etos', short: 'Etos', tone: 'seg-etos' },
  FESTIVE_FAVOURITE: { label: 'Feestfavorieten', short: 'Feestfavorieten', tone: 'seg-festive' },
  GALL: { label: 'Gall & Gall', short: 'Gall & Gall', tone: 'seg-gall' },
  GALL_CUSTOMER_CARD: { label: 'Gall & Gall (Klantenkaart)', short: 'Gall & Gall', tone: 'seg-gall' },
  GALL_ONLINE_ONLY: { label: 'Gall & Gall Online', short: 'Gall & Gall Online', tone: 'seg-gall' },
  BONUS_BOX: { label: 'Bonus Box', short: 'Bonus Box', tone: 'seg-ah' }
};

export function normalizeSegment(segment) {
  return String(segment || 'AH').trim().toUpperCase() || 'AH';
}

export function formatSegmentLabel(segment, short = false) {
  const key = normalizeSegment(segment);
  const meta = SEGMENT_META[key];
  if (meta) return short ? meta.short : meta.label;
  return key
    .split('_')
    .filter(Boolean)
    .map(w => (w === 'AH' ? 'AH' : w.charAt(0) + w.slice(1).toLowerCase()))
    .join(' ');
}

export function segmentToneClass(segment) {
  return SEGMENT_META[normalizeSegment(segment)]?.tone ?? 'seg-ah';
}

export function filterOffers(offers, { query = '', category = 'all', segment = 'all', onlyActivated = false } = {}) {
  const q = String(query).trim().toLowerCase();
  const targetSeg = segment === 'all' ? 'all' : normalizeSegment(segment);
  return (offers ?? []).filter(o => {
    if (onlyActivated && !o.activated) return false;
    if (category !== 'all' && (o.category || 'Overig') !== category) return false;
    if (targetSeg !== 'all' && normalizeSegment(o.segment) !== targetSeg) return false;
    if (!q) return true;
    return [o.title, o.subtitle, o.label, o.category].some(v => String(v ?? '').toLowerCase().includes(q));
  });
}

export function filterHabits(habits, { query = '', onlyBonus = false, onlyRegular = false, sort = 'due' } = {}) {
  const q = String(query).trim().toLowerCase();
  const filtered = (habits ?? []).filter(h => {
    if (onlyBonus && !h.in_bonus) return false;
    if (onlyRegular && !h.regular) return false;
    if (!q) return true;
    return [h.product, h.category].some(v => String(v ?? '').toLowerCase().includes(q));
  });
  return [...filtered].sort((a, b) => {
    if (sort === 'count') return (b.times_bought ?? 0) - (a.times_bought ?? 0);
    if (sort === 'price') return (b.usual_price ?? 0) - (a.usual_price ?? 0);
    if (sort === 'name') return String(a.product ?? '').localeCompare(String(b.product ?? ''), 'nl');
    return String(a.next_due ?? '9999').localeCompare(String(b.next_due ?? '9999'));
  });
}

export function filterProducts(products, { query = '', category = 'all', onlyBonus = false } = {}) {
  const q = String(query).trim().toLowerCase();
  return (products ?? []).filter(p => {
    if (onlyBonus && !p.bonus) return false;
    if (category !== 'all' && (p.category || 'Overig').split('/')[0].trim() !== category) return false;
    if (!q) return true;
    return [p.title, p.brand, p.category, p.bonus].some(v => String(v ?? '').toLowerCase().includes(q));
  });
}

const PRODUCT_STOP_WORDS = new Set(['ah', 'bonus', 'de', 'het', 'een', 'en', 'van', 'met', 'per', 'stuk', 'stuks', 'pak', 'zak']);

function productTokens(text) {
  return String(text ?? '')
    .normalize('NFKD')
    .replace(/[\u0300-\u036f]/g, '')
    .toLowerCase()
    .replace(/\b\d+([.,]\d+)?\s*(x|g|gr|gram|kg|ml|cl|l|ltr|liter|st|stuks)?\b/g, ' ')
    .replace(/[^a-z0-9 ]+/g, ' ')
    .split(/\s+/)
    .filter(w => w.length >= 3 && !PRODUCT_STOP_WORDS.has(w));
}

function tokenMatches(needle, haystackTokens) {
  return haystackTokens.some(t => t === needle || t.startsWith(needle) || needle.startsWith(t) || (needle.length >= 4 && t.includes(needle)));
}

/**
 * Probeert een verkorte kassabonnaam (zoals "WITTE BOLLEN") te koppelen aan een eerder gekocht product met foto en ID.
 */
export function findMatchingProduct(name, category, products) {
  const words = productTokens(name);
  if (!words.length || !Array.isArray(products) || !products.length) return null;
  const topCat = String(category ?? '').split('/')[0].trim().toLowerCase();
  let best = null;
  let bestScore = 0;

  for (const prod of products) {
    const pWords = productTokens(prod.title);
    if (!pWords.length) continue;
    const hits = words.filter(w => tokenMatches(w, pWords)).length;
    if (hits === 0) continue;
    const pTopCat = String(prod.category ?? '').split('/')[0].trim().toLowerCase();
    const catMatch = Boolean(topCat && pTopCat && topCat === pTopCat);
    if (words.length >= 2 && hits < 2) continue;
    if (words.length === 1 && !catMatch) continue;
    const score = (hits / words.length) + (hits / pWords.length) * 0.5 + (catMatch ? 0.3 : 0);
    if (score > bestScore) {
      bestScore = score;
      best = prod;
    }
  }
  return best;
}

/**
 * Zoekt een bijpassende bonusaanbieding bij een productnaam voor extra plaatje of link.
 */
export function findMatchingOffer(name, offers) {
  const words = productTokens(name);
  if (!words.length || !Array.isArray(offers) || !offers.length) return null;
  let best = null;
  let bestHits = 0;
  for (const offer of offers) {
    const oWords = productTokens(`${offer.title ?? ''} ${offer.subtitle ?? ''}`);
    if (!oWords.length) continue;
    const hits = words.filter(w => tokenMatches(w, oWords)).length;
    const needed = words.length >= 2 ? 2 : 1;
    if (hits >= needed && hits > bestHits) {
      bestHits = hits;
      best = offer;
    }
  }
  return best;
}

/**
 * Voegt catalogusmatches en live AH-zoekresultaten samen zonder dubbele product-id's.
 */
export function mergeSearchOptions(matches, products) {
  const seen = new Set();
  const merged = [];
  for (const item of matches ?? []) {
    if (item?.id == null || seen.has(item.id)) continue;
    seen.add(item.id);
    merged.push({ ...item, fromCatalog: true });
  }
  for (const item of products ?? []) {
    if (item?.id == null || seen.has(item.id)) continue;
    seen.add(item.id);
    merged.push({ ...item, fromCatalog: false });
  }
  return merged;
}

/**
 * Zet het antwoord van albert_heijn.get_product om naar een overzichtelijk object voor het detailvenster.
 */
export function extractProductDetails(raw, fallbackId = null) {
  const p = raw?.product ?? raw ?? {};
  const id = p.id ?? fallbackId;
  const priceV2 = p.priceV2 ?? {};
  const packs = Array.isArray(p.imagePack) ? p.imagePack : p.imagePack ? [p.imagePack] : [];
  const image = packs[0]?.large?.url ?? packs[0]?.medium?.url ?? packs[0]?.small?.url ?? p.image ?? null;
  const nut = p.tradeItem?.nutritions?.[0] ?? null;
  const prepLines = (p.tradeItem?.usage?.preparationInstructions ?? [])
    .flatMap(step => step?.contentLines ?? [])
    .filter(Boolean);
  const unitPrice = priceV2.unitInfo?.price?.amount != null && priceV2.unitInfo?.description
    ? `${formatEuro(priceV2.unitInfo.price.amount)} / ${priceV2.unitInfo.description.toLowerCase()}`
    : null;
  const discountDesc = priceV2.discount?.description
    ?? priceV2.promotionLabel?.tiers?.find(t => t?.description)?.description
    ?? null;
  const nutriscore = (p.icons ?? []).find(ic => String(ic).startsWith('NUTRISCORE_'))?.replace('NUTRISCORE_', '') ?? null;
  const contents = p.tradeItem?.contents ?? {};
  const netContents = Array.isArray(contents.netContents) ? contents.netContents.filter(Boolean).join(', ') : null;
  const contact = p.tradeItem?.contact ?? {};
  const properties = (p.properties ?? [])
    .filter(prop => Array.isArray(prop.values) && prop.values.length && !String(prop.code ?? '').startsWith('sp_') && prop.code !== 'nutriscore')
    .flatMap(prop => prop.values)
    .filter((v, idx, arr) => v && v !== 'Nee' && v !== 'Ja' && arr.indexOf(v) === idx);
  const dietProps = (p.properties ?? [])
    .filter(prop => String(prop.code ?? '').startsWith('sp_include_dieet_') || String(prop.code ?? '').startsWith('sp_include_'))
    .flatMap(prop => prop.values ?? []);

  return {
    id,
    title: p.title ?? `Product #${id ?? ''}`,
    brand: p.brand ?? null,
    unitSize: p.salesUnitSize ?? null,
    category: p.category ?? null,
    summary: p.summary ?? p.tradeItem?.marketing?.description ?? null,
    highlights: Array.isArray(p.highlights) ? p.highlights : (p.tradeItem?.marketing?.features ?? []),
    descriptions: p.tradeItem?.description?.descriptions ?? [],
    image,
    priceNow: priceV2.now?.amount ?? p.listPrice ?? null,
    priceWas: priceV2.was?.amount ?? null,
    unitPrice,
    discount: discountDesc,
    discountUntil: priceV2.discount?.availability?.endDate ?? null,
    nutriscore,
    minBestBeforeDays: p.minBestBeforeDays ?? null,
    onlineAvailable: p.availability?.online?.status === 'AVAILABLE',
    storeAvailable: p.availability?.offline?.status === 'AVAILABLE',
    netContents,
    servingSize: contents.servingSize ?? null,
    servingsPerPackage: contents.servingsPerPackage ?? null,
    properties: [...new Set([...properties, ...dietProps])].slice(0, 14),
    ingredients: p.tradeItem?.ingredients?.statement ?? null,
    allergensContains: p.tradeItem?.ingredients?.allergens?.contains ?? [],
    allergensMayContain: p.tradeItem?.ingredients?.allergens?.mayContain ?? [],
    allergensFreeFrom: p.tradeItem?.ingredients?.allergens?.freeFrom ?? [],
    nutritionTitle: nut?.servingSize ? `Voedingswaarden (per ${nut.servingSize})` : 'Voedingswaarden',
    nutritionRef: nut?.dailyValueIntakeReference ?? null,
    nutrients: nut?.nutrients ?? [],
    preparation: prepLines,
    storage: p.tradeItem?.storage?.instructions ?? [],
    origin: p.tradeItem?.origin?.provenance ?? null,
    contactName: contact.name ?? null,
    contactAddress: contact.address ?? null,
    otherSorts: (p.otherSorts ?? []).map(s => ({
      id: s.id,
      title: s.title,
      unitSize: s.salesUnitSize,
      image: s.imagePack?.[0]?.medium?.url ?? s.imagePack?.[0]?.small?.url ?? null,
      priceNow: s.priceV2?.now?.amount ?? null
    })),
    url: id ? `https://www.ah.nl/producten/product/wi${id}` : null
  };
}

/**
 * Leest alle Albert Heijn-entiteiten uit hass.states, zowel voor het huishouden als per gekoppeld AH-account.
 */
export function extractAhModel(states) {
  const s = states ?? {};
  const get = id => s[id] ?? null;
  const hh = suffix => get(`sensor.albert_heijn_huishouden_${suffix}`);

  // Ontdek alle accounts dynamisch op basis van sensor.albert_heijn_*_account
  const accounts = Object.keys(s)
    .filter(id => /^sensor\.albert_heijn_.+_account$/.test(id))
    .sort()
    .map(id => {
      const slug = id.slice('sensor.albert_heijn_'.length, -'_account'.length);
      const acc = suffix => get(`sensor.albert_heijn_${slug}_${suffix}`);
      const bin = suffix => get(`binary_sensor.albert_heijn_${slug}_${suffix}`);
      return {
        slug,
        account: get(id),
        premium: bin('ah_premium'),
        bonuskaart: acc('bonuskaart'),
        winkel: acc('favoriete_winkel'),
        winkelOpen: bin('favoriete_winkel_open'),
        koopzegels: acc('koopzegels'),
        bonusBox: acc('bonus_box_geactiveerd'),
        berichten: acc('ongelezen_berichten'),
        eerderInBonus: acc('eerder_gekocht_in_de_bonus'),
        uitgavenWeek: acc('uitgegeven_deze_week'),
        uitgavenMaand: acc('uitgegeven_deze_maand'),
        bespaardMaand: acc('bespaard_deze_maand'),
        bespaardJaar: acc('bespaard_dit_jaar'),
        bespaardTotaal: acc('totaal_bespaard'),
        kassabonnen: acc('kassabonnen'),
        laatsteBon: acc('laatste_kassabon'),
        vasteWinkel: acc('vaste_winkel'),
        categorie: acc('grootste_categorie_deze_maand'),
        advies: acc('boodschappenadvies'),
        gewoonten: acc('koopgewoonten')
      };
    });

  return {
    household: {
      bonusweek: hh('bonusweek'),
      bonusaanbiedingen: hh('bonusaanbiedingen'),
      uitgavenWeek: hh('uitgegeven_deze_week'),
      uitgavenMaand: hh('uitgegeven_deze_maand'),
      bespaardMaand: hh('bespaard_deze_maand'),
      bespaardJaar: hh('bespaard_dit_jaar'),
      bespaardTotaal: hh('totaal_bespaard'),
      categorie: hh('grootste_categorie_deze_maand'),
      kassabonnen: hh('kassabonnen'),
      laatsteBon: hh('laatste_kassabon'),
      vasteWinkel: hh('vaste_winkel'),
      advies: hh('boodschappenadvies'),
      gewoonten: hh('koopgewoonten')
    },
    accounts,
    update: get('update.albert_heijn'),
    todo: get('todo.boodschappen')
  };
}

const STAMP_LABELS = {
  STORE_BOOSTED: 'Extra koopzegels',
  STORE: 'Koopzegels winkel',
  ONLINE: 'Koopzegels bezorging',
  PAYOUT: 'Uitbetaling vol boekje',
  REDEEM: 'Verzilverd'
};

const MEMBERSHIP_LABELS = {
  PREMIUM: 'AH Premium',
  DIGITAL_AH_STAMPS: 'Digitale koopzegels',
  DIGITAL_AH_STAMPS_ON: 'Koopzegels actief',
  DIGITAL_AH_STAMPS_BOOSTER: 'Koopzegels Booster (2×)',
  AH_MILES: 'Air Miles gekoppeld',
  PERSONAL_OFFERS: 'Persoonlijke Bonus Box',
  PURCHASES: 'Digitale kassabonnen',
  DIGITAL_SAVINGS: 'Digitaal sparen',
  LOYALTY: 'Bonuskaart',
  WEBSHOP: 'Online bestellen',
  MEMBER: 'Mijn AH'
};

const REASON_LABELS = {
  due: 'Binnenkort weer nodig',
  stock_up: 'Sla in · nu in de bonus'
};

const STYLE = `
  :host { display: block; pointer-events: auto; color: var(--primary-text-color, #f2f4f8); text-align: left; white-space: normal; }
  * { box-sizing: border-box; }
  button, input, select { font: inherit; color: inherit; }
  button { cursor: pointer; border: 0; background: none; }
  button:focus-visible, input:focus-visible, select:focus-visible, a:focus-visible { outline: 2px solid ${BLUE}; outline-offset: 2px; }

  .wrap { display: flex; flex-direction: column; gap: 16px; }

  /* Kop en accountkiezer */
  .top { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 12px; }
  .pills { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; }
  .pill { display: inline-flex; align-items: center; gap: 7px; padding: 8px 14px; border-radius: 999px; font-size: 13.5px; font-weight: 600;
    background: rgba(255, 255, 255, 0.06); border: 1px solid rgba(255, 255, 255, 0.12); }
  .pill ha-icon { --mdc-icon-size: 18px; }
  .pill.ah { background: rgba(0, 173, 230, 0.16); border-color: rgba(0, 173, 230, 0.45); color: #7ce0ff; }
  .pill.open { background: rgba(74, 222, 128, 0.15); border-color: rgba(74, 222, 128, 0.42); color: ${GREEN}; }
  .pill.closed { background: rgba(255, 107, 107, 0.14); border-color: rgba(255, 107, 107, 0.4); color: ${RED}; }
  .pill.premium { background: rgba(255, 200, 61, 0.16); border-color: rgba(255, 200, 61, 0.42); color: #ffd970; }
  .pill.warn { background: rgba(255, 176, 96, 0.16); border-color: rgba(255, 176, 96, 0.45); color: ${AMBER}; }
  .refresh-btn { display: inline-flex; align-items: center; gap: 7px; padding: 9px 15px; border-radius: 13px; font-size: 14px; font-weight: 600;
    background: rgba(0, 173, 230, 0.18); border: 1px solid rgba(0, 173, 230, 0.45); color: #9de8ff; transition: background 0.2s; }
  .refresh-btn:hover { background: rgba(0, 173, 230, 0.28); }
  .refresh-btn[disabled] { opacity: 0.6; cursor: progress; }
  .refresh-btn ha-icon { --mdc-icon-size: 18px; }

  /* Tabs */
  .tabs { display: flex; flex-wrap: wrap; gap: 10px; }
  .tab-btn { display: inline-flex; align-items: center; gap: 8px; padding: 11px 16px; border-radius: 15px; font-size: 14.5px; font-weight: 600;
    background: rgba(255, 255, 255, 0.05); border: 1px solid rgba(255, 255, 255, 0.10); color: rgba(242, 244, 248, 0.8); transition: all 0.2s; }
  .tab-btn:hover { background: rgba(255, 255, 255, 0.10); color: #fff; }
  .tab-btn.active { background: rgba(0, 173, 230, 0.22); border-color: rgba(0, 173, 230, 0.65); color: #fff; box-shadow: 0 0 18px rgba(0, 173, 230, 0.22); }
  .tab-btn ha-icon { --mdc-icon-size: 20px; color: ${BLUE}; }
  .tab-count { font-size: 12px; padding: 2px 8px; border-radius: 999px; background: rgba(255, 255, 255, 0.12); }

  /* Subtabs / filters */
  .subbar { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; padding: 12px 14px; border-radius: 16px;
    background: rgba(255, 255, 255, 0.04); border: 1px solid rgba(255, 255, 255, 0.09); }
  .input, .select { min-height: 44px; padding: 8px 14px; border-radius: 12px; font-size: 14.5px;
    background: rgba(255, 255, 255, 0.07); border: 1px solid rgba(255, 255, 255, 0.16); color: inherit; }
  .input { flex: 1 1 220px; min-width: 170px; }
  .input::placeholder { color: inherit; opacity: 0.48; }
  .select option { background: #121828; color: #f2f4f8; }
  .chip-btn { padding: 8px 14px; border-radius: 999px; font-size: 13.5px; font-weight: 600;
    background: rgba(255, 255, 255, 0.06); border: 1px solid rgba(255, 255, 255, 0.14); color: rgba(242, 244, 248, 0.84); }
  .chip-btn.on { background: rgba(0, 173, 230, 0.22); border-color: rgba(0, 173, 230, 0.6); color: #fff; }
  .seg-pills { flex-basis: 100%; display: flex; flex-wrap: wrap; align-items: center; gap: 7px; padding-top: 8px; border-top: 1px solid rgba(255, 255, 255, 0.07); }
  .seg-btn { display: inline-flex; align-items: center; gap: 6px; padding: 6px 12px; font-size: 13px; }
  .seg-count { font-size: 11.5px; opacity: 0.72; font-variant-numeric: tabular-nums; }

  /* Layout-rasters en kaarten */
  .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(280px, 100%), 1fr)); gap: 14px; }
  .grid-2 { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(380px, 100%), 1fr)); gap: 16px; align-items: start; }
  .grid-4 { display: grid; grid-template-columns: repeat(auto-fit, minmax(min(210px, 100%), 1fr)); gap: 14px; }
  .card { border-radius: 20px; padding: 18px; background: color-mix(in srgb, var(--c, ${BLUE}) 8%, rgba(10, 14, 32, 0.72));
    border: 1px solid color-mix(in srgb, var(--c, ${BLUE}) 36%, transparent); display: flex; flex-direction: column; gap: 10px; }
  .card-head { display: flex; align-items: center; justify-content: space-between; gap: 10px; }
  .card-title { display: flex; align-items: center; gap: 8px; font-size: 13px; font-weight: 700; letter-spacing: 0.1em; text-transform: uppercase; opacity: 0.8; }
  .card-title ha-icon { --mdc-icon-size: 20px; color: var(--c, ${BLUE}); }
  .big { font-size: 30px; font-weight: 700; color: var(--c, ${BLUE}); font-variant-numeric: tabular-nums; line-height: 1.15; }
  .muted { font-size: 13.5px; opacity: 0.76; line-height: 1.45; }
  .kv { display: flex; flex-direction: column; gap: 7px; font-size: 14px; }
  .kv > div { display: flex; justify-content: space-between; gap: 12px; align-items: baseline; }
  .kv span { opacity: 0.78; }
  .kv b { font-variant-numeric: tabular-nums; text-align: right; }

  /* Maandgrafiek */
  .chart { display: grid; grid-template-columns: repeat(auto-fit, minmax(46px, 1fr)); gap: 10px; align-items: end; padding-top: 12px; }
  .bar-col { display: flex; flex-direction: column; align-items: center; gap: 6px; }
  .bar-pair { height: 128px; width: 100%; display: flex; align-items: flex-end; justify-content: center; gap: 4px; }
  .bar { width: 14px; border-radius: 6px 6px 2px 2px; min-height: 3px; transition: height 0.25s ease; }
  .bar.spent { background: linear-gradient(180deg, ${BLUE}, rgba(0, 173, 230, 0.45)); }
  .bar.saved { background: linear-gradient(180deg, ${GREEN}, rgba(74, 222, 128, 0.45)); }
  .bar-val { font-size: 11px; opacity: 0.82; font-variant-numeric: tabular-nums; white-space: nowrap; }
  .bar-lbl { font-size: 12px; opacity: 0.72; white-space: nowrap; }
  .legend { display: flex; gap: 14px; font-size: 13px; opacity: 0.85; }
  .legend i { display: inline-block; width: 11px; height: 11px; border-radius: 3px; margin-right: 6px; vertical-align: -1px; }

  /* Voortgangsbalken (categorieen, koopzegels) */
  .prog-list { display: flex; flex-direction: column; gap: 10px; }
  .prog-item { display: flex; flex-direction: column; gap: 5px; font-size: 14px; }
  .prog-top { display: flex; justify-content: space-between; gap: 8px; }
  .prog-track { height: 8px; border-radius: 999px; background: rgba(255, 255, 255, 0.08); overflow: hidden; }
  .prog-fill { height: 100%; border-radius: 999px; background: var(--c, ${BLUE}); }

  /* Product-, aanbieding- en advieskaarten */
  .item-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(min(350px, 100%), 1fr)); gap: 14px; }
  .item-card { display: grid; grid-template-columns: 84px 1fr; gap: 14px; padding: 15px; border-radius: 18px;
    background: rgba(255, 255, 255, 0.05); border: 1px solid rgba(255, 255, 255, 0.11); align-items: start;
    transition: transform 0.15s ease, border-color 0.2s ease, background 0.2s ease; }
  .item-card.clickable { cursor: pointer; }
  .item-card.clickable:hover { transform: translateY(-1px); border-color: rgba(0, 173, 230, 0.55); background: rgba(0, 173, 230, 0.08); }
  .item-card.bonus { border-color: rgba(255, 176, 96, 0.45); background: rgba(255, 176, 96, 0.06); }
  .item-card.bonus.clickable:hover { border-color: rgba(255, 176, 96, 0.8); background: rgba(255, 176, 96, 0.11); }
  .thumb { width: 84px; height: 84px; border-radius: 14px; background: #fff; object-fit: contain; padding: 5px; }
  .thumb-empty { width: 84px; height: 84px; border-radius: 14px; background: rgba(255, 255, 255, 0.07); display: grid; place-items: center; color: rgba(242, 244, 248, 0.55); }
  .thumb-empty ha-icon { --mdc-icon-size: 32px; }
  .item-body { min-width: 0; display: flex; flex-direction: column; gap: 6px; }
  .item-title { font-size: 16px; font-weight: 700; line-height: 1.3; }
  .item-sub { font-size: 13.5px; opacity: 0.76; line-height: 1.35; }
  .badges { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 2px; }
  .badge { font-size: 12.5px; font-weight: 700; padding: 3px 9px; border-radius: 8px; background: rgba(255, 255, 255, 0.10); }
  .badge.bonus { background: rgba(255, 140, 0, 0.24); color: #ffbe66; border: 1px solid rgba(255, 140, 0, 0.45); }
  .badge.green { background: rgba(74, 222, 128, 0.18); color: ${GREEN}; }
  .badge.blue { background: rgba(0, 173, 230, 0.18); color: #7ce0ff; }
  .badge.red { background: rgba(255, 107, 107, 0.18); color: ${RED}; }
  .badge.seg-ah { background: rgba(0, 173, 230, 0.20); color: #7ce0ff; border: 1px solid rgba(0, 173, 230, 0.40); }
  .badge.seg-online { background: rgba(91, 157, 255, 0.20); color: #a8caff; border: 1px solid rgba(91, 157, 255, 0.40); }
  .badge.seg-etos { background: rgba(236, 72, 153, 0.20); color: #f9a8d4; border: 1px solid rgba(236, 72, 153, 0.42); }
  .badge.seg-gall { background: rgba(167, 139, 250, 0.20); color: #c4b5fd; border: 1px solid rgba(167, 139, 250, 0.42); }
  .badge.seg-festive { background: rgba(251, 191, 36, 0.20); color: #fde68a; border: 1px solid rgba(251, 191, 36, 0.42); }
  .item-actions { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 4px; }
  .mini-btn { display: inline-flex; align-items: center; gap: 6px; padding: 6px 12px; min-height: 34px; border-radius: 10px; font-size: 13px; font-weight: 600;
    background: rgba(255, 255, 255, 0.09); border: 1px solid rgba(255, 255, 255, 0.16); text-decoration: none; color: inherit; }
  .mini-btn:hover { background: rgba(0, 173, 230, 0.24); border-color: rgba(0, 173, 230, 0.55); }
  .mini-btn ha-icon { --mdc-icon-size: 16px; }

  /* Kassabonnen */
  .receipts-layout { display: grid; grid-template-columns: minmax(280px, 380px) 1fr; gap: 16px; align-items: start; }
  @media (max-width: 820px) { .receipts-layout { grid-template-columns: 1fr; } }
  .receipt-list { display: flex; flex-direction: column; gap: 8px; max-height: 580px; overflow: auto; padding-right: 4px; }
  .receipt-row { width: 100%; text-align: left; padding: 12px 14px; border-radius: 14px; display: grid; grid-template-columns: 1fr auto; gap: 4px 10px;
    background: rgba(255, 255, 255, 0.04); border: 1px solid rgba(255, 255, 255, 0.09); }
  .receipt-row:hover { background: rgba(255, 255, 255, 0.08); }
  .receipt-row.active { background: rgba(0, 173, 230, 0.18); border-color: rgba(0, 173, 230, 0.6); }
  .line-list { display: flex; flex-direction: column; gap: 8px; }
  .line-row { display: grid; grid-template-columns: 48px 1fr auto; gap: 12px; align-items: center; padding: 10px 12px; border-radius: 14px;
    background: rgba(255, 255, 255, 0.04); border: 1px solid rgba(255, 255, 255, 0.08); }
  .line-row.clickable { cursor: pointer; }
  .line-row.clickable:hover { border-color: rgba(0, 173, 230, 0.5); background: rgba(0, 173, 230, 0.07); }
  .line-thumb { width: 48px; height: 48px; border-radius: 10px; object-fit: contain; background: #fff; padding: 3px; }
  .line-thumb-empty { width: 48px; height: 48px; border-radius: 10px; background: rgba(255, 255, 255, 0.07); display: grid; place-items: center; opacity: 0.65; }
  .cat-edit { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 8px; align-items: center; }

  /* Barcode */
  .barcode-box { background: #fff; border-radius: 16px; padding: 12px 14px; max-width: 340px; box-shadow: 0 8px 24px rgba(0, 0, 0, 0.35); }
  .barcode-box svg { width: 100%; height: auto; display: block; }

  /* Openingstijden & berichten */
  .hours-table { display: flex; flex-direction: column; gap: 5px; font-size: 14px; }
  .hours-row { display: flex; justify-content: space-between; padding: 6px 10px; border-radius: 9px; }
  .hours-row.today { background: rgba(0, 173, 230, 0.16); border: 1px solid rgba(0, 173, 230, 0.35); font-weight: 700; }

  /* Statistieken-grafieken */
  .stat-bars { display: flex; align-items: flex-end; gap: 8px; overflow-x: auto; padding: 12px 2px 4px; }
  .stat-col { flex: 1 0 36px; min-width: 36px; display: flex; flex-direction: column; align-items: center; gap: 6px; }
  .stat-track { width: 100%; height: 120px; display: flex; align-items: flex-end; justify-content: center; }
  .stat-bar { width: min(26px, 80%); border-radius: 7px 7px 2px 2px; min-height: 3px; transition: height 0.25s ease; }
  .stat-top-row { display: grid; grid-template-columns: 28px 1fr auto; gap: 10px; align-items: center; padding: 9px 11px; border-radius: 13px;
    background: rgba(255, 255, 255, 0.04); border: 1px solid rgba(255, 255, 255, 0.08); }
  .stat-top-row.clickable { cursor: pointer; }
  .stat-top-row.clickable:hover { border-color: rgba(0, 173, 230, 0.55); background: rgba(0, 173, 230, 0.08); }
  .rank { width: 28px; height: 28px; border-radius: 9px; display: grid; place-items: center; font-size: 13px; font-weight: 700;
    background: rgba(0, 173, 230, 0.16); color: #7ce0ff; }

  /* Detailvenster (op document.body zodat position: fixed altijd het echte scherm volgt) */
  .modal-back { position: fixed; inset: 0; z-index: 2147483000; background: rgba(4, 7, 18, 0.76); backdrop-filter: blur(5px);
    display: flex; align-items: center; justify-content: center; padding: 16px; overscroll-behavior: contain;
    color: var(--primary-text-color, #f2f4f8); font-family: var(--paper-font-body1_-_font-family, Roboto, sans-serif); text-align: left; }
  .modal { width: min(720px, 100%); max-height: 88dvh; overflow: auto; border-radius: 24px; padding: 22px 24px; background: #121828;
    border: 1.5px solid rgba(0, 173, 230, 0.55); box-shadow: 0 24px 64px rgba(0, 0, 0, 0.65); display: flex; flex-direction: column; gap: 14px;
    overscroll-behavior: contain; }
  .modal-head { display: flex; align-items: start; justify-content: space-between; gap: 12px; }
  .modal-close { width: 42px; height: 42px; border-radius: 50%; background: rgba(255, 255, 255, 0.10); font-size: 18px; display: grid; place-items: center; flex: none; }
  .modal-hero { display: flex; gap: 16px; align-items: center; flex-wrap: wrap; }
  .modal-img { width: 104px; height: 104px; border-radius: 16px; background: #fff; object-fit: contain; padding: 6px; flex: none; }
  .modal-section { padding: 12px 14px; border-radius: 14px; background: rgba(255, 255, 255, 0.04); border: 1px solid rgba(255, 255, 255, 0.08); display: flex; flex-direction: column; gap: 6px; }
  .notice { padding: 12px 14px; border-radius: 14px; font-size: 14px; background: rgba(0, 173, 230, 0.14); border: 1px solid rgba(0, 173, 230, 0.4); }
  .notice.err { background: rgba(255, 107, 107, 0.15); border-color: rgba(255, 107, 107, 0.45); color: #ffd2d2; }
  .link-bar { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
  .pick-list { display: flex; flex-direction: column; gap: 8px; }
  .pick-row { display: grid; grid-template-columns: 52px 1fr auto; gap: 12px; align-items: center; padding: 10px 12px; border-radius: 14px;
    background: rgba(255, 255, 255, 0.04); border: 1px solid rgba(255, 255, 255, 0.10); }
  .pick-row.active { border-color: rgba(74, 222, 128, 0.55); background: rgba(74, 222, 128, 0.08); }
  .more-btn { align-self: center; padding: 11px 22px; border-radius: 13px; font-size: 14px; font-weight: 700;
    background: rgba(255, 255, 255, 0.08); border: 1px solid rgba(255, 255, 255, 0.18); }
  .empty { padding: 22px; text-align: center; opacity: 0.75; font-size: 14.5px; }
  .footer-note { font-size: 12.5px; opacity: 0.65; display: flex; flex-wrap: wrap; justify-content: space-between; gap: 8px; }
`;

const BaseElement = globalThis.HTMLElement ?? class {};

const SUBVIEW_PATHS = {
  overzicht: '/dashboard-huis/albert-heijn',
  bonus: '/dashboard-huis/albert-heijn-bonus',
  kassabonnen: '/dashboard-huis/albert-heijn-bonnen',
  gewoonten: '/dashboard-huis/albert-heijn-gewoonten',
  kaart: '/dashboard-huis/albert-heijn-kaart',
  statistieken: '/dashboard-huis/albert-heijn-statistieken'
};

// Gedeelde cache tussen subpagina's zodat wisselen tussen Bonnen, Statistieken en Bonus direct werkt
const SHARED_CACHE = {
  allReceipts: null,
  receiptCache: new Map(),
  allProducts: null,
  todoItems: [],
  todoSig: '',
  jumpReceiptId: null,
  selectedReceiptId: null,
  accountSlug: null
};

export class HuisAlbertHeijn extends BaseElement {
  constructor() {
    super();
    this._tab = 'overzicht';
    this._hideInternalTabs = false;
    this._accountSlug = SHARED_CACHE.accountSlug;
    this._catPeriod = 'this_month';

    // Filters voor bonus & eerder gekocht
    this._bonusSub = 'advies'; // advies | eerder | box | alles
    this._offerQuery = '';
    this._offerCat = 'all';
    this._offerSeg = 'AH';
    this._offerLimit = OFFERS_PAGE_SIZE;

    // Eerder gekocht (via service voor alle producten)
    this._allProducts = SHARED_CACHE.allProducts;
    this._allProductsLoading = false;
    this._prodQuery = '';
    this._prodCat = 'all';
    this._prodBonusOnly = false;
    this._prodLimit = OFFERS_PAGE_SIZE;

    // Gewoonten
    this._habitQuery = '';
    this._habitBonusOnly = false;
    this._habitRegularOnly = false;
    this._habitSort = 'due';

    // Kassabonnen & statistieken
    this._receipts = SHARED_CACHE.allReceipts;
    this._allReceipts = SHARED_CACHE.allReceipts;
    this._receiptsLoading = false;
    this._receiptCache = SHARED_CACHE.receiptCache;
    this._statsPeriod = 'all';
    this._statsDetailsLoading = false;
    this._receiptSearch = '';
    this._receiptSince = '';
    this._receiptUntil = '';
    this._selectedReceiptId = SHARED_CACHE.jumpReceiptId ?? SHARED_CACHE.selectedReceiptId;
    this._receiptDetail = this._selectedReceiptId ? (this._receiptCache.get(this._selectedReceiptId) ?? null) : null;
    this._receiptDetailLoading = false;
    this._receiptDetailError = null;
    this._editingCategoryFor = null;
    this._customCategoryText = '';

    // AH live zoeken (in Bonus & Advies -> AH Zoeken)
    this._searchQuery = '';
    this._searchBoughtOnly = false;
    this._searchResults = null;
    this._searchLoading = false;
    this._searchError = null;

    // Productdetail-venster
    this._productModal = null;
    this._productLoading = false;

    // Feedback / status
    this._refreshing = false;
    this._statusMsg = null;
    this._todoItems = SHARED_CACHE.todoItems;
    this._addingItems = new Set();
    this._bound = false;
    this._keyBound = false;
    this._lastSig = '';

    this.attachShadow?.({ mode: 'open' });
  }

  get _hass() {
    return document.querySelector('home-assistant')?.hass;
  }

  connectedCallback() {
    const attrTab = this.getAttribute('tab');
    if (attrTab && SUBVIEW_PATHS[attrTab]) {
      this._tab = attrTab;
      this._hideInternalTabs = true;
    }
    this._build();
    this._renderAll(true);
    this._syncTodoItems(false);
    if (this._tab === 'kassabonnen') {
      if (SHARED_CACHE.jumpReceiptId) {
        const jumpId = SHARED_CACHE.jumpReceiptId;
        SHARED_CACHE.jumpReceiptId = null;
        this._loadReceiptDetail(jumpId);
      }
      if (!this._receipts) this._loadReceipts();
      else if (this._selectedReceiptId && !this._receiptDetail) {
        this._loadReceiptDetail(this._selectedReceiptId);
      } else if (!this._selectedReceiptId && this._receipts.receipts?.[0]?.id) {
        this._loadReceiptDetail(this._receipts.receipts[0].id);
      }
    } else if (this._tab === 'statistieken') {
      this._ensureStatsReceiptsLoaded();
    }
    clearInterval(this._timer);
    this._timer = setInterval(() => this._poll(), POLL_MS);
    if (!this._keyBound) {
      this._keyBound = true;
      this._onKeyDown = e => {
        if (e.key === 'Escape' && this._productModal) {
          this._productModal = null;
          this._renderModal();
        }
      };
      window.addEventListener('keydown', this._onKeyDown);
    }
  }

  disconnectedCallback() {
    clearInterval(this._timer);
    if (this._onKeyDown) {
      window.removeEventListener('keydown', this._onKeyDown);
      this._keyBound = false;
    }
    this._removeModalHost();
  }

  _build() {
    this.shadowRoot.innerHTML = `<style>${STYLE}</style>
      <div class="wrap">
        <div class="top"></div>
        <div class="tabs"></div>
        <div class="status-host"></div>
        <div class="body"></div>
        <div class="footer-host"></div>
      </div>`;
    this._topEl = this.shadowRoot.querySelector('.top');
    this._tabsEl = this.shadowRoot.querySelector('.tabs');
    this._statusEl = this.shadowRoot.querySelector('.status-host');
    this._bodyEl = this.shadowRoot.querySelector('.body');
    this._footerEl = this.shadowRoot.querySelector('.footer-host');

    // Luisteraars maar één keer op shadowRoot zetten zodat opnieuw koppelen door button-card geen dubbele klikken geeft
    if (!this._bound) {
      this._bound = true;
      for (const type of ['touchstart', 'touchend', 'touchcancel']) {
        this.addEventListener(type, e => e.stopPropagation());
      }
      this.shadowRoot.addEventListener('click', e => this._onClick(e));
      this.shadowRoot.addEventListener('input', e => this._onInput(e));
      this.shadowRoot.addEventListener('change', e => this._onChange(e));
      this.shadowRoot.addEventListener('keydown', e => {
        if (e.key === 'Enter' && e.target?.dataset?.filter === 'ah-search-query') {
          e.preventDefault();
          this._searchAh(e.target.value, this._searchBoughtOnly);
        }
      });
    }
  }

  _ensureModalHost() {
    if (this._modalHost && this._modalHost.isConnected) return this._modalRoot;
    const host = document.createElement('div');
    host.id = 'huis-ah-modal-host';
    const shadow = host.attachShadow({ mode: 'open' });
    shadow.innerHTML = `<style>${STYLE}</style><div class="modal-root"></div>`;
    shadow.addEventListener('click', e => this._onClick(e));
    shadow.addEventListener('input', e => this._onInput(e));
    shadow.addEventListener('change', e => this._onChange(e));
    shadow.addEventListener('keydown', e => this._onModalKeyDown(e));
    document.body.appendChild(host);
    this._modalHost = host;
    this._modalRoot = shadow.querySelector('.modal-root');
    return this._modalRoot;
  }

  _onModalKeyDown(e) {
    if (e.key !== 'Enter') return;
    const el = e.target;
    if (el?.dataset?.modalInput === 'link-query' && this._productModal?.kind === 'link') {
      e.preventDefault();
      this._searchInLinkModal(el.value, this._productModal.boughtOnly);
    }
  }

  _removeModalHost() {
    this._modalHost?.remove();
    this._modalHost = null;
    this._modalRoot = null;
  }

  _stateSig(hass) {
    if (!hass?.states) return '';
    return Object.entries(hass.states)
      .filter(([id]) => id.includes('albert_heijn') || id === 'todo.boodschappen')
      .map(([id, st]) => `${id}:${st.state}:${st.last_updated}`)
      .sort()
      .join('|');
  }

  _poll() {
    const sig = this._stateSig(this._hass);
    if (sig && sig !== this._lastSig) {
      this._lastSig = sig;
      this._renderAll(false);
      this._syncTodoItems(false);
    }
  }

  _isOnTodoList(name) {
    return isItemOnList(name, this._todoItems);
  }

  async _syncTodoItems(force = false) {
    const todoState = this._hass?.states?.['todo.boodschappen'];
    if (!todoState || !this._hass) return;
    const todoSig = `${todoState.state}:${todoState.last_updated}`;
    if (!force && todoSig === SHARED_CACHE.todoSig) return;
    SHARED_CACHE.todoSig = todoSig;
    try {
      const res = await this._hass.callWS({
        type: 'call_service',
        domain: 'todo',
        service: 'get_items',
        service_data: { status: 'needs_action' },
        target: { entity_id: 'todo.boodschappen' },
        return_response: true
      });
      const items = res?.response?.['todo.boodschappen']?.items ?? res?.['todo.boodschappen']?.items ?? [];
      SHARED_CACHE.todoItems = items;
      this._todoItems = items;
      this._renderTodoButtons();
    } catch { /* todo lijst niet leesbaar */ }
  }

  _renderTodoButtons() {
    if (this._tab === 'overzicht' && !this._hasActiveInput()) {
      this._renderTabBody();
    } else if (this._tab === 'bonus' || this._tab === 'gewoonten') {
      this._renderResultsOnly();
    }
    if (this._productModal) this._renderModal();
  }

  _model() {
    return extractAhModel(this._hass?.states);
  }

  _activeAccount(model) {
    if (!model.accounts.length) return null;
    return model.accounts.find(a => a.slug === this._accountSlug) ?? model.accounts[0];
  }

  _setStatus(text, isError = false) {
    this._statusMsg = text ? { text, isError } : null;
    this._renderStatus();
  }

  async _callResponseService(service, data = {}) {
    if (!this._hass) throw new Error('Home Assistant niet verbonden');
    const res = await this._hass.callWS({
      type: 'call_service',
      domain: 'albert_heijn',
      service,
      service_data: data,
      return_response: true
    });
    return res?.response ?? res;
  }

  async _refreshAll() {
    if (this._refreshing || !this._hass) return;
    this._refreshing = true;
    this._renderTop(this._model());
    try {
      await this._hass.callService('albert_heijn', 'refresh', {});
      this._receipts = null;
      this._allReceipts = null;
      SHARED_CACHE.allReceipts = null;
      this._receiptCache.clear();
      this._allProducts = null;
      SHARED_CACHE.allProducts = null;
      this._setStatus('Gegevens worden ververst bij Albert Heijn…');
      setTimeout(() => {
        if (this._statusMsg?.text?.startsWith('Gegevens worden ververst')) this._setStatus(null);
      }, 4000);
    } catch (err) {
      this._setStatus(`Vernieuwen mislukt: ${err?.message ?? 'onbekende fout'}`, true);
    } finally {
      this._refreshing = false;
      this._renderTop(this._model());
    }
  }

  async _loadReceipts() {
    if (this._receiptsLoading) return;
    this._receiptsLoading = true;
    this._renderTabBody();
    try {
      const data = { limit: 1000 };
      if (this._receiptSince) data.since = this._receiptSince;
      if (this._receiptUntil) data.until = this._receiptUntil;
      const resp = await this._callResponseService('get_receipts', data);
      this._receipts = resp;
      if (!this._receiptSince && !this._receiptUntil) {
        this._allReceipts = resp;
        SHARED_CACHE.allReceipts = resp;
      }
      const firstId = resp?.receipts?.[0]?.id;
      if (!this._selectedReceiptId && firstId) {
        this._selectedReceiptId = firstId;
        this._loadReceiptDetail(firstId);
      } else if (this._selectedReceiptId && !this._receiptDetail) {
        this._loadReceiptDetail(this._selectedReceiptId);
      }
      if (this._tab === 'statistieken') this._ensureStatsDetails();
    } catch (err) {
      this._setStatus(`Kassabonnen laden mislukt: ${err?.message ?? 'onbekende fout'}`, true);
    } finally {
      this._receiptsLoading = false;
      this._renderTabBody();
    }
  }

  async _loadReceiptDetail(receiptId) {
    if (!receiptId) return;
    this._selectedReceiptId = receiptId;
    SHARED_CACHE.selectedReceiptId = receiptId;
    this._receiptDetailError = null;
    this._editingCategoryFor = null;
    this._renderReceiptListOnly();
    if (this._receiptCache.has(receiptId)) {
      this._receiptDetail = this._receiptCache.get(receiptId);
      this._receiptDetailLoading = false;
      this._renderReceiptDetailArea();
      return;
    }
    this._receiptDetail = null;
    this._receiptDetailLoading = true;
    this._renderReceiptDetailArea();
    try {
      const resp = await this._callResponseService('get_receipt', { receipt_id: receiptId });
      this._receiptCache.set(receiptId, resp);
      if (this._selectedReceiptId === receiptId) {
        this._receiptDetail = resp;
      }
    } catch (err) {
      const msg = err?.message ?? 'onbekende fout';
      if (this._selectedReceiptId === receiptId) {
        this._receiptDetailError = `Kassabon laden mislukt: ${msg}`;
      }
      this._setStatus(`Kassabon laden mislukt: ${msg}`, true);
    } finally {
      if (this._selectedReceiptId === receiptId) {
        this._receiptDetailLoading = false;
        this._renderReceiptDetailArea();
      }
    }
  }

  async _ensureStatsReceiptsLoaded() {
    if (!this._allReceipts && !this._receiptsLoading) {
      this._receiptsLoading = true;
      this._renderTabBody();
      try {
        const resp = await this._callResponseService('get_receipts', { limit: 1000 });
        this._allReceipts = resp;
        SHARED_CACHE.allReceipts = resp;
        if (!this._receipts) this._receipts = resp;
      } catch (err) {
        this._setStatus(`Kassabonnen laden mislukt: ${err?.message ?? 'onbekende fout'}`, true);
      } finally {
        this._receiptsLoading = false;
        this._renderTabBody();
      }
    }
    await this._ensureStatsDetails();
  }

  async _ensureStatsDetails() {
    if (this._statsDetailsLoading || !this._allReceipts?.receipts?.length) return;
    const periodReceipts = filterReceiptsByPeriod(this._allReceipts.receipts, this._statsPeriod);
    const missing = periodReceipts.filter(r => !this._receiptCache.has(r.id)).map(r => r.id);
    if (!missing.length) return;
    this._statsDetailsLoading = true;
    const startedPeriod = this._statsPeriod;
    if (this._tab === 'statistieken') this._renderTabBody();
    try {
      for (let i = 0; i < missing.length; i += 25) {
        if (this._statsPeriod !== startedPeriod || this._tab !== 'statistieken') break;
        const batch = missing.slice(i, i + 25);
        const results = await Promise.all(
          batch.map(id => this._callResponseService('get_receipt', { receipt_id: id }).then(res => [id, res]).catch(() => null))
        );
        for (const item of results) {
          if (item) this._receiptCache.set(item[0], item[1]);
        }
        if (this._tab === 'statistieken') this._renderTabBody();
      }
    } finally {
      this._statsDetailsLoading = false;
      if (this._tab === 'statistieken') {
        this._renderTabBody();
        const stillMissing = filterReceiptsByPeriod(this._allReceipts.receipts, this._statsPeriod)
          .some(r => !this._receiptCache.has(r.id));
        if (stillMissing && this._statsPeriod !== startedPeriod) this._ensureStatsDetails();
      }
    }
  }

  async _loadAllProducts() {
    if (this._allProductsLoading) return;
    this._allProductsLoading = true;
    this._renderTabBody();
    try {
      const resp = await this._callResponseService('get_previously_bought', { in_bonus: false });
      this._allProducts = resp?.products ?? [];
      SHARED_CACHE.allProducts = this._allProducts;
    } catch (err) {
      this._setStatus(`Eerder gekochte producten laden mislukt: ${err?.message ?? 'onbekende fout'}`, true);
    } finally {
      this._allProductsLoading = false;
      this._renderTabBody();
    }
  }

  async _openProduct(productId, receiptProduct = null) {
    if (!productId) return;
    this._productLoading = true;
    this._productModal = { kind: 'product', loading: true, productId, receiptProduct };
    this._renderModal();
    try {
      const resp = await this._callResponseService('get_product', { product_id: Number(productId) });
      this._productModal = { kind: 'product', loading: false, productId, receiptProduct, data: resp?.product ?? resp };
    } catch (err) {
      this._productModal = { kind: 'product', loading: false, productId, receiptProduct, error: err?.message ?? 'Kon product niet ophalen' };
    }
    this._productLoading = false;
    this._renderModal();
  }

  _openOffer(offerId, source = 'all') {
    const model = this._model();
    const acc = this._activeAccount(model);
    const list = source === 'box'
      ? (acc?.bonusBox?.attributes?.offers ?? [])
      : (model.household.bonusaanbiedingen?.attributes?.offers ?? []);
    const offer = list.find(o => String(o.id) === String(offerId));
    if (!offer) return;
    this._productModal = { kind: 'offer', offer };
    this._renderModal();
  }

  _knownProducts(model = this._model()) {
    const acc = this._activeAccount(model);
    return this._allProducts ?? acc?.eerderInBonus?.attributes?.products ?? [];
  }

  _allOffers(model = this._model()) {
    const acc = this._activeAccount(model);
    return [
      ...(acc?.bonusBox?.attributes?.offers ?? []),
      ...(model.household.bonusaanbiedingen?.attributes?.offers ?? [])
    ];
  }

  _openAdvice(productName) {
    const model = this._model();
    const items = model.household.advies?.attributes?.items ?? [];
    const item = items.find(it => it.product === productName);
    if (!item) return;
    const matchedProd = item.product_id ? null : findMatchingProduct(item.product, item.category, this._knownProducts(model));
    const resolvedId = item.product_id ?? matchedProd?.id;
    if (resolvedId) {
      this._openProduct(resolvedId, item.product);
      return;
    }
    const habit = (model.household.gewoonten?.attributes?.habits ?? []).find(h => h.product === item.product) ?? null;
    const offer = findMatchingOffer(item.product, this._allOffers(model));
    this._productModal = { kind: 'advice', item, habit, offer };
    this._renderModal();
  }

  _openHabit(productName) {
    const model = this._model();
    const habits = model.household.gewoonten?.attributes?.habits ?? [];
    const habit = habits.find(h => h.product === productName);
    if (!habit) return;
    const matchedProd = habit.product_id ? null : findMatchingProduct(habit.product, habit.category, this._knownProducts(model));
    const resolvedId = habit.product_id ?? matchedProd?.id;
    if (resolvedId) {
      this._openProduct(resolvedId, habit.product);
      return;
    }
    const offer = findMatchingOffer(habit.product, this._allOffers(model));
    this._productModal = { kind: 'habit', habit, offer };
    this._renderModal();
  }

  async _searchAh(query, previouslyBought = this._searchBoughtOnly) {
    const q = String(query ?? '').trim();
    this._searchQuery = q;
    this._searchBoughtOnly = Boolean(previouslyBought);
    if (!q) {
      this._searchResults = null;
      this._searchError = null;
      this._renderBonusResults();
      return;
    }
    this._searchLoading = true;
    this._searchError = null;
    this._renderBonusResults();
    try {
      this._searchResults = await this._callResponseService('search_products', {
        query: q,
        previously_bought: this._searchBoughtOnly,
        limit: 20
      });
    } catch (err) {
      this._searchError = err?.message ?? 'Zoeken bij Albert Heijn mislukt';
    } finally {
      this._searchLoading = false;
      this._renderBonusResults();
    }
  }

  async _openLinkProduct(productName, currentProductId = null, returnToMatches = false) {
    if (!productName) return;
    const modal = {
      kind: 'link',
      productName,
      currentProductId: currentProductId ? Number(currentProductId) : null,
      returnToMatches,
      query: productName,
      boughtOnly: false,
      loadingOptions: true,
      loadingSearch: true,
      matchInfo: null,
      searchResults: null,
      error: null
    };
    this._productModal = modal;
    this._renderModal();
    const [matchResp, searchResp] = await Promise.all([
      this._callResponseService('get_product_matches', { product: productName }).catch(() => null),
      this._callResponseService('search_products', { query: productName, previously_bought: false, limit: 15 }).catch(err => ({
        _error: err?.message ?? 'Zoeken mislukt'
      }))
    ]);
    if (this._productModal !== modal) return;
    modal.loadingOptions = false;
    modal.loadingSearch = false;
    modal.matchInfo = matchResp?.products?.[0] ?? null;
    if (searchResp?._error) modal.error = searchResp._error;
    else modal.searchResults = searchResp;
    this._renderModal();
  }

  async _searchInLinkModal(query, boughtOnly) {
    const modal = this._productModal;
    if (!modal || modal.kind !== 'link') return;
    const q = String(query ?? '').trim();
    modal.query = q;
    modal.boughtOnly = Boolean(boughtOnly);
    if (!q) return;
    modal.loadingSearch = true;
    modal.error = null;
    this._renderModal();
    try {
      const resp = await this._callResponseService('search_products', {
        query: q,
        previously_bought: modal.boughtOnly,
        limit: 15
      });
      if (this._productModal !== modal) return;
      modal.searchResults = resp;
    } catch (err) {
      if (this._productModal !== modal) return;
      modal.error = err?.message ?? 'Zoeken bij Albert Heijn mislukt';
    } finally {
      if (this._productModal === modal) {
        modal.loadingSearch = false;
        this._renderModal();
      }
    }
  }

  async _openMatchesModal() {
    const modal = { kind: 'matches', loading: true, items: [], error: null };
    this._productModal = modal;
    this._renderModal();
    try {
      const resp = await this._callResponseService('get_product_matches', { limit: 30 });
      if (this._productModal !== modal) return;
      modal.items = resp?.products ?? [];
    } catch (err) {
      if (this._productModal !== modal) return;
      modal.error = err?.message ?? 'Productopties ophalen mislukt';
    } finally {
      if (this._productModal === modal) {
        modal.loading = false;
        this._renderModal();
      }
    }
  }

  async _waitForStateChange(beforeSig, timeoutMs = 1500) {
    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      if (this._stateSig(this._hass) !== beforeSig) return true;
      await new Promise(resolve => setTimeout(resolve, 100));
    }
    return false;
  }

  async _saveProductLink(productName, productId = null, returnToMatches = false) {
    if (!productName || !this._hass) return;
    const modal = this._productModal;
    const beforeSig = this._stateSig(this._hass);
    if (modal) {
      modal.savingId = productId != null && productId !== '' ? String(productId) : '__reset__';
      modal.error = null;
      this._renderModal();
    }
    try {
      const payload = { product: productName };
      if (productId != null && productId !== '') payload.product_id = Number(productId);
      await this._hass.callService('albert_heijn', 'set_product', payload);
      this._receiptCache.clear();
      // Wacht kort tot HA de bijgewerkte sensoren via WebSocket naar de frontend heeft gestuurd
      await this._waitForStateChange(beforeSig, 1500);
      this._setStatus(
        payload.product_id
          ? `"${productName}" gekoppeld aan product #${payload.product_id}.`
          : `Koppeling voor "${productName}" teruggezet naar automatisch.`
      );
      if (this._tab === 'kassabonnen' && this._selectedReceiptId) {
        await this._loadReceiptDetail(this._selectedReceiptId);
      }
      if (returnToMatches) {
        await this._openMatchesModal();
      } else {
        this._productModal = null;
        this._renderModal();
      }
      this._renderAll(true);
      setTimeout(() => this._poll(), 350);
    } catch (err) {
      const msg = err?.message ?? 'onbekende fout';
      if (modal && this._productModal === modal) {
        modal.savingId = null;
        modal.error = `Product koppelen mislukt: ${msg}`;
        this._renderModal();
      }
      this._setStatus(`Product koppelen mislukt: ${msg}`, true);
    }
  }

  async _saveCategory(product, category) {
    if (!product || !this._hass) return;
    try {
      await this._hass.callService('albert_heijn', 'set_category', {
        product,
        category: category ?? ''
      });
      this._editingCategoryFor = null;
      this._setStatus(`Categorie voor "${product}" bijgewerkt${category ? ` naar ${category}` : ' naar automatisch'}.`);
      if (this._selectedReceiptId) await this._loadReceiptDetail(this._selectedReceiptId);
    } catch (err) {
      this._setStatus(`Categorie opslaan mislukt: ${err?.message ?? 'onbekende fout'}`, true);
    }
  }

  async _addToShoppingList(itemName) {
    if (!itemName || !this._hass) return;
    const key = itemName.trim().toLowerCase();
    if (this._addingItems.has(key)) return;
    if (this._isOnTodoList(itemName)) {
      this._setStatus(`"${itemName}" staat al op de boodschappenlijst.`);
      return;
    }
    this._addingItems.add(key);
    try {
      await this._hass.callService('todo', 'add_item', {
        entity_id: 'todo.boodschappen',
        item: itemName
      });
      if (!this._isOnTodoList(itemName)) {
        SHARED_CACHE.todoItems = [...SHARED_CACHE.todoItems, { summary: itemName }];
        this._todoItems = SHARED_CACHE.todoItems;
      }
      this._setStatus(`"${itemName}" toegevoegd aan Boodschappen.`);
      this._renderTodoButtons();
      this._syncTodoItems(true);
    } catch (err) {
      this._setStatus(`Toevoegen aan lijst mislukt: ${err?.message ?? 'onbekende fout'}`, true);
    } finally {
      this._addingItems.delete(key);
    }
  }

  async _onClick(e) {
    if (e.target.closest('a, input, select')) return;
    const btn = e.target.closest('button');
    if (!btn) {
      const card = e.target.closest('[data-click-kind]');
      if (card) {
        const kind = card.dataset.clickKind;
        if (kind === 'product') this._openProduct(card.dataset.productId, card.dataset.receiptProduct || null);
        else if (kind === 'offer') this._openOffer(card.dataset.offerId, card.dataset.offerSource);
        else if (kind === 'advice') this._openAdvice(card.dataset.item);
        else if (kind === 'habit') this._openHabit(card.dataset.item);
        return;
      }
      if (e.target.classList.contains('modal-back')) {
        this._productModal = null;
        this._renderModal();
      }
      return;
    }
    const act = btn.dataset.action;
    if (!act) return;

    if (act === 'tab') {
      const nextTab = btn.dataset.tab;
      if (this._hideInternalTabs && SUBVIEW_PATHS[nextTab]) {
        window.history.pushState(null, '', SUBVIEW_PATHS[nextTab]);
        window.dispatchEvent(new CustomEvent('location-changed', { detail: { replace: false } }));
        return;
      }
      this._tab = nextTab;
      this._renderAll(true);
      if (this._tab === 'kassabonnen' && !this._receipts) this._loadReceipts();
      if (this._tab === 'statistieken') this._ensureStatsReceiptsLoaded();
      return;
    }
    if (act === 'stats-period') {
      this._statsPeriod = btn.dataset.period;
      this._renderTabBody();
      this._ensureStatsDetails();
      return;
    }
    if (act === 'jump-receipt') {
      if (this._hideInternalTabs) {
        SHARED_CACHE.jumpReceiptId = btn.dataset.id;
        window.history.pushState(null, '', SUBVIEW_PATHS.kassabonnen);
        window.dispatchEvent(new CustomEvent('location-changed', { detail: { replace: false } }));
        return;
      }
      this._tab = 'kassabonnen';
      this._selectedReceiptId = btn.dataset.id;
      this._renderAll(true);
      if (!this._receipts) this._loadReceipts();
      this._loadReceiptDetail(btn.dataset.id);
      return;
    }
    if (act === 'switch-account') {
      this._accountSlug = btn.dataset.slug;
      SHARED_CACHE.accountSlug = this._accountSlug;
      this._renderAll(true);
      return;
    }
    if (act === 'refresh') {
      this._refreshAll();
      return;
    }
    if (act === 'cat-period') {
      this._catPeriod = btn.dataset.period;
      this._renderTabBody();
      return;
    }
    if (act === 'bonus-sub') {
      this._bonusSub = btn.dataset.sub;
      this._renderTabBody();
      return;
    }
    if (act === 'offer-seg') {
      this._offerSeg = btn.dataset.seg ?? 'AH';
      this._offerLimit = OFFERS_PAGE_SIZE;
      this._renderTabBody();
      return;
    }
    if (act === 'more-offers') {
      this._offerLimit += OFFERS_PAGE_SIZE;
      this._renderResultsOnly();
      return;
    }
    if (act === 'more-products') {
      this._prodLimit += OFFERS_PAGE_SIZE;
      this._renderResultsOnly();
      return;
    }
    if (act === 'load-all-products') {
      this._loadAllProducts();
      return;
    }
    if (act === 'toggle-prod-bonus') {
      this._prodBonusOnly = !this._prodBonusOnly;
      this._prodLimit = OFFERS_PAGE_SIZE;
      this._renderTabBody();
      return;
    }
    if (act === 'toggle-habit-bonus') {
      this._habitBonusOnly = !this._habitBonusOnly;
      this._renderTabBody();
      return;
    }
    if (act === 'toggle-habit-regular') {
      this._habitRegularOnly = !this._habitRegularOnly;
      this._renderTabBody();
      return;
    }
    if (act === 'add-todo') {
      this._addToShoppingList(btn.dataset.item);
      return;
    }
    if (act === 'open-product') {
      this._openProduct(btn.dataset.productId, btn.dataset.receiptProduct || null);
      return;
    }
    if (act === 'link-product') {
      this._openLinkProduct(
        btn.dataset.product,
        btn.dataset.productId || null,
        btn.dataset.fromMatches === '1'
      );
      return;
    }
    if (act === 'open-matches') {
      this._openMatchesModal();
      return;
    }
    if (act === 'pick-product') {
      this._saveProductLink(btn.dataset.product, btn.dataset.productId, btn.dataset.fromMatches === '1');
      return;
    }
    if (act === 'reset-product') {
      this._saveProductLink(btn.dataset.product, null, btn.dataset.fromMatches === '1');
      return;
    }
    if (act === 'link-search') {
      const q = this._modalRoot?.querySelector('[data-modal-input="link-query"]')?.value ?? this._productModal?.query ?? '';
      this._searchInLinkModal(q, this._productModal?.boughtOnly);
      return;
    }
    if (act === 'toggle-link-bought') {
      if (this._productModal?.kind === 'link') {
        const q = this._modalRoot?.querySelector('[data-modal-input="link-query"]')?.value ?? this._productModal.query;
        this._searchInLinkModal(q, !this._productModal.boughtOnly);
      }
      return;
    }
    if (act === 'ah-search') {
      const q = this.shadowRoot?.querySelector('[data-filter="ah-search-query"]')?.value ?? this._searchQuery;
      this._searchAh(q, this._searchBoughtOnly);
      return;
    }
    if (act === 'toggle-search-bought') {
      this._searchBoughtOnly = !this._searchBoughtOnly;
      if (this._searchQuery) this._searchAh(this._searchQuery, this._searchBoughtOnly);
      else this._renderTabBody();
      return;
    }
    if (act === 'open-offer') {
      this._openOffer(btn.dataset.offerId, btn.dataset.offerSource);
      return;
    }
    if (act === 'close-modal') {
      this._productModal = null;
      this._renderModal();
      return;
    }
    if (act === 'select-receipt') {
      this._loadReceiptDetail(btn.dataset.id);
      return;
    }
    if (act === 'reload-receipts') {
      this._loadReceipts();
      return;
    }
    if (act === 'clear-receipt-dates') {
      this._receiptSince = '';
      this._receiptUntil = '';
      this._loadReceipts();
      return;
    }
    if (act === 'edit-cat') {
      const prod = btn.dataset.product;
      this._editingCategoryFor = this._editingCategoryFor === prod ? null : prod;
      this._customCategoryText = btn.dataset.current ?? '';
      this._renderReceiptDetailArea();
      return;
    }
    if (act === 'save-cat') {
      const prod = btn.dataset.product;
      const sel = this.shadowRoot.querySelector('.cat-select')?.value;
      const custom = this.shadowRoot.querySelector('.cat-custom')?.value?.trim();
      const chosen = sel === '__custom__' ? custom : sel;
      this._saveCategory(prod, chosen ?? '');
      return;
    }
    if (act === 'reset-cat') {
      this._saveCategory(btn.dataset.product, '');
      return;
    }
    if (act === 'dismiss-status') {
      this._setStatus(null);
    }
  }

  _onInput(e) {
    const el = e.target;
    if (el.dataset.filter === 'offer-query') {
      this._offerQuery = el.value;
      this._offerLimit = OFFERS_PAGE_SIZE;
      this._renderResultsOnly();
    } else if (el.dataset.filter === 'prod-query') {
      this._prodQuery = el.value;
      this._prodLimit = OFFERS_PAGE_SIZE;
      this._renderResultsOnly();
    } else if (el.dataset.filter === 'habit-query') {
      this._habitQuery = el.value;
      this._renderResultsOnly();
    } else if (el.dataset.filter === 'receipt-search') {
      this._receiptSearch = el.value;
      this._renderReceiptListOnly();
    } else if (el.dataset.filter === 'ah-search-query') {
      this._searchQuery = el.value;
    } else if (el.dataset.modalInput === 'link-query' && this._productModal?.kind === 'link') {
      this._productModal.query = el.value;
    } else if (el.classList.contains('cat-custom')) {
      this._customCategoryText = el.value;
    }
  }

  _onChange(e) {
    const el = e.target;
    if (el.dataset.filter === 'offer-cat') {
      this._offerCat = el.value;
      this._offerLimit = OFFERS_PAGE_SIZE;
      this._renderResultsOnly();
    } else if (el.dataset.filter === 'offer-seg') {
      this._offerSeg = el.value;
      this._offerLimit = OFFERS_PAGE_SIZE;
      this._renderResultsOnly();
    } else if (el.dataset.filter === 'prod-cat') {
      this._prodCat = el.value;
      this._prodLimit = OFFERS_PAGE_SIZE;
      this._renderResultsOnly();
    } else if (el.dataset.filter === 'habit-sort') {
      this._habitSort = el.value;
      this._renderResultsOnly();
    } else if (el.dataset.filter === 'receipt-since') {
      this._receiptSince = el.value;
      this._loadReceipts();
    } else if (el.dataset.filter === 'receipt-until') {
      this._receiptUntil = el.value;
      this._loadReceipts();
    } else if (el.classList.contains('cat-select')) {
      const customEl = this.shadowRoot.querySelector('.cat-custom');
      if (customEl) customEl.style.display = el.value === '__custom__' ? '' : 'none';
    }
  }

  _renderAll(force = false) {
    this._lastSig = this._stateSig(this._hass);
    const model = this._model();
    this._renderTop(model);
    this._renderTabs(model);
    this._renderStatus();
    if (force || !this._hasActiveInput()) {
      this._renderTabBody(model);
    } else {
      this._renderResultsOnly(model);
    }
    this._renderFooter(model);
    this._renderModal();
  }

  _hasActiveInput() {
    const active = this.shadowRoot?.activeElement;
    return active && (active.tagName === 'INPUT' || active.tagName === 'SELECT');
  }

  _renderTop(model) {
    const acc = this._activeAccount(model);
    const bw = model.household.bonusweek;
    const bwStart = bw?.attributes?.start ? formatDate(bw.attributes.start) : null;
    const bwEnd = bw?.attributes?.end ? formatDate(bw.attributes.end) : null;
    const store = acc?.winkel;
    const storeOpen = acc?.winkelOpen?.state === 'on';
    const opens = store?.attributes?.opens_today;
    const closes = store?.attributes?.closes_today;
    const unread = Number(acc?.berichten?.state ?? 0) || 0;
    const todoCount = Number(model.todo?.state ?? 0) || 0;

    const accountPills = model.accounts.length > 1
      ? model.accounts.map(a => {
          const name = a.account?.state || a.slug;
          const active = a.slug === acc?.slug;
          return `<button type="button" class="chip-btn ${active ? 'on' : ''}" data-action="switch-account" data-slug="${esc(a.slug)}">${esc(name)}</button>`;
        }).join('')
      : '';

    this._topEl.innerHTML = `
      <div class="pills">
        <span class="pill ah"><ha-icon icon="mdi:calendar-week"></ha-icon>Bonusweek ${esc(bw?.state ?? '–')}${bwStart && bwEnd ? ` · ${esc(bwStart)} – ${esc(bwEnd)}` : ''}</span>
        ${store ? `<span class="pill ${storeOpen ? 'open' : 'closed'}"><ha-icon icon="mdi:store-clock"></ha-icon>${storeOpen ? `Winkel open${closes ? ` tot ${esc(closes)}` : ''}` : `Winkel dicht${opens ? ` · opent ${esc(opens)}` : ''}`}</span>` : ''}
        ${acc?.premium?.state === 'on' ? '<span class="pill premium"><ha-icon icon="mdi:crown"></ha-icon>AH Premium</span>' : ''}
        ${unread > 0 ? `<button type="button" class="pill warn" data-action="tab" data-tab="kaart"><ha-icon icon="mdi:email-alert-outline"></ha-icon>${unread} ongelezen ${unread === 1 ? 'bericht' : 'berichten'}</button>` : ''}
        ${todoCount > 0 ? `<span class="pill"><ha-icon icon="mdi:cart-outline"></ha-icon>${todoCount} op boodschappenlijst</span>` : ''}
        ${accountPills}
      </div>
      <button type="button" class="refresh-btn" data-action="refresh" ${this._refreshing ? 'disabled' : ''}>
        <ha-icon icon="mdi:refresh"></ha-icon>${this._refreshing ? 'Bezig…' : 'Vernieuwen'}
      </button>`;
  }

  _renderTabs(model) {
    if (this._hideInternalTabs) {
      this._tabsEl.style.display = 'none';
      this._tabsEl.innerHTML = '';
      return;
    }
    this._tabsEl.style.display = '';
    const h = model.household;
    const acc = this._activeAccount(model);
    const tabs = [
      { id: 'overzicht', label: 'Overzicht', icon: 'mdi:view-dashboard-outline' },
      { id: 'bonus', label: 'Bonus & Advies', icon: 'mdi:sale', count: h.bonusaanbiedingen?.state },
      { id: 'kassabonnen', label: 'Kassabonnen', icon: 'mdi:receipt-text-outline', count: h.kassabonnen?.state },
      { id: 'gewoonten', label: 'Koopgewoonten', icon: 'mdi:repeat', count: h.gewoonten?.state },
      { id: 'kaart', label: 'Kaart, Zegels & Winkel', icon: 'mdi:card-account-details-outline', count: acc?.koopzegels?.state },
      { id: 'statistieken', label: 'Statistieken', icon: 'mdi:chart-box-outline' }
    ];
    this._tabsEl.innerHTML = tabs.map(t => `
      <button type="button" class="tab-btn ${this._tab === t.id ? 'active' : ''}" data-action="tab" data-tab="${t.id}">
        <ha-icon icon="${t.icon}"></ha-icon>
        <span>${t.label}</span>
        ${t.count != null && !['unknown', 'unavailable'].includes(String(t.count)) ? `<span class="tab-count">${esc(t.count)}</span>` : ''}
      </button>`).join('');
  }

  _renderStatus() {
    if (!this._statusMsg) {
      this._statusEl.innerHTML = '';
      return;
    }
    this._statusEl.innerHTML = `<div class="notice ${this._statusMsg.isError ? 'err' : ''}" style="display:flex;justify-content:space-between;align-items:center;gap:10px">
      <span>${esc(this._statusMsg.text)}</span>
      <button type="button" data-action="dismiss-status" aria-label="Sluiten" style="font-weight:700">✕</button>
    </div>`;
  }

  _renderFooter(model) {
    const u = model.update;
    const ver = u?.attributes?.installed_version;
    const latest = u?.attributes?.latest_version;
    const hasUpdate = u?.state === 'on';
    const acc = this._activeAccount(model);
    const updated = model.household.uitgavenMaand?.last_updated || acc?.account?.last_updated;
    this._footerEl.innerHTML = `<div class="footer-note">
      <span>${updated ? `Laatst bijgewerkt: ${formatDateTime(updated)}` : ''}</span>
      <span>${ver ? `Albert Heijn integratie ${esc(ver)}${hasUpdate && latest ? ` · update ${esc(latest)} beschikbaar` : ''}` : ''}</span>
    </div>`;
  }

  _renderTabBody(model = this._model()) {
    if (this._tab === 'overzicht') this._renderOverzicht(model);
    else if (this._tab === 'bonus') this._renderBonusTab(model);
    else if (this._tab === 'kassabonnen') this._renderKassabonnenTab(model);
    else if (this._tab === 'statistieken') this._renderStatistiekenTab(model);
    else if (this._tab === 'gewoonten') this._renderGewoontenTab(model);
    else if (this._tab === 'kaart') this._renderKaartTab(model);
  }

  _renderResultsOnly(model = this._model()) {
    if (this._tab === 'bonus') this._renderBonusResults(model);
    else if (this._tab === 'gewoonten') this._renderHabitResults(model);
    else if (this._tab === 'kassabonnen') this._renderReceiptListOnly(model);
  }

  // ---- TAB 1: OVERZICHT ----

  _renderOverzicht(model) {
    const h = model.household;
    const acc = this._activeAccount(model);
    const uw = h.uitgavenWeek;
    const um = h.uitgavenMaand;
    const bm = h.bespaardMaand;
    const bj = h.bespaardJaar;
    const bt = h.bespaardTotaal;

    const months = monthRows(um?.attributes?.months, bj?.attributes?.saved_per_month);
    const maxMonth = Math.max(1, ...months.map(m => Math.max(m.spent, m.saved)));

    const catAttrs = h.categorie?.attributes ?? {};
    const cats = formatCategories(this._catPeriod === '90d' ? catAttrs.last_90_days : catAttrs.this_month);
    const adviceItems = (h.advies?.attributes?.items ?? []).slice(0, 6);
    const lastBon = h.laatsteBon;
    const lastBonAttrs = lastBon?.attributes ?? {};
    const stamps = acc?.koopzegels;
    const stampsAttrs = stamps?.attributes ?? {};
    const target = Number(stampsAttrs.booklet_target) || 490;
    const bookletNow = Number(stampsAttrs.booklet_stamps ?? stamps?.state ?? 0) || 0;
    const stampPct = Math.min(100, Math.round((bookletNow / target) * 100));

    this._bodyEl.innerHTML = `<div class="wrap">
      <div class="grid-4">
        <div class="card" style="--c:${BLUE}">
          <div class="card-head"><span class="card-title"><ha-icon icon="mdi:cart-outline"></ha-icon>Uitgegeven week</span></div>
          <div class="big">${formatEuro(uw?.state)}</div>
          <div class="kv">
            <div><span>Vorige week</span><b>${formatEuro(uw?.attributes?.last_week)}</b></div>
            <div><span>Gemiddeld / week</span><b>${formatEuro(uw?.attributes?.average_week)}</b></div>
          </div>
        </div>
        <div class="card" style="--c:${ACCENT}">
          <div class="card-head"><span class="card-title"><ha-icon icon="mdi:calendar-month"></ha-icon>Uitgegeven maand</span></div>
          <div class="big">${formatEuro(um?.state)}</div>
          <div class="kv">
            <div><span>Vorige maand</span><b>${formatEuro(um?.attributes?.last_month)}</b></div>
            <div><span>Bonnen · gem. bon</span><b>${esc(um?.attributes?.receipts ?? '–')} · ${formatEuro(um?.attributes?.average_receipt)}</b></div>
          </div>
        </div>
        <div class="card" style="--c:${GREEN}">
          <div class="card-head"><span class="card-title"><ha-icon icon="mdi:piggy-bank-outline"></ha-icon>Bespaard maand</span></div>
          <div class="big">${formatEuro(bm?.state)}</div>
          <div class="kv">
            <div><span>Vorige maand</span><b>${formatEuro(bm?.attributes?.last_month)}</b></div>
            <div><span>Persoonlijk (maand)</span><b>${formatEuro(bm?.attributes?.personal_this_month)}</b></div>
          </div>
        </div>
        <div class="card" style="--c:${AMBER}">
          <div class="card-head"><span class="card-title"><ha-icon icon="mdi:trophy-outline"></ha-icon>Bespaard jaar / totaal</span></div>
          <div class="big">${formatEuro(bj?.state)}</div>
          <div class="kv">
            <div><span>Totaal (sinds ${formatDate(bt?.attributes?.since)})</span><b>${formatEuro(bt?.state)}</b></div>
            <div><span>Persoonlijk totaal</span><b>${formatEuro(bt?.attributes?.personal)}</b></div>
          </div>
        </div>
      </div>

      <div class="grid-2">
        <div class="card" style="--c:${BLUE}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:chart-bar"></ha-icon>Uitgaven en besparing per maand</span>
            <div class="legend">
              <span><i style="background:${BLUE}"></i>Uitgegeven</span>
              <span><i style="background:${GREEN}"></i>Bespaard</span>
            </div>
          </div>
          ${months.length ? `<div class="chart">${months.map(m => `
            <div class="bar-col" title="${esc(m.month)}: uitgegeven ${formatEuro(m.spent)}, bespaard ${formatEuro(m.saved)}">
              <div class="bar-val">${m.spent ? `€${Math.round(m.spent)}` : ''}</div>
              <div class="bar-pair">
                <div class="bar spent" style="height:${Math.round((m.spent / maxMonth) * 100)}%"></div>
                <div class="bar saved" style="height:${Math.round((m.saved / maxMonth) * 100)}%"></div>
              </div>
              <div class="bar-lbl">${esc(m.label)}</div>
            </div>`).join('')}</div>` : '<div class="muted">Nog geen maandgegevens.</div>'}
        </div>

        <div class="card" style="--c:${PURPLE}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:shape-outline"></ha-icon>Uitgaven per categorie</span>
            <div class="pills">
              <button type="button" class="chip-btn ${this._catPeriod === 'this_month' ? 'on' : ''}" data-action="cat-period" data-period="this_month">Deze maand</button>
              <button type="button" class="chip-btn ${this._catPeriod === '90d' ? 'on' : ''}" data-action="cat-period" data-period="90d">90 dagen</button>
            </div>
          </div>
          <div class="muted">Grootste categorie deze maand: <b>${esc(h.categorie?.state ?? '–')}</b></div>
          <div class="prog-list">
            ${cats.slice(0, 8).map(c => `
              <div class="prog-item">
                <div class="prog-top"><span>${esc(c.name)}</span><b>${formatEuro(c.amount)} (${Math.round(c.share)}%)</b></div>
                <div class="prog-track"><div class="prog-fill" style="width:${Math.max(3, Math.round(c.share))}%;--c:${PURPLE}"></div></div>
              </div>`).join('') || '<div class="muted">Geen categorieën beschikbaar.</div>'}
          </div>
        </div>
      </div>

      <div class="grid-2">
        <div class="card" style="--c:${AMBER}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:cart-heart"></ha-icon>Boodschappenadvies (${esc(h.advies?.state ?? 0)})</span>
            <button type="button" class="mini-btn" data-action="tab" data-tab="bonus">Alles bekijken</button>
          </div>
          ${adviceItems.length ? `<div class="kv">${adviceItems.map(item => `
            <div>
              <span>${esc(item.product)}${item.bonus ? ` <span class="badge bonus">${esc(item.bonus)}</span>` : ''}</span>
              <span style="display:flex;align-items:center;gap:6px">
                <span class="muted">${esc(REASON_LABELS[item.reason] ?? item.reason)}</span>
                <button type="button" class="mini-btn" data-action="add-todo" data-item="${esc(item.product)}">
                  <ha-icon icon="${this._isOnTodoList(item.product) ? 'mdi:check' : 'mdi:plus'}"></ha-icon>${this._isOnTodoList(item.product) ? 'Op lijst' : 'Lijst'}
                </button>
              </span>
            </div>`).join('')}</div>` : '<div class="muted">Geen geadviseerde producten op dit moment.</div>'}
        </div>

        <div class="card" style="--c:${GREEN}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:receipt-text"></ha-icon>Laatste kassabon & vaste winkel</span>
            <button type="button" class="mini-btn" data-action="tab" data-tab="kassabonnen">Alle bonnen</button>
          </div>
          <div class="big">${formatEuro(lastBon?.state)}</div>
          <div class="kv">
            <div><span>Datum & winkel</span><b>${formatDateTime(lastBonAttrs.date)} · ${esc(lastBonAttrs.store ?? '–')}</b></div>
            <div><span>Korting (waarvan persoonlijk)</span><b>${formatEuro(lastBonAttrs.discount)} (${formatEuro(lastBonAttrs.personal_discount)})</b></div>
            <div><span>Producten op bon</span><b>${esc(lastBonAttrs.products ?? '–')}</b></div>
            <div><span>Vaste winkel (90 dagen)</span><b>${esc(h.vasteWinkel?.state ?? '–')} (${esc(h.vasteWinkel?.attributes?.visits_90_days ?? 0)}×)</b></div>
            ${stamps ? `<div><span>Koopzegels</span><b>${bookletNow} / ${target} (${stampPct}%) · uitkering ${formatEuro(stampsAttrs.payout)}</b></div>` : ''}
          </div>
        </div>
      </div>
    </div>`;
  }

  // ---- TAB 2: BONUS & ADVIES ----

  _renderBonusTab(model) {
    const h = model.household;
    const acc = this._activeAccount(model);
    const adviesCount = h.advies?.state ?? 0;
    const eerderCount = acc?.eerderInBonus?.state ?? 0;
    const boxOffers = acc?.bonusBox?.attributes?.offers ?? [];
    const boxActive = acc?.bonusBox?.state ?? 0;
    const boxMax = acc?.bonusBox?.attributes?.max_activations ?? 10;
    const allOffers = h.bonusaanbiedingen?.attributes?.offers ?? [];

    const subs = [
      { id: 'advies', label: `Boodschappenadvies (${adviesCount})` },
      { id: 'eerder', label: `Eerder gekocht (${eerderCount} in bonus)` },
      { id: 'box', label: `Bonus Box (${boxActive}/${boxMax})` },
      { id: 'alles', label: `Alle bonusaanbiedingen (${allOffers.length})` },
      { id: 'zoek', label: 'AH Zoeken' }
    ];

    const cats = [...new Set(allOffers.map(o => o.category || 'Overig'))].sort((a, b) => a.localeCompare(b, 'nl'));
    const segCounts = new Map();
    for (const o of allOffers) {
      const seg = normalizeSegment(o.segment);
      segCounts.set(seg, (segCounts.get(seg) ?? 0) + 1);
    }
    const segs = [...segCounts.keys()].sort((a, b) => {
      const ia = SEGMENT_ORDER.indexOf(a);
      const ib = SEGMENT_ORDER.indexOf(b);
      if (ia !== -1 || ib !== -1) return (ia === -1 ? 999 : ia) - (ib === -1 ? 999 : ib);
      return formatSegmentLabel(a).localeCompare(formatSegmentLabel(b), 'nl');
    });
    const activeSeg = this._offerSeg === 'all' || !segs.length || segs.includes(this._offerSeg) ? this._offerSeg : 'all';
    const prodCats = [...new Set((this._allProducts ?? acc?.eerderInBonus?.attributes?.products ?? []).map(p => (p.category || 'Overig').split('/')[0].trim()))].sort((a, b) => a.localeCompare(b, 'nl'));

    let toolbar = '';
    if (this._bonusSub === 'alles') {
      toolbar = `<div class="subbar">
        <input class="input" type="search" placeholder="Zoek aanbieding, merk of label…" value="${esc(this._offerQuery)}" data-filter="offer-query"/>
        <select class="select" data-filter="offer-cat">
          <option value="all">Alle categorieën</option>
          ${cats.map(c => `<option value="${esc(c)}" ${this._offerCat === c ? 'selected' : ''}>${esc(c)}</option>`).join('')}
        </select>
        <div class="seg-pills">
          <button type="button" class="chip-btn seg-btn ${activeSeg === 'all' ? 'on' : ''}" data-action="offer-seg" data-seg="all">
            Alle segmenten <span class="seg-count">${allOffers.length}</span>
          </button>
          ${segs.map(s => `<button type="button" class="chip-btn seg-btn ${activeSeg === s ? 'on' : ''}" data-action="offer-seg" data-seg="${esc(s)}">
            ${esc(formatSegmentLabel(s))} <span class="seg-count">${segCounts.get(s)}</span>
          </button>`).join('')}
        </div>
      </div>`;
    } else if (this._bonusSub === 'eerder') {
      toolbar = `<div class="subbar">
        <input class="input" type="search" placeholder="Zoek eerder gekocht product…" value="${esc(this._prodQuery)}" data-filter="prod-query"/>
        <select class="select" data-filter="prod-cat">
          <option value="all">Alle categorieën</option>
          ${prodCats.map(c => `<option value="${esc(c)}" ${this._prodCat === c ? 'selected' : ''}>${esc(c)}</option>`).join('')}
        </select>
        <button type="button" class="chip-btn ${this._prodBonusOnly ? 'on' : ''}" data-action="toggle-prod-bonus">Alleen in bonus</button>
        ${!this._allProducts ? `<button type="button" class="refresh-btn" data-action="load-all-products" ${this._allProductsLoading ? 'disabled' : ''}>
          ${this._allProductsLoading ? 'Laden…' : `Alle ${esc(acc?.eerderInBonus?.attributes?.bought_before ?? '')} producten laden`}
        </button>` : `<span class="pill open">${this._allProducts.length} producten geladen</span>`}
      </div>`;
    } else if (this._bonusSub === 'zoek') {
      toolbar = `<div class="subbar">
        <input class="input" type="search" placeholder="Zoek bij Albert Heijn (bijv. meester spekreepjes)…" value="${esc(this._searchQuery)}" data-filter="ah-search-query"/>
        <button type="button" class="chip-btn ${this._searchBoughtOnly ? 'on' : ''}" data-action="toggle-search-bought">Alleen eerder gekocht</button>
        <button type="button" class="refresh-btn" data-action="ah-search" ${this._searchLoading ? 'disabled' : ''}>
          <ha-icon icon="mdi:magnify"></ha-icon>${this._searchLoading ? 'Zoeken…' : 'Zoeken'}
        </button>
      </div>`;
    }

    this._bodyEl.innerHTML = `<div class="wrap">
      <div class="pills">${subs.map(s => `<button type="button" class="chip-btn ${this._bonusSub === s.id ? 'on' : ''}" data-action="bonus-sub" data-sub="${s.id}">${esc(s.label)}</button>`).join('')}</div>
      ${toolbar}
      <div class="results"></div>
    </div>`;

    this._renderBonusResults(model);
  }

  _renderBonusResults(model = this._model()) {
    const host = this._bodyEl.querySelector('.results');
    if (!host) return;
    const h = model.household;
    const acc = this._activeAccount(model);

    if (this._bonusSub === 'advies') {
      const items = h.advies?.attributes?.items ?? [];
      if (!items.length) { host.innerHTML = '<div class="empty">Geen boodschappenadvies beschikbaar.</div>'; return; }
      const knownProducts = this._knownProducts(model);
      const allOffers = this._allOffers(model);
      const habits = h.gewoonten?.attributes?.habits ?? [];
      host.innerHTML = `<div class="item-grid">${items.map(it => {
        const matchedProd = it.product_id ? null : findMatchingProduct(it.product, it.category, knownProducts);
        const matchedOffer = it.image ? null : findMatchingOffer(it.product, allOffers);
        const habit = habits.find(hb => hb.product === it.product);
        const resolvedId = it.product_id ?? matchedProd?.id ?? null;
        const img = safeUrl(it.image || matchedProd?.image || matchedOffer?.image || habit?.image);
        return `<div class="item-card clickable ${it.bonus || habit?.in_bonus ? 'bonus' : ''}" data-click-kind="advice" data-item="${esc(it.product)}">
          ${img ? `<img class="thumb" src="${esc(img)}" alt="" loading="lazy"/>` : '<div class="thumb-empty"><ha-icon icon="mdi:cart-heart"></ha-icon></div>'}
          <div class="item-body">
            <div class="item-title">${esc(it.product)}</div>
            <div class="item-sub">${esc(it.category)} · ${esc(REASON_LABELS[it.reason] ?? it.reason)}</div>
            <div class="badges">
              ${it.due ? `<span class="badge">Nodig rond ${formatDate(it.due)}</span>` : ''}
              ${it.quantity > 1 ? `<span class="badge blue">${esc(it.quantity)}×</span>` : ''}
              ${habit?.usual_price != null ? `<span class="badge">${formatEuro(habit.usual_price)}</span>` : ''}
              ${it.bonus ? `<span class="badge bonus">${esc(it.bonus)}</span>` : ''}
            </div>
            ${it.bonus_title ? `<div class="item-sub">${esc(it.bonus_title)}</div>` : ''}
            <div class="item-actions">
              <button type="button" class="mini-btn" data-action="add-todo" data-item="${esc(it.product)}">
                <ha-icon icon="${this._isOnTodoList(it.product) ? 'mdi:check' : 'mdi:cart-plus'}"></ha-icon>${this._isOnTodoList(it.product) ? 'Op lijst' : '+ Boodschappenlijst'}
              </button>
              ${resolvedId ? `<button type="button" class="mini-btn" data-action="open-product" data-product-id="${esc(resolvedId)}" data-receipt-product="${esc(it.product)}"><ha-icon icon="mdi:information-outline"></ha-icon>Productinfo</button>` : ''}
              <button type="button" class="mini-btn" data-action="link-product" data-product="${esc(it.product)}" data-product-id="${esc(resolvedId ?? '')}">
                <ha-icon icon="mdi:link-variant"></ha-icon>${resolvedId ? 'Koppeling' : 'Koppelen'}
              </button>
            </div>
          </div>
        </div>`;
      }).join('')}</div>`;
      return;
    }

    if (this._bonusSub === 'eerder') {
      const source = this._allProducts ?? acc?.eerderInBonus?.attributes?.products ?? [];
      const list = filterProducts(source, { query: this._prodQuery, category: this._prodCat, onlyBonus: this._prodBonusOnly });
      if (!list.length) { host.innerHTML = '<div class="empty">Geen producten gevonden voor dit filter.</div>'; return; }
      const shown = list.slice(0, this._prodLimit);
      host.innerHTML = `<div class="wrap">
        <div class="muted">${list.length} ${list.length === 1 ? 'product' : 'producten'}${!this._allProducts ? ' (uit de bonuslijst van de sensor; klik op de knop hierboven voor alle eerder gekochte producten)' : ''}</div>
        <div class="item-grid">${shown.map(p => this._renderProductCard(p)).join('')}</div>
        ${list.length > shown.length ? `<button type="button" class="more-btn" data-action="more-products">Toon meer (${list.length - shown.length} over)</button>` : ''}
      </div>`;
      return;
    }

    if (this._bonusSub === 'box') {
      const offers = acc?.bonusBox?.attributes?.offers ?? [];
      if (!offers.length) { host.innerHTML = '<div class="empty">Geen persoonlijke Bonus Box-aanbiedingen gevonden.</div>'; return; }
      host.innerHTML = `<div class="item-grid">${offers.map(o => this._renderOfferCard(o, 'box')).join('')}</div>`;
      return;
    }

    if (this._bonusSub === 'zoek') {
      if (this._searchLoading) { host.innerHTML = '<div class="empty">Zoeken bij Albert Heijn…</div>'; return; }
      if (this._searchError) { host.innerHTML = `<div class="notice err">${esc(this._searchError)}</div>`; return; }
      if (!this._searchResults) {
        host.innerHTML = '<div class="empty">Typ een zoekterm en druk op Enter of Zoeken om producten bij Albert Heijn te vinden.</div>';
        return;
      }
      const combined = mergeSearchOptions(this._searchResults.matches, this._searchResults.products);
      if (!combined.length) {
        host.innerHTML = `<div class="empty">Geen producten gevonden voor "${esc(this._searchResults.query)}".</div>`;
        return;
      }
      host.innerHTML = `<div class="wrap">
        <div class="muted">${combined.length} ${combined.length === 1 ? 'product' : 'producten'} gevonden voor "${esc(this._searchResults.query)}"</div>
        <div class="item-grid">${combined.map(p => this._renderProductCard(p)).join('')}</div>
      </div>`;
      return;
    }

    const offers = h.bonusaanbiedingen?.attributes?.offers ?? [];
    const availableSegs = new Set(offers.map(o => normalizeSegment(o.segment)));
    const activeSeg = this._offerSeg === 'all' || !availableSegs.size || availableSegs.has(this._offerSeg) ? this._offerSeg : 'all';
    const list = filterOffers(offers, { query: this._offerQuery, category: this._offerCat, segment: activeSeg });
    if (!list.length) { host.innerHTML = '<div class="empty">Geen bonusaanbiedingen gevonden voor deze zoekopdracht.</div>'; return; }
    const shown = list.slice(0, this._offerLimit);
    const showSegment = activeSeg === 'all';
    host.innerHTML = `<div class="wrap">
      <div class="muted">${list.length} van ${offers.length} aanbiedingen</div>
      <div class="item-grid">${shown.map(o => this._renderOfferCard(o, 'all', showSegment)).join('')}</div>
      ${list.length > shown.length ? `<button type="button" class="more-btn" data-action="more-offers">Toon meer (${list.length - shown.length} over)</button>` : ''}
    </div>`;
  }

  _renderProductCard(p) {
    const img = safeUrl(p.image);
    const url = safeUrl(p.url);
    return `<div class="item-card clickable ${p.bonus ? 'bonus' : ''}" data-click-kind="product" data-product-id="${esc(p.id)}">
      ${img ? `<img class="thumb" src="${esc(img)}" alt="" loading="lazy"/>` : '<div class="thumb-empty"><ha-icon icon="mdi:food-apple-outline"></ha-icon></div>'}
      <div class="item-body">
        <div class="item-title">${esc(p.title)}</div>
        <div class="item-sub">${esc([p.brand, p.unit_size, p.category].filter(Boolean).join(' · '))}</div>
        <div class="badges">
          ${p.price_now != null ? `<span class="badge blue">${formatEuro(p.price_now)}</span>` : ''}
          ${p.price_was != null && p.price_was !== p.price_now ? `<span class="badge" style="text-decoration:line-through;opacity:0.6">${formatEuro(p.price_was)}</span>` : ''}
          ${p.bonus ? `<span class="badge bonus">${esc(p.bonus)}</span>` : ''}
          ${p.bonus_until ? `<span class="badge">t/m ${formatDate(p.bonus_until)}</span>` : ''}
        </div>
        <div class="item-actions">
          <button type="button" class="mini-btn" data-action="add-todo" data-item="${esc(p.title)}">
            <ha-icon icon="${this._isOnTodoList(p.title) ? 'mdi:check' : 'mdi:cart-plus'}"></ha-icon>${this._isOnTodoList(p.title) ? 'Op lijst' : '+ Lijst'}
          </button>
          <button type="button" class="mini-btn" data-action="open-product" data-product-id="${esc(p.id)}"><ha-icon icon="mdi:information-outline"></ha-icon>Details</button>
          ${url ? `<a class="mini-btn" href="${esc(url)}" target="_blank" rel="noopener noreferrer"><ha-icon icon="mdi:open-in-new"></ha-icon>ah.nl</a>` : ''}
        </div>
      </div>
    </div>`;
  }

  _renderOfferCard(o, source = 'all', showSegment = false) {
    const img = safeUrl(o.image);
    const url = safeUrl(o.url);
    return `<div class="item-card clickable ${o.activated ? 'bonus' : ''}" data-click-kind="offer" data-offer-id="${esc(o.id)}" data-offer-source="${esc(source)}">
      ${img ? `<img class="thumb" src="${esc(img)}" alt="" loading="lazy"/>` : '<div class="thumb-empty"><ha-icon icon="mdi:sale"></ha-icon></div>'}
      <div class="item-body">
        <div class="item-title">${esc(o.title)}</div>
        ${o.subtitle ? `<div class="item-sub">${esc(o.subtitle)}</div>` : ''}
        <div class="item-sub">${esc(o.category || 'Overig')}</div>
        <div class="badges">
          ${showSegment ? `<span class="badge ${segmentToneClass(o.segment)}">${esc(formatSegmentLabel(o.segment, true))}</span>` : ''}
          ${o.label ? `<span class="badge bonus">${esc(o.label)}</span>` : ''}
          ${o.price_now != null ? `<span class="badge blue">${formatEuro(o.price_now)}</span>` : ''}
          ${o.price_was != null && o.price_was !== o.price_now ? `<span class="badge" style="text-decoration:line-through;opacity:0.6">${formatEuro(o.price_was)}</span>` : ''}
          ${o.activated ? '<span class="badge green">Geactiveerd</span>' : ''}
          ${o.store_only ? '<span class="badge">Alleen winkel</span>' : ''}
          ${o.until ? `<span class="badge">t/m ${formatDate(o.until)}</span>` : ''}
        </div>
        <div class="item-actions">
          <button type="button" class="mini-btn" data-action="add-todo" data-item="${esc(o.title)}">
            <ha-icon icon="${this._isOnTodoList(o.title) ? 'mdi:check' : 'mdi:cart-plus'}"></ha-icon>${this._isOnTodoList(o.title) ? 'Op lijst' : '+ Lijst'}
          </button>
          ${url ? `<a class="mini-btn" href="${esc(url)}" target="_blank" rel="noopener noreferrer"><ha-icon icon="mdi:open-in-new"></ha-icon>Bekijk bij AH</a>` : ''}
        </div>
      </div>
    </div>`;
  }

  // ---- TAB 3: KASSABONNEN ----

  _renderKassabonnenTab(model) {
    const bonInfo = model.household.kassabonnen?.attributes ?? {};
    const totalCount = model.household.kassabonnen?.state ?? '–';
    const pending = Number(bonInfo.still_to_read ?? 0) || 0;
    const summary = this._receipts;

    this._bodyEl.innerHTML = `<div class="wrap">
      <div class="subbar">
        <span class="pill ah"><ha-icon icon="mdi:receipt-text-outline"></ha-icon>${esc(totalCount)} bonnen (sinds ${formatDate(bonInfo.first, true)})</span>
        ${pending > 0 ? `<span class="pill warn"><ha-icon icon="mdi:progress-download"></ha-icon>Nog ${pending} oudere bonnen bezig met inlezen</span>` : ''}
        <input class="input" type="search" placeholder="Zoek op winkel of datum…" value="${esc(this._receiptSearch)}" data-filter="receipt-search"/>
        <input class="input" style="flex:0 1 140px;min-width:130px" type="date" value="${esc(this._receiptSince)}" data-filter="receipt-since" title="Vanaf datum"/>
        <input class="input" style="flex:0 1 140px;min-width:130px" type="date" value="${esc(this._receiptUntil)}" data-filter="receipt-until" title="Tot en met datum"/>
        ${this._receiptSince || this._receiptUntil ? '<button type="button" class="chip-btn" data-action="clear-receipt-dates">Wis datums</button>' : ''}
        <button type="button" class="chip-btn" data-action="open-matches"><ha-icon icon="mdi:link-variant"></ha-icon> Opties & onbekend</button>
        <button type="button" class="refresh-btn" data-action="reload-receipts" ${this._receiptsLoading ? 'disabled' : ''}>${this._receiptsLoading ? 'Laden…' : 'Lijst vernieuwen'}</button>
      </div>
      ${summary ? `<div class="pills">
        <span class="pill">Selectie: ${esc(summary.count)} bonnen</span>
        <span class="pill">Totaal uitgegeven: ${formatEuro(summary.total)}</span>
        <span class="pill open">Totaal bespaard: ${formatEuro(summary.saved)}</span>
      </div>` : ''}
      <div class="receipts-layout">
        <div class="card" style="--c:${BLUE}">
          <div class="card-title"><ha-icon icon="mdi:format-list-bulleted"></ha-icon>Archief</div>
          <div class="receipt-list"></div>
        </div>
        <div class="card receipt-detail-host" style="--c:${GREEN}"></div>
      </div>
    </div>`;

    this._renderReceiptListOnly(model);
    this._renderReceiptDetailArea(model);
  }

  _renderReceiptListOnly(model = this._model()) {
    const listEl = this._bodyEl.querySelector('.receipt-list');
    if (!listEl) return;
    if (this._receiptsLoading && !this._receipts) {
      listEl.innerHTML = '<div class="empty">Kassabonnen worden geladen…</div>';
      return;
    }
    const last = model.household.laatsteBon?.attributes;
    const raw = this._receipts?.receipts ?? (last?.id ? [{
      id: last.id,
      date: last.date,
      store: last.store,
      total: last.total,
      discount: last.discount,
      personal_discount: last.personal_discount,
      products: last.products
    }] : []);
    const q = this._receiptSearch.trim().toLowerCase();
    const filtered = raw.filter(r => !q || String(r.store ?? '').toLowerCase().includes(q) || formatDateTime(r.date).toLowerCase().includes(q));
    if (!filtered.length) {
      listEl.innerHTML = '<div class="empty">Geen kassabonnen gevonden.</div>';
      return;
    }
    const selectedId = this._selectedReceiptId ?? filtered[0]?.id;
    listEl.innerHTML = filtered.map(r => `
      <button type="button" class="receipt-row ${r.id === selectedId ? 'active' : ''}" data-action="select-receipt" data-id="${esc(r.id)}">
        <b style="font-size:13.5px">${formatDateTime(r.date)}</b>
        <b style="font-size:14px;color:${BLUE}">${formatEuro(r.total)}</b>
        <span class="muted">${esc(r.store ?? 'Albert Heijn')} · ${esc(r.products ?? 0)} prod.</span>
        <span class="muted" style="color:${GREEN};text-align:right">${Number(r.discount) > 0 ? `−${formatEuro(r.discount)}` : ''}</span>
      </button>`).join('');
  }

  _renderReceiptDetailArea(model = this._model()) {
    const host = this._bodyEl.querySelector('.receipt-detail-host');
    if (!host) return;
    if (this._receiptDetailLoading) {
      host.innerHTML = '<div class="empty">Kassabon laden…</div>';
      return;
    }
    if (this._receiptDetailError) {
      host.innerHTML = `<div class="notice err">${esc(this._receiptDetailError)}</div>`;
      return;
    }
    const last = model.household.laatsteBon?.attributes;
    const canFallbackLast = Boolean(last?.lines && (!this._selectedReceiptId || this._selectedReceiptId === last.id));
    const receipt = this._receiptDetail ?? (canFallbackLast ? last : null);
    if (!receipt) {
      host.innerHTML = '<div class="empty">Kies links een kassabon om alle regels te bekijken.</div>';
      return;
    }
    const lines = receipt.lines ?? [];
    host.innerHTML = `
      <div class="card-head">
        <span class="card-title"><ha-icon icon="mdi:receipt-text"></ha-icon>Kassabon · ${formatDateTime(receipt.date)}</span>
        <b style="font-size:20px;color:${GREEN}">${formatEuro(receipt.total)}</b>
      </div>
      <div class="pills">
        <span class="pill">${esc(receipt.store ?? 'Albert Heijn')}</span>
        <span class="pill">${esc(receipt.products ?? lines.length)} producten</span>
        <span class="pill open">Korting: ${formatEuro(receipt.discount)}</span>
        ${Number(receipt.personal_discount) > 0 ? `<span class="pill premium">Persoonlijk: ${formatEuro(receipt.personal_discount)}</span>` : ''}
      </div>
      <div class="line-list">
        ${lines.map(line => {
          const img = safeUrl(line.image);
          const isEditing = this._editingCategoryFor === line.product;
          const inKnown = KNOWN_CATEGORIES.includes(line.category);
          return `<div class="line-row ${line.product_id ? 'clickable' : ''}" ${line.product_id ? `data-click-kind="product" data-product-id="${esc(line.product_id)}" data-receipt-product="${esc(line.product)}"` : ''}>
            ${img ? `<img class="line-thumb" src="${esc(img)}" alt="" loading="lazy"/>` : '<div class="line-thumb-empty"><ha-icon icon="mdi:basket-outline" style="--mdc-icon-size:20px"></ha-icon></div>'}
            <div style="min-width:0">
              <div style="font-size:13.5px;font-weight:600">${line.quantity && line.quantity !== 1 ? `${esc(line.quantity)}× ` : ''}${esc(line.product)}</div>
              <div class="badges">
                <span class="badge">${esc(line.category ?? 'Overig')}</span>
                ${line.bonus ? '<span class="badge bonus">Bonus</span>' : ''}
                <button type="button" class="mini-btn" data-action="edit-cat" data-product="${esc(line.product)}" data-current="${esc(line.category ?? '')}">
                  <ha-icon icon="mdi:tag-edit-outline"></ha-icon>Categorie
                </button>
                <button type="button" class="mini-btn" data-action="link-product" data-product="${esc(line.product)}" data-product-id="${esc(line.product_id ?? '')}">
                  <ha-icon icon="mdi:link-variant"></ha-icon>${line.product_id ? 'Koppeling' : 'Koppelen'}
                </button>
                ${line.product_id ? `<button type="button" class="mini-btn" data-action="open-product" data-product-id="${esc(line.product_id)}" data-receipt-product="${esc(line.product)}"><ha-icon icon="mdi:information-outline"></ha-icon>Product</button>` : ''}
              </div>
              ${isEditing ? `<div class="cat-edit">
                <select class="select cat-select">
                  ${KNOWN_CATEGORIES.map(c => `<option value="${esc(c)}" ${line.category === c ? 'selected' : ''}>${esc(c)}</option>`).join('')}
                  <option value="__custom__" ${!inKnown && line.category ? 'selected' : ''}>Eigen categorie…</option>
                </select>
                <input class="input cat-custom" style="${!inKnown && line.category ? '' : 'display:none'};min-width:130px" placeholder="Categorienaam" value="${esc(this._customCategoryText)}"/>
                <button type="button" class="mini-btn" data-action="save-cat" data-product="${esc(line.product)}">Opslaan</button>
                <button type="button" class="mini-btn" data-action="reset-cat" data-product="${esc(line.product)}">Automatisch</button>
              </div>` : ''}
            </div>
            <b style="font-variant-numeric:tabular-nums">${formatEuro(line.amount)}</b>
          </div>`;
        }).join('')}
      </div>`;
  }

  // ---- TAB: STATISTIEKEN ----

  _renderStatistiekenTab(model) {
    const periods = [
      { id: 'week', label: 'Deze week' },
      { id: '7d', label: 'Laatste 7 dagen' },
      { id: '30d', label: 'Laatste 30 dagen' },
      { id: 'year', label: 'Dit jaar' },
      { id: 'all', label: 'Alles' }
    ];
    const bar = `<div class="pills">
      ${periods.map(p => `<button type="button" class="chip-btn ${this._statsPeriod === p.id ? 'on' : ''}" data-action="stats-period" data-period="${p.id}">${p.label}</button>`).join('')}
    </div>`;

    if (this._receiptsLoading && !this._allReceipts) {
      this._bodyEl.innerHTML = `<div class="wrap">${bar}<div class="empty">Kassabonnen en statistieken worden geladen…</div></div>`;
      return;
    }

    const allReceipts = this._allReceipts?.receipts ?? [];
    const filtered = filterReceiptsByPeriod(allReceipts, this._statsPeriod);
    const stats = computeReceiptStats(filtered);

    if (!filtered.length) {
      this._bodyEl.innerHTML = `<div class="wrap">
        ${bar}
        <div class="empty">Nog geen kassabonnen in deze periode. Kies bijvoorbeeld <b>Laatste 7 dagen</b>, <b>Laatste 30 dagen</b> of <b>Alles</b>.</div>
      </div>`;
      return;
    }

    const detailed = filtered.map(r => this._receiptCache.get(r.id)).filter(Boolean);
    const lineStats = aggregateReceiptLines(detailed);
    const uncachedCount = filtered.length - detailed.length;

    const maxHourCount = Math.max(1, ...stats.byHour.map(h => h.count));
    const maxDayCount = Math.max(1, ...stats.byWeekday.map(d => d.count));

    const habits = model.household.gewoonten?.attributes?.habits ?? [];
    const habitTopCount = [...habits].sort((a, b) => (b.times_bought ?? 0) - (a.times_bought ?? 0)).slice(0, 8);
    const habitTopSpend = [...habits]
      .map(hb => ({ ...hb, estSpent: (hb.times_bought ?? 0) * (hb.usual_quantity ?? 1) * (hb.usual_price ?? 0) }))
      .sort((a, b) => b.estSpent - a.estSpent)
      .slice(0, 8);

    const renderLineList = (items, metricFn) => items.length
      ? items.map((item, idx) => `
          <div class="stat-top-row ${item.productId ? 'clickable' : ''}" ${item.productId ? `data-click-kind="product" data-product-id="${esc(item.productId)}"` : ''}>
            <span class="rank">${idx + 1}</span>
            <div style="min-width:0">
              <div style="font-size:14.5px;font-weight:700;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">${esc(item.product)}</div>
              <div class="muted" style="font-size:12.5px">${esc(item.category)} · ${item.times}× op de bon${item.bonusCount ? ` · ${item.bonusCount}× bonus` : ''}</div>
            </div>
            <b style="font-variant-numeric:tabular-nums;text-align:right">${metricFn(item)}</b>
          </div>`).join('')
      : '<div class="muted">Geen productregels gevonden in deze selectie.</div>';

    this._bodyEl.innerHTML = `<div class="wrap">
      <div class="top">
        ${bar}
        <span class="pill ah"><ha-icon icon="mdi:receipt-text-outline"></ha-icon>${stats.count} bonnen · ${stats.totalProducts} producten</span>
      </div>

      <div class="grid-4">
        <div class="card" style="--c:${BLUE}">
          <div class="card-head"><span class="card-title"><ha-icon icon="mdi:clock-outline"></ha-icon>Favoriete tijd & dag</span></div>
          <div class="big">${stats.peakDay ? esc(stats.peakDay.full) : '–'}</div>
          <div class="kv">
            <div><span>Piekuur</span><b>${stats.peakHour ? `${stats.peakHour.label} (${stats.peakHour.count}×)` : '–'}</b></div>
            <div><span>Bezoekfrequentie</span><b>${stats.avgIntervalDays != null ? `Elke ${formatNumber(stats.avgIntervalDays, 1)} d.` : '–'}</b></div>
            <div><span>Laatste bezoek</span><b>${stats.daysSinceLast === 0 ? 'Vandaag' : stats.daysSinceLast === 1 ? 'Gisteren' : `${stats.daysSinceLast} dagen geleden`}</b></div>
          </div>
        </div>

        <div class="card" style="--c:${GREEN}">
          <div class="card-head"><span class="card-title"><ha-icon icon="mdi:cart-check"></ha-icon>Gemiddelde bon</span></div>
          <div class="big">${formatEuro(stats.avgReceipt)}</div>
          <div class="kv">
            <div><span>Totaal uitgegeven</span><b>${formatEuro(stats.totalSpent)}</b></div>
            <div><span>Producten per bon</span><b>${formatNumber(stats.avgProducts, 1)}</b></div>
            <div><span>Bonusvoordeel</span><b>${formatNumber(stats.discountRate, 1)}% (${formatEuro(stats.totalDiscount)})</b></div>
          </div>
        </div>

        <div class="card" style="--c:${AMBER}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:trophy-outline"></ha-icon>Grootste bon</span>
            ${stats.biggestReceipt ? `<button type="button" class="mini-btn" data-action="jump-receipt" data-id="${esc(stats.biggestReceipt.id)}">Open</button>` : ''}
          </div>
          <div class="big">${formatEuro(stats.biggestReceipt?.total)}</div>
          <div class="kv">
            <div><span>Datum</span><b>${formatDateTime(stats.biggestReceipt?.date)}</b></div>
            <div><span>Aantal producten</span><b>${esc(stats.biggestReceipt?.products ?? 0)}</b></div>
            <div><span>Winkel</span><b>${esc(stats.biggestReceipt?.store ?? '–')}</b></div>
          </div>
        </div>

        <div class="card" style="--c:${PURPLE}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:sale"></ha-icon>Beste bonusscore</span>
            ${stats.bestDiscountReceipt ? `<button type="button" class="mini-btn" data-action="jump-receipt" data-id="${esc(stats.bestDiscountReceipt.id)}">Open</button>` : ''}
          </div>
          <div class="big">${stats.bestDiscountReceipt ? formatEuro(stats.bestDiscountReceipt.discount) : '€ 0,00'}</div>
          <div class="kv">
            <div><span>Bonbedrag</span><b>${stats.bestDiscountReceipt ? formatEuro(stats.bestDiscountReceipt.total) : '–'}</b></div>
            <div><span>Datum</span><b>${stats.bestDiscountReceipt ? formatDateTime(stats.bestDiscountReceipt.date) : '–'}</b></div>
            <div><span>Bonusregels (geanalyseerd)</span><b>${detailed.length ? `${Math.round(lineStats.bonusLineShare)}%` : '–'}</b></div>
          </div>
        </div>
      </div>

      <div class="grid-2">
        <div class="card" style="--c:${BLUE}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:clock-time-four-outline"></ha-icon>Winkeltijden (per uur van de dag)</span>
            <span class="muted">Aantal bezoeken</span>
          </div>
          <div class="stat-bars">
            ${stats.byHour.map(h => `
              <div class="stat-col" title="${h.label}: ${h.count}× bezocht · gem. ${formatEuro(h.avg)} · totaal ${formatEuro(h.spent)}">
                <span class="bar-val">${h.count || ''}</span>
                <div class="stat-track">
                  <div class="stat-bar" style="height:${h.count ? Math.max(8, Math.round((h.count / maxHourCount) * 100)) : 2}%;background:${h === stats.peakHour ? `linear-gradient(180deg, ${AMBER}, rgba(255,176,96,0.45))` : `linear-gradient(180deg, ${BLUE}, rgba(0,173,230,0.4))`}"></div>
                </div>
                <span class="bar-lbl">${String(h.hour).padStart(2, '0')}u</span>
              </div>`).join('')}
          </div>
          <div class="muted">Oranje = populairste uur (${stats.peakHour ? `${stats.peakHour.label}, gem. ${formatEuro(stats.peakHour.avg)} per bon` : '–'}).</div>
        </div>

        <div class="card" style="--c:${GREEN}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:calendar-week"></ha-icon>Dagen van de week</span>
            <span class="muted">Bezoeken & gem. bon</span>
          </div>
          <div class="stat-bars">
            ${stats.byWeekday.map(d => `
              <div class="stat-col" title="${d.full}: ${d.count}× bezocht · totaal ${formatEuro(d.spent)} · gem. ${formatEuro(d.avg)}">
                <span class="bar-val">${d.count ? `${d.count}×` : ''}</span>
                <div class="stat-track">
                  <div class="stat-bar" style="height:${d.count ? Math.max(8, Math.round((d.count / maxDayCount) * 100)) : 2}%;background:${d === stats.peakDay ? `linear-gradient(180deg, ${GREEN}, rgba(74,222,128,0.45))` : `linear-gradient(180deg, ${ACCENT}, rgba(91,157,255,0.4))`}"></div>
                </div>
                <span class="bar-lbl">${d.label}</span>
                <span class="bar-val" style="opacity:0.65">${d.count ? `€${Math.round(d.avg)}` : ''}</span>
              </div>`).join('')}
          </div>
          <div class="muted">Onder elke dag staat het gemiddelde bonbedrag op die dag.</div>
        </div>
      </div>

      <div class="grid-2">
        <div class="card" style="--c:${AMBER}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:basket-outline"></ha-icon>Mandgrootte</span>
          </div>
          <div class="prog-list">
            ${stats.basketSizes.map(b => `
              <div class="prog-item">
                <div class="prog-top"><span>${esc(b.label)}</span><b>${b.count}× (${Math.round(b.share)}%)</b></div>
                <div class="prog-track"><div class="prog-fill" style="width:${Math.max(2, Math.round(b.share))}%;--c:${AMBER}"></div></div>
              </div>`).join('')}
          </div>
        </div>

        <div class="card" style="--c:${PURPLE}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:store-marker-outline"></ha-icon>Bezochte winkels</span>
          </div>
          <div class="prog-list">
            ${stats.stores.slice(0, 6).map(s => {
              const pct = Math.round((s.count / stats.count) * 100);
              return `<div class="prog-item">
                <div class="prog-top"><span>${esc(s.store)}</span><b>${s.count}× · ${formatEuro(s.spent)}</b></div>
                <div class="prog-track"><div class="prog-fill" style="width:${Math.max(3, pct)}%;--c:${PURPLE}"></div></div>
              </div>`;
            }).join('')}
          </div>
        </div>
      </div>

      <div class="card" style="--c:${BLUE}">
        <div class="card-head">
          <span class="card-title"><ha-icon icon="mdi:podium-gold"></ha-icon>Vaakst gekocht & topbestedingen</span>
          <div class="pills">
            <span class="pill ${uncachedCount > 0 ? 'warn' : 'open'}">${uncachedCount > 0 ? `Analyseren: ${detailed.length} / ${filtered.length} bonnen…` : `Alle ${filtered.length} bonnen geanalyseerd · ${lineStats.uniqueProducts} unieke producten`}</span>
          </div>
        </div>
        ${uncachedCount > 0 && !detailed.length
          ? `<div class="empty">Alle ${filtered.length} bonnen worden geanalyseerd…</div>`
          : `<div class="grid-2">
              <div style="display:flex;flex-direction:column;gap:8px">
                <div class="muted" style="font-weight:700">Vaakst gekocht (aantal stuks)</div>
                ${renderLineList(lineStats.topByCount, it => `${formatNumber(it.quantity, it.quantity % 1 ? 1 : 0)}× <span class="muted">(${formatEuro(it.spent)})</span>`)}
              </div>
              <div style="display:flex;flex-direction:column;gap:8px">
                <div class="muted" style="font-weight:700">Meeste geld aan uitgegeven</div>
                ${renderLineList(lineStats.topBySpent, it => `${formatEuro(it.spent)} <span class="muted">(${formatNumber(it.quantity, it.quantity % 1 ? 1 : 0)}×)</span>`)}
              </div>
            </div>`}
      </div>

      ${(this._statsPeriod === 'all' || this._statsPeriod === 'year') && habits.length ? `
        <div class="card" style="--c:${GREEN}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:star-outline"></ha-icon>All-time favorieten (uit koopgewoonten)</span>
          </div>
          <div class="grid-2">
            <div style="display:flex;flex-direction:column;gap:8px">
              <div class="muted" style="font-weight:700">Meeste aankoopdagen</div>
              ${habitTopCount.map((hb, idx) => `
                <div class="stat-top-row clickable" data-click-kind="habit" data-item="${esc(hb.product)}">
                  <span class="rank">${idx + 1}</span>
                  <div style="min-width:0">
                    <div style="font-size:14.5px;font-weight:700;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">${esc(hb.product)}</div>
                    <div class="muted" style="font-size:12.5px">Elke ${formatNumber(hb.every_days, 1)} d. · ${formatEuro(hb.usual_price)}/stuk</div>
                  </div>
                  <b>${hb.times_bought}×</b>
                </div>`).join('')}
            </div>
            <div style="display:flex;flex-direction:column;gap:8px">
              <div class="muted" style="font-weight:700">Hoogste geschatte jaar-/totaaluitgave</div>
              ${habitTopSpend.map((hb, idx) => `
                <div class="stat-top-row clickable" data-click-kind="habit" data-item="${esc(hb.product)}">
                  <span class="rank">${idx + 1}</span>
                  <div style="min-width:0">
                    <div style="font-size:14.5px;font-weight:700;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">${esc(hb.product)}</div>
                    <div class="muted" style="font-size:12.5px">${hb.times_bought}× · ${esc(hb.usual_quantity)}× per keer</div>
                  </div>
                  <b>~${formatEuro(hb.estSpent)}</b>
                </div>`).join('')}
            </div>
          </div>
        </div>` : ''}
    </div>`;
  }

  // ---- TAB: KOOPGEWOONTEN ----

  _renderGewoontenTab(model) {
    this._bodyEl.innerHTML = `<div class="wrap">
      <div class="subbar">
        <input class="input" type="search" placeholder="Zoek product of categorie…" value="${esc(this._habitQuery)}" data-filter="habit-query"/>
        <button type="button" class="chip-btn ${this._habitBonusOnly ? 'on' : ''}" data-action="toggle-habit-bonus">Nu in bonus</button>
        <button type="button" class="chip-btn ${this._habitRegularOnly ? 'on' : ''}" data-action="toggle-habit-regular">Alleen vast patroon</button>
        <select class="select" data-filter="habit-sort">
          <option value="due" ${this._habitSort === 'due' ? 'selected' : ''}>Sorteer: snelst weer nodig</option>
          <option value="count" ${this._habitSort === 'count' ? 'selected' : ''}>Sorteer: vaakst gekocht</option>
          <option value="price" ${this._habitSort === 'price' ? 'selected' : ''}>Sorteer: prijs</option>
          <option value="name" ${this._habitSort === 'name' ? 'selected' : ''}>Sorteer: naam</option>
        </select>
        <button type="button" class="chip-btn" data-action="open-matches"><ha-icon icon="mdi:link-variant"></ha-icon> Opties & onbekend</button>
      </div>
      <div class="results"></div>
    </div>`;

    this._renderHabitResults(model);
  }

  _renderHabitResults(model = this._model()) {
    const host = this._bodyEl.querySelector('.results');
    if (!host) return;
    const raw = model.household.gewoonten?.attributes?.habits ?? [];
    const list = filterHabits(raw, {
      query: this._habitQuery,
      onlyBonus: this._habitBonusOnly,
      onlyRegular: this._habitRegularOnly,
      sort: this._habitSort
    });
    if (!list.length) {
      host.innerHTML = '<div class="empty">Geen koopgewoonten gevonden voor dit filter.</div>';
      return;
    }
    const knownProducts = this._knownProducts(model);
    const allOffers = this._allOffers(model);
    host.innerHTML = `<div class="wrap">
      <div class="muted">${list.length} van ${raw.length} herkende producten</div>
      <div class="item-grid">${list.map(h => {
        const matchedProd = h.product_id ? null : findMatchingProduct(h.product, h.category, knownProducts);
        const matchedOffer = h.image || matchedProd?.image ? null : findMatchingOffer(h.product, allOffers);
        const resolvedId = h.product_id ?? matchedProd?.id ?? null;
        const img = safeUrl(h.image || matchedProd?.image || matchedOffer?.image);
        return `<div class="item-card clickable ${h.in_bonus ? 'bonus' : ''}" data-click-kind="habit" data-item="${esc(h.product)}">
          ${img ? `<img class="thumb" src="${esc(img)}" alt="" loading="lazy"/>` : '<div class="thumb-empty"><ha-icon icon="mdi:repeat"></ha-icon></div>'}
          <div class="item-body">
            <div class="item-title">${esc(h.product)}</div>
            <div class="item-sub">${esc(h.category)} · ${esc(h.times_bought)}× gekocht (elke ${formatNumber(h.every_days, 1)} d.)</div>
            <div class="badges">
              ${h.in_bonus ? '<span class="badge bonus">In de bonus!</span>' : ''}
              ${h.regular ? '<span class="badge green">Vast patroon</span>' : ''}
              ${h.bonus_buyer ? `<span class="badge blue">Bonusjager (${Math.round((h.bonus_share ?? 0) * 100)}%)</span>` : ''}
              ${h.usual_price != null ? `<span class="badge">${formatEuro(h.usual_price)}</span>` : ''}
              ${h.usual_quantity > 1 ? `<span class="badge">${esc(h.usual_quantity)}× per keer</span>` : ''}
            </div>
            <div class="item-sub">Laatst: ${formatDate(h.last_bought)} · Volgende: ${formatDate(h.next_due)}</div>
            <div class="item-actions">
              <button type="button" class="mini-btn" data-action="add-todo" data-item="${esc(h.product)}">
                <ha-icon icon="${this._isOnTodoList(h.product) ? 'mdi:check' : 'mdi:cart-plus'}"></ha-icon>${this._isOnTodoList(h.product) ? 'Op lijst' : '+ Boodschappenlijst'}
              </button>
              <button type="button" class="mini-btn" data-action="link-product" data-product="${esc(h.product)}" data-product-id="${esc(resolvedId ?? '')}">
                <ha-icon icon="mdi:link-variant"></ha-icon>${resolvedId ? 'Koppeling' : 'Koppelen'}
              </button>
            </div>
          </div>
        </div>`;
      }).join('')}</div>
    </div>`;
  }

  // ---- TAB 5: KAART, ZEGELS, WINKEL & BERICHTEN ----

  _renderKaartTab(model) {
    const acc = this._activeAccount(model);
    if (!acc) {
      this._bodyEl.innerHTML = '<div class="empty">Geen Albert Heijn-account gevonden.</div>';
      return;
    }
    const a = acc.account?.attributes ?? {};
    const card = acc.bonuskaart?.state;
    const cardAttrs = acc.bonuskaart?.attributes ?? {};
    const barcodeSvg = renderEan13Svg(card);

    const stamps = acc.koopzegels;
    const st = stamps?.attributes ?? {};
    const target = Number(st.booklet_target) || 490;
    const current = Number(st.booklet_stamps ?? stamps?.state ?? 0) || 0;
    const pct = Math.min(100, Math.round((current / target) * 100));
    const tx = (st.transactions ?? []).slice(0, 12);

    const store = acc.winkel;
    const storeAttrs = store?.attributes ?? {};
    const storeOpen = acc.winkelOpen?.state === 'on';
    const todayIso = new Date().toLocaleDateString('en-CA', { timeZone: 'Europe/Amsterdam' });
    const vaste = model.household.vasteWinkel;
    const mapUrl = storeAttrs.latitude != null && storeAttrs.longitude != null
      ? `https://www.openstreetmap.org/?mlat=${encodeURIComponent(storeAttrs.latitude)}&mlon=${encodeURIComponent(storeAttrs.longitude)}#map=16/${encodeURIComponent(storeAttrs.latitude)}/${encodeURIComponent(storeAttrs.longitude)}`
      : null;

    const msgs = acc.berichten?.attributes?.messages ?? [];
    const memberships = (a.memberships ?? []).map(m => MEMBERSHIP_LABELS[m] ?? m);

    this._bodyEl.innerHTML = `<div class="wrap">
      <div class="grid-2">
        <div class="card" style="--c:${BLUE}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:card-account-details"></ha-icon>Bonuskaart & account</span>
            ${acc.premium?.state === 'on' ? '<span class="pill premium"><ha-icon icon="mdi:crown"></ha-icon>AH Premium</span>' : ''}
          </div>
          ${barcodeSvg ? `<div class="barcode-box">${barcodeSvg}</div>` : ''}
          <div class="kv">
            <div><span>Bonuskaart</span><b>${esc(card ?? '–')}</b></div>
            <div><span>Air Miles</span><b>${esc(cardAttrs.airmiles_card ?? '–')}</b></div>
            ${cardAttrs.gall_card ? `<div><span>Gall & Gall</span><b>${esc(cardAttrs.gall_card)}</b></div>` : ''}
            <div><span>Naam</span><b>${esc(acc.account?.state ?? '–')}</b></div>
            <div><span>E-mail</span><b>${esc(a.email ?? '–')}</b></div>
            <div><span>Telefoon</span><b>${esc(a.phone ?? '–')}</b></div>
            <div><span>Adres</span><b>${esc(a.address ?? '–')}</b></div>
            <div><span>Geboortedatum</span><b>${formatDate(a.date_of_birth, true)}</b></div>
            ${a.family_size != null ? `<div><span>Huishoudgrootte</span><b>${esc(a.family_size)}</b></div>` : ''}
            ${a.business ? '<div><span>Zakelijk</span><b>Ja</b></div>' : ''}
          </div>
          ${memberships.length ? `<div class="badges">${memberships.map(m => `<span class="badge blue">${esc(m)}</span>`).join('')}</div>` : ''}
        </div>

        <div class="card" style="--c:${AMBER}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:postage-stamp"></ha-icon>Koopzegels</span>
            <span class="pill">${esc(stamps?.state ?? 0)} zegels</span>
          </div>
          <div class="prog-item">
            <div class="prog-top"><span>Huidig boekje</span><b>${current} / ${target} (${pct}%)</b></div>
            <div class="prog-track"><div class="prog-fill" style="width:${pct}%;--c:${AMBER}"></div></div>
          </div>
          <div class="kv">
            <div><span>Volle boekjes</span><b>${esc(st.full_booklets ?? 0)}</b></div>
            <div><span>Ingelegd</span><b>${formatEuro(st.invested)}</b></div>
            <div><span>Rente (6%)</span><b style="color:${GREEN}">${formatEuro(st.interest)}</b></div>
            <div><span>Uitkeerwaarde</span><b>${formatEuro(st.payout)}</b></div>
          </div>
          ${tx.length ? `<div class="card-title" style="margin-top:6px"><ha-icon icon="mdi:history"></ha-icon>Laatste transacties</div>
            <div class="kv">${tx.map(t => `<div>
              <span>${formatDateTime(t.date)} · ${esc(STAMP_LABELS[t.type] ?? t.type)}</span>
              <b style="color:${t.amount < 0 ? AMBER : GREEN}">${t.amount > 0 ? `+${t.amount}` : t.amount}</b>
            </div>`).join('')}</div>` : ''}
        </div>
      </div>

      <div class="grid-2">
        <div class="card" style="--c:${GREEN}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:store"></ha-icon>Favoriete winkel</span>
            <span class="pill ${storeOpen ? 'open' : 'closed'}">${storeOpen ? 'Nu open' : 'Nu gesloten'}</span>
          </div>
          <div style="font-size:16px;font-weight:700">${esc(store?.state ?? '–')}</div>
          <div class="kv">
            <div><span>Vandaag</span><b>${esc(storeAttrs.opens_today ?? '–')} – ${esc(storeAttrs.closes_today ?? '–')}</b></div>
            <div><span>Telefoon</span><b>${esc(storeAttrs.phone ?? '–')}</b></div>
            <div><span>Winkelnummer & type</span><b>#${esc(storeAttrs.store_id ?? '–')} (${esc(storeAttrs.type ?? '–')})</b></div>
            <div><span>Vaste winkel (90 dagen)</span><b>${esc(vaste?.state ?? '–')} (${esc(vaste?.attributes?.visits_90_days ?? 0)}× bezocht)</b></div>
          </div>
          ${mapUrl ? `<div><a class="mini-btn" href="${esc(mapUrl)}" target="_blank" rel="noopener noreferrer"><ha-icon icon="mdi:map-marker-outline"></ha-icon>Bekijk op kaart</a></div>` : ''}
          ${storeAttrs.opening_days?.length ? `<div class="card-title" style="margin-top:6px"><ha-icon icon="mdi:clock-outline"></ha-icon>Openingstijden komende dagen</div>
            <div class="hours-table">${storeAttrs.opening_days.map(d => `<div class="hours-row ${d.date === todayIso ? 'today' : ''}">
              <span>${formatDate(d.date)}</span>
              <span>${d.opens && d.closes ? `${esc(d.opens)} – ${esc(d.closes)}` : 'Gesloten'}</span>
            </div>`).join('')}</div>` : ''}
          ${storeAttrs.services?.length ? `<div class="card-title" style="margin-top:6px"><ha-icon icon="mdi:store-check-outline"></ha-icon>Services in deze winkel</div>
            <ul style="margin:0;padding-left:18px;font-size:12.5px;opacity:0.8;display:flex;flex-direction:column;gap:4px">
              ${storeAttrs.services.map(srv => `<li>${esc(srv)}</li>`).join('')}
            </ul>` : ''}
        </div>

        <div class="card" style="--c:${PURPLE}">
          <div class="card-head">
            <span class="card-title"><ha-icon icon="mdi:email-outline"></ha-icon>Berichten (${esc(acc.berichten?.state ?? 0)} ongelezen)</span>
            ${Number(acc.berichten?.attributes?.urgent) > 0 ? `<span class="pill warn">${esc(acc.berichten.attributes.urgent)} urgent</span>` : ''}
          </div>
          ${msgs.length ? `<div class="kv" style="gap:10px">${msgs.map(m => `<div style="flex-direction:column;gap:3px;padding:10px;border-radius:12px;background:rgba(255,255,255,0.04);border:1px solid ${m.read ? 'rgba(255,255,255,0.08)' : 'rgba(255,176,96,0.45)'}">
            <div style="font-weight:600;font-size:13.5px">${esc(m.title)}</div>
            <div class="badges">
              ${m.category ? `<span class="badge blue">${esc(m.category)}</span>` : ''}
              ${!m.read ? '<span class="badge bonus">Ongelezen</span>' : '<span class="badge">Gelezen</span>'}
              ${m.urgent ? '<span class="badge red">Urgent</span>' : ''}
              ${m.date ? `<span class="badge">${esc(m.date)}</span>` : ''}
              ${m.until ? `<span class="badge">t/m ${formatDate(m.until)}</span>` : ''}
            </div>
          </div>`).join('')}</div>` : '<div class="muted">Geen berichten van Albert Heijn.</div>'}
        </div>
      </div>
    </div>`;
  }

  // ---- PRODUCT- EN AANBIEDINGSDETAILVENSTER ----

  _renderModal() {
    if (!this._productModal) {
      this._removeModalHost();
      return;
    }
    const modal = this._productModal;
    let headerTitle = 'Productinformatie';
    let headerIcon = 'mdi:package-variant-closed';
    let content = '';

    if (modal.kind === 'offer') {
      headerTitle = 'Bonusaanbieding';
      headerIcon = 'mdi:sale';
      const o = modal.offer;
      const img = safeUrl(o.image);
      const url = safeUrl(o.url);
      const searchUrl = `https://www.ah.nl/zoeken?query=${encodeURIComponent(o.title ?? '')}`;
      content = `
        <div class="modal-hero">
          ${img ? `<img class="modal-img" src="${esc(img)}" alt=""/>` : '<div class="thumb-empty" style="width:104px;height:104px"><ha-icon icon="mdi:sale"></ha-icon></div>'}
          <div style="flex:1;min-width:200px;display:flex;flex-direction:column;gap:6px">
            <div style="font-size:20px;font-weight:700;line-height:1.25">${esc(o.title)}</div>
            ${o.subtitle ? `<div class="muted">${esc(o.subtitle)}</div>` : ''}
            <div class="muted">${esc(o.category || 'Overig')} · ${esc(formatSegmentLabel(o.segment || 'AH'))}</div>
            <div class="badges">
              ${o.label ? `<span class="badge bonus">${esc(o.label)}</span>` : ''}
              ${o.price_now != null ? `<span class="badge blue">${formatEuro(o.price_now)}</span>` : ''}
              ${o.price_was != null && o.price_was !== o.price_now ? `<span class="badge" style="text-decoration:line-through;opacity:0.65">${formatEuro(o.price_was)}</span>` : ''}
              ${o.activated ? '<span class="badge green">Geactiveerd in Bonus Box</span>' : ''}
              ${o.store_only ? '<span class="badge">Alleen in de winkel</span>' : ''}
              ${o.until ? `<span class="badge">Geldig t/m ${formatDate(o.until, true)}</span>` : ''}
            </div>
          </div>
        </div>
        <div class="item-actions">
          <button type="button" class="mini-btn" data-action="add-todo" data-item="${esc(o.title)}">
            <ha-icon icon="${this._isOnTodoList(o.title) ? 'mdi:check' : 'mdi:cart-plus'}"></ha-icon>${this._isOnTodoList(o.title) ? 'Op boodschappenlijst' : '+ Boodschappenlijst'}
          </button>
          ${url ? `<a class="mini-btn" href="${esc(url)}" target="_blank" rel="noopener noreferrer"><ha-icon icon="mdi:open-in-new"></ha-icon>Bekijk aanbieding bij AH</a>` : ''}
          <a class="mini-btn" href="${esc(searchUrl)}" target="_blank" rel="noopener noreferrer"><ha-icon icon="mdi:magnify"></ha-icon>Zoek op ah.nl</a>
        </div>`;
    } else if (modal.kind === 'advice' || modal.kind === 'habit') {
      const isHabit = modal.kind === 'habit';
      const item = isHabit ? modal.habit : modal.item;
      const habit = isHabit ? modal.habit : modal.habit;
      const offer = modal.offer ?? null;
      const name = item.product;
      headerTitle = isHabit ? 'Koopgewoonte' : 'Boodschappenadvies';
      headerIcon = isHabit ? 'mdi:repeat' : 'mdi:cart-heart';
      const img = safeUrl(item.image || offer?.image || habit?.image);
      const offerUrl = safeUrl(offer?.url);
      const searchUrl = `https://www.ah.nl/zoeken?query=${encodeURIComponent(name ?? '')}`;
      content = `
        <div class="modal-hero">
          ${img ? `<img class="modal-img" src="${esc(img)}" alt=""/>` : `<div class="thumb-empty" style="width:104px;height:104px"><ha-icon icon="${headerIcon}"></ha-icon></div>`}
          <div style="flex:1;min-width:200px;display:flex;flex-direction:column;gap:6px">
            <div style="font-size:20px;font-weight:700">${esc(name)}</div>
            <div class="muted">${esc(item.category || 'Overig')}</div>
            <div class="badges">
              ${item.bonus ? `<span class="badge bonus">${esc(item.bonus)}</span>` : offer?.label ? `<span class="badge bonus">${esc(offer.label)}</span>` : ''}
              ${item.in_bonus || habit?.in_bonus ? '<span class="badge bonus">Nu in de bonus</span>' : ''}
              ${habit?.regular ? '<span class="badge green">Vast patroon</span>' : ''}
              ${habit?.bonus_buyer ? `<span class="badge blue">Bonusjager (${Math.round((habit.bonus_share ?? 0) * 100)}%)</span>` : ''}
            </div>
          </div>
        </div>
        <div class="modal-section">
          <div class="kv">
            ${!isHabit ? `
              <div><span>Reden</span><b>${esc(REASON_LABELS[item.reason] ?? item.reason)}</b></div>
              ${item.due ? `<div><span>Verwacht nodig</span><b>${formatDate(item.due, true)}</b></div>` : ''}
              <div><span>Aanbevolen aantal</span><b>${esc(item.quantity ?? 1)}×</b></div>
              ${item.bonus_title ? `<div><span>Actie</span><b>${esc(item.bonus_title)}</b></div>` : ''}
            ` : ''}
            ${habit ? `
              <div><span>Aantal keer gekocht</span><b>${esc(habit.times_bought)}×</b></div>
              <div><span>Gemiddeld interval</span><b>Elke ${formatNumber(habit.every_days, 1)} dagen</b></div>
              <div><span>Laatst gekocht</span><b>${formatDate(habit.last_bought, true)}</b></div>
              ${isHabit ? `<div><span>Volgende keer verwacht</span><b>${formatDate(habit.next_due, true)}</b></div>` : ''}
              <div><span>Gebruikelijke hoeveelheid & prijs</span><b>${esc(habit.usual_quantity)}× · ${formatEuro(habit.usual_price)}</b></div>
            ` : ''}
          </div>
        </div>
        <div class="notice">Deze kassabonregel is nog niet gekoppeld aan een AH-productnummer. Koppel hem hieronder aan het juiste product om foto, ingrediënten en bonusstatus altijd zuiver te houden.</div>
        <div class="item-actions">
          <button type="button" class="mini-btn" data-action="link-product" data-product="${esc(name)}">
            <ha-icon icon="mdi:link-variant"></ha-icon>Koppel aan AH-product
          </button>
          <button type="button" class="mini-btn" data-action="add-todo" data-item="${esc(name)}">
            <ha-icon icon="${this._isOnTodoList(name) ? 'mdi:check' : 'mdi:cart-plus'}"></ha-icon>${this._isOnTodoList(name) ? 'Op boodschappenlijst' : '+ Boodschappenlijst'}
          </button>
          ${offerUrl ? `<a class="mini-btn" href="${esc(offerUrl)}" target="_blank" rel="noopener noreferrer"><ha-icon icon="mdi:open-in-new"></ha-icon>Bekijk aanbieding</a>` : ''}
          <a class="mini-btn" href="${esc(searchUrl)}" target="_blank" rel="noopener noreferrer"><ha-icon icon="mdi:magnify"></ha-icon>Zoek op ah.nl</a>
        </div>`;
    } else if (modal.kind === 'link') {
      headerTitle = 'Product koppelen';
      headerIcon = 'mdi:link-variant';
      const info = modal.matchInfo;
      const options = info?.options ?? [];
      const currentId = info?.matched?.id ?? modal.currentProductId;
      const combined = mergeSearchOptions(modal.searchResults?.matches, modal.searchResults?.products);
      const fromMatches = modal.returnToMatches ? '1' : '0';
      const renderPickRow = (prod, isOption = false) => {
        const img = safeUrl(prod.image);
        const isCurrent = currentId != null && Number(prod.id) === Number(currentId);
        return `<div class="pick-row ${isCurrent ? 'active' : ''}">
          ${img ? `<img class="line-thumb" src="${esc(img)}" alt="" loading="lazy"/>` : '<div class="line-thumb-empty"><ha-icon icon="mdi:food-apple-outline" style="--mdc-icon-size:20px"></ha-icon></div>'}
          <div style="min-width:0">
            <div style="font-size:14px;font-weight:700">${esc(prod.title)}</div>
            <div class="muted" style="font-size:12.5px">${esc([prod.brand, prod.unit_size, prod.category].filter(Boolean).join(' · '))}</div>
            <div class="badges">
              ${prod.price_now != null ? `<span class="badge blue">${formatEuro(prod.price_now)}</span>` : ''}
              ${prod.bonus ? `<span class="badge bonus">${esc(prod.bonus)}</span>` : ''}
              ${isOption || prod.fromCatalog ? '<span class="badge green">Eerder gekocht</span>' : ''}
              ${isCurrent ? '<span class="badge green">Nu gekoppeld</span>' : ''}
            </div>
          </div>
          <button type="button" class="mini-btn" data-action="pick-product" data-product="${esc(modal.productName)}" data-product-id="${esc(prod.id)}" data-from-matches="${fromMatches}" ${modal.savingId ? 'disabled' : ''}>
            <ha-icon icon="mdi:check"></ha-icon>${modal.savingId === String(prod.id) ? 'Koppelen…' : isCurrent ? 'Gekoppeld' : 'Kies deze'}
          </button>
        </div>`;
      };
      content = `
        <div class="modal-section">
          <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap">
            <div>
              <div style="font-size:17px;font-weight:700">${esc(modal.productName)}</div>
              <div class="muted">${info ? `${esc(info.times_bought)}× gekocht${info.usual_price != null ? ` · meestal ${formatEuro(info.usual_price)}` : ''}` : 'Kies een passend AH-product of zoek hieronder zelf.'}</div>
            </div>
            ${info?.manual || currentId ? `<button type="button" class="mini-btn" data-action="reset-product" data-product="${esc(modal.productName)}" data-from-matches="${fromMatches}" ${modal.savingId ? 'disabled' : ''}><ha-icon icon="mdi:restore"></ha-icon>${modal.savingId === '__reset__' ? 'Herstellen…' : 'Automatisch'}</button>` : ''}
          </div>
          ${info?.matched ? `<div class="muted" style="font-size:13px">Huidige match: <b>${esc(info.matched.title)}</b> (#${esc(info.matched.id)})${info.manual ? ' · handmatig gekoppeld' : ''}</div>` : '<div class="muted" style="font-size:13px">Nog niet gekoppeld aan een AH-product.</div>'}
        </div>
        ${modal.loadingOptions ? '<div class="muted">Passende opties controleren…</div>' : options.length ? `
          <div class="modal-section">
            <b style="font-size:14px">Passende opties uit je eigen catalogus (${options.length})</b>
            <div class="pick-list">${options.map(opt => renderPickRow(opt, true)).join('')}</div>
          </div>` : ''}
        <div class="modal-section">
          <b style="font-size:14px">Zelf zoeken bij Albert Heijn</b>
          <div class="link-bar">
            <input class="input" type="search" placeholder="Zoekproduct (bijv. meester spekreepjes)…" value="${esc(modal.query)}" data-modal-input="link-query"/>
            <button type="button" class="chip-btn ${modal.boughtOnly ? 'on' : ''}" data-action="toggle-link-bought">Alleen eerder gekocht</button>
            <button type="button" class="refresh-btn" data-action="link-search" ${modal.loadingSearch ? 'disabled' : ''}>
              <ha-icon icon="mdi:magnify"></ha-icon>${modal.loadingSearch ? 'Zoeken…' : 'Zoeken'}
            </button>
          </div>
          ${modal.error ? `<div class="notice err">${esc(modal.error)}</div>` : ''}
          ${modal.loadingSearch
            ? '<div class="muted">Zoeken bij Albert Heijn…</div>'
            : combined.length
              ? `<div class="pick-list">${combined.map(prod => renderPickRow(prod, false)).join('')}</div>`
              : '<div class="muted">Geen resultaten gevonden. Probeer een andere zoekterm (bijv. merk of volledig woord).</div>'}
        </div>`;
    } else if (modal.kind === 'matches') {
      headerTitle = 'Productopties & onbekende regels';
      headerIcon = 'mdi:link-variant';
      if (modal.loading) {
        content = '<div class="empty">Kassabonregels met meerdere opties of zonder match worden geladen…</div>';
      } else if (modal.error) {
        content = `<div class="notice err">${esc(modal.error)}</div>`;
      } else if (!modal.items.length) {
        content = '<div class="notice">Alle herkende producten op je kassabonnen hebben een duidelijke match.</div>';
      } else {
        content = `
          <div class="muted">${modal.items.length} ${modal.items.length === 1 ? 'kassabonregel' : 'kassabonregels'} zonder match of met meerdere mogelijke producten. Kies direct een optie of zoek zelf.</div>
          ${modal.items.map(it => `
            <div class="modal-section">
              <div style="display:flex;justify-content:space-between;align-items:center;gap:10px;flex-wrap:wrap">
                <div>
                  <b style="font-size:15px">${esc(it.product)}</b>
                  <div class="muted" style="font-size:12.5px">${esc(it.times_bought)}× gekocht${it.usual_price != null ? ` · meestal ${formatEuro(it.usual_price)}` : ''}${it.matched ? ` · nu: ${esc(it.matched.title)}` : ' · nog niet gekoppeld'}</div>
                </div>
                <button type="button" class="mini-btn" data-action="link-product" data-product="${esc(it.product)}" data-product-id="${esc(it.matched?.id ?? '')}" data-from-matches="1">
                  <ha-icon icon="mdi:magnify"></ha-icon>Zelf zoeken
                </button>
              </div>
              ${it.options?.length ? `<div class="pick-list">${it.options.map(opt => {
                const img = safeUrl(opt.image);
                const isCur = it.matched?.id === opt.id;
                return `<div class="pick-row ${isCur ? 'active' : ''}">
                  ${img ? `<img class="line-thumb" src="${esc(img)}" alt="" loading="lazy"/>` : '<div class="line-thumb-empty"><ha-icon icon="mdi:food-apple-outline" style="--mdc-icon-size:20px"></ha-icon></div>'}
                  <div style="min-width:0">
                    <div style="font-size:13.5px;font-weight:700">${esc(opt.title)}</div>
                    <div class="muted" style="font-size:12px">${esc([opt.brand, opt.unit_size, opt.price_now != null ? formatEuro(opt.price_now) : null].filter(Boolean).join(' · '))}</div>
                  </div>
                  <button type="button" class="mini-btn" data-action="pick-product" data-product="${esc(it.product)}" data-product-id="${esc(opt.id)}" data-from-matches="1" ${modal.savingId ? 'disabled' : ''}>
                    <ha-icon icon="mdi:check"></ha-icon>${modal.savingId === String(opt.id) ? 'Koppelen…' : isCur ? 'Huidige' : 'Kies'}
                  </button>
                </div>`;
              }).join('')}</div>` : ''}
            </div>`).join('')}`;
      }
    } else if (modal.loading) {
      content = '<div class="empty">Productgegevens worden opgehaald bij Albert Heijn…</div>';
    } else if (modal.error) {
      content = `<div class="notice err">${esc(modal.error)}</div>`;
    } else {
      const p = extractProductDetails(modal.data, modal.productId);
      const img = safeUrl(p.image);
      const url = safeUrl(p.url);
      content = `
        <div class="modal-hero">
          ${img ? `<img class="modal-img" src="${esc(img)}" alt=""/>` : '<div class="thumb-empty" style="width:104px;height:104px"><ha-icon icon="mdi:food-apple-outline"></ha-icon></div>'}
          <div style="flex:1;min-width:200px;display:flex;flex-direction:column;gap:6px">
            <div style="font-size:20px;font-weight:700;line-height:1.25">${esc(p.title)}</div>
            <div class="muted">${esc([p.brand, p.unitSize, p.category].filter(Boolean).join(' · '))}</div>
            <div class="badges">
              ${p.priceNow != null ? `<span class="badge blue">${formatEuro(p.priceNow)}</span>` : ''}
              ${p.priceWas != null && p.priceWas !== p.priceNow ? `<span class="badge" style="text-decoration:line-through;opacity:0.65">${formatEuro(p.priceWas)}</span>` : ''}
              ${p.unitPrice ? `<span class="badge">${esc(p.unitPrice)}</span>` : ''}
              ${p.discount ? `<span class="badge bonus">${esc(p.discount)}</span>` : ''}
              ${p.discountUntil ? `<span class="badge">t/m ${formatDate(p.discountUntil)}</span>` : ''}
              ${p.nutriscore ? `<span class="badge green">Nutri-Score ${esc(p.nutriscore)}</span>` : ''}
              ${p.storeAvailable ? '<span class="badge green">In winkel</span>' : ''}
              ${p.onlineAvailable ? '<span class="badge blue">Online bestelbaar</span>' : ''}
            </div>
          </div>
        </div>
        ${p.summary ? `<div class="muted">${esc(p.summary)}</div>` : ''}
        ${p.highlights.length ? `<div class="badges">${p.highlights.map(hl => `<span class="badge">${esc(hl)}</span>`).join('')}</div>` : ''}
        ${p.descriptions.length ? `<div class="modal-section">${p.descriptions.map(d => `<div class="muted">${esc(d)}</div>`).join('')}</div>` : ''}
        ${p.netContents || p.minBestBeforeDays || p.origin || p.contactName ? `<div class="modal-section">
          <b style="font-size:14px">Productgegevens</b>
          <div class="kv">
            ${p.netContents ? `<div><span>Inhoud</span><b>${esc(p.netContents)}</b></div>` : ''}
            ${p.servingSize ? `<div><span>Portie</span><b>${esc(p.servingSize)}${p.servingsPerPackage ? ` (${esc(p.servingsPerPackage)} porties)` : ''}</b></div>` : ''}
            ${p.minBestBeforeDays ? `<div><span>Houdbaarheid</span><b>Min. ${esc(p.minBestBeforeDays)} dagen</b></div>` : ''}
            ${p.origin ? `<div><span>Herkomst</span><b>${esc(p.origin)}</b></div>` : ''}
            ${p.contactName ? `<div><span>Aanbieder</span><b>${esc([p.contactName, p.contactAddress].filter(Boolean).join(' · '))}</b></div>` : ''}
          </div>
        </div>` : ''}
        ${p.properties.length ? `<div class="badges">${p.properties.map(pr => `<span class="badge">${esc(pr)}</span>`).join('')}</div>` : ''}
        ${p.ingredients ? `<div class="modal-section"><b style="font-size:14px">Ingrediënten</b><div class="muted">${esc(p.ingredients)}</div></div>` : ''}
        ${p.allergensContains.length || p.allergensMayContain.length || p.allergensFreeFrom.length ? `<div class="modal-section">
          <b style="font-size:14px">Allergenen</b>
          ${p.allergensContains.length ? `<div class="badges">${p.allergensContains.map(a => `<span class="badge red">Bevat: ${esc(a)}</span>`).join('')}</div>` : ''}
          ${p.allergensMayContain.length ? `<div class="badges">${p.allergensMayContain.map(a => `<span class="badge bonus">Kan bevatten: ${esc(a)}</span>`).join('')}</div>` : ''}
          ${p.allergensFreeFrom.length ? `<div class="muted">Vrij van: ${esc(p.allergensFreeFrom.join(', '))}</div>` : ''}
        </div>` : ''}
        ${p.nutrients.length ? `<div class="modal-section">
          <b style="font-size:14px">${esc(p.nutritionTitle)}</b>
          <div class="kv">${p.nutrients.map(n => `<div><span>${esc(n.name ?? n.type ?? '')}</span><b>${esc(n.value ?? '')}</b></div>`).join('')}</div>
          ${p.nutritionRef ? `<div class="muted" style="font-size:12px">${esc(p.nutritionRef)}</div>` : ''}
        </div>` : ''}
        ${p.preparation.length ? `<div class="modal-section"><b style="font-size:14px">Bereiding</b>${p.preparation.map(line => `<div class="muted">${esc(line)}</div>`).join('')}</div>` : ''}
        ${p.storage.length ? `<div class="modal-section"><b style="font-size:14px">Bewaren</b>${p.storage.map(line => `<div class="muted">${esc(line)}</div>`).join('')}</div>` : ''}
        ${p.otherSorts.length ? `<div class="modal-section">
          <b style="font-size:14px">Andere varianten</b>
          <div class="item-actions">${p.otherSorts.map(s => `<button type="button" class="mini-btn" data-action="open-product" data-product-id="${esc(s.id)}">${esc(s.title)}${s.unitSize ? ` (${esc(s.unitSize)})` : ''}</button>`).join('')}</div>
        </div>` : ''}
        <div class="item-actions">
          <button type="button" class="mini-btn" data-action="add-todo" data-item="${esc(p.title)}">
            <ha-icon icon="${this._isOnTodoList(p.title) ? 'mdi:check' : 'mdi:cart-plus'}"></ha-icon>${this._isOnTodoList(p.title) ? 'Op boodschappenlijst' : '+ Boodschappenlijst'}
          </button>
          ${modal.receiptProduct ? `<button type="button" class="mini-btn" data-action="link-product" data-product="${esc(modal.receiptProduct)}" data-product-id="${esc(p.id)}"><ha-icon icon="mdi:link-variant"></ha-icon>Koppeling wijzigen</button>` : ''}
          ${url ? `<a class="mini-btn" href="${esc(url)}" target="_blank" rel="noopener noreferrer"><ha-icon icon="mdi:open-in-new"></ha-icon>Open op ah.nl</a>` : ''}
        </div>`;
    }

    const root = this._ensureModalHost();
    root.innerHTML = `<div class="modal-back">
      <div class="modal" role="dialog" aria-modal="true">
        <div class="modal-head">
          <span class="card-title"><ha-icon icon="${headerIcon}"></ha-icon>${headerTitle}</span>
          <button type="button" class="modal-close" data-action="close-modal" aria-label="Sluiten">✕</button>
        </div>
        ${content}
      </div>
    </div>`;
  }
}

if (typeof customElements !== 'undefined' && !customElements.get('huis-albert-heijn')) {
  customElements.define('huis-albert-heijn', HuisAlbertHeijn);
}
