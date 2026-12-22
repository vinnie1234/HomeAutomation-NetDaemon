// Tests voor de helpers en EAN-13 barcodegenerator in albert-heijn.js.
// Draaien met: node --test dashboard/www/albert-heijn.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import {
  ean13CheckDigit,
  encodeEan13Bits,
  extractAhModel,
  filterHabits,
  filterOffers,
  filterProducts,
  formatCategories,
  monthRows,
  renderEan13Svg,
  safeUrl
} from './albert-heijn.js';

test('ean13CheckDigit en encodeEan13Bits genereren geldige 95-bit barcodes voor de Bonuskaart', () => {
  assert.equal(ean13CheckDigit('262069599718'), 8);
  const encoded = encodeEan13Bits('2620695997188');
  assert.ok(encoded);
  assert.equal(encoded.code, '2620695997188');
  assert.equal(encoded.bits.length, 95);
  assert.ok(encoded.bits.startsWith('101'));
  assert.equal(encoded.bits.slice(45, 50), '01010');
  assert.ok(encoded.bits.endsWith('101'));

  // Ongeldig controlecijfer of lengte wordt geweigerd
  assert.equal(encodeEan13Bits('2620695997189'), null);
  assert.equal(encodeEan13Bits('12345'), null);
});

test('renderEan13Svg levert een geldige witte SVG met barcodebalken op', () => {
  const svg = renderEan13Svg('2620695997188');
  assert.match(svg, /^<svg xmlns="http:\/\/www\.w3\.org\/2000\/svg" viewBox="0 0 115 56"/);
  assert.ok(svg.includes('262069'));
  assert.ok(svg.includes('5997188'.slice(1)));
  assert.ok(svg.endsWith('</svg>'));
});

test('monthRows combineert en sorteert uitgaven en besparingen en slaat lege beginmaanden over', () => {
  const rows = monthRows(
    { '2026-01': 0, '2026-06': 113.58, '2026-07': 440.65 },
    { '2026-01': 0, '2026-06': 10.31, '2026-07': 49.7 }
  );
  assert.equal(rows.length, 2);
  assert.equal(rows[0].month, '2026-06');
  assert.equal(rows[0].spent, 113.58);
  assert.equal(rows[0].saved, 10.31);
  assert.equal(rows[1].month, '2026-07');
});

test('formatCategories sorteert aflopend en berekent aandelen', () => {
  const cats = formatCategories({ Overig: 75, Zuivel: 25, Leeg: 0 });
  assert.equal(cats.length, 2);
  assert.equal(cats[0].name, 'Overig');
  assert.equal(cats[0].share, 75);
  assert.equal(cats[1].name, 'Zuivel');
  assert.equal(cats[1].share, 25);
});

test('filterOffers, filterHabits en filterProducts filteren op zoektekst, categorie en bonus', () => {
  const offers = [
    { title: 'Lay’s Paprika', category: 'Borrel', segment: 'AH', activated: false, label: '1+1 gratis' },
    { title: 'Alpro drink', category: 'Zuivel', segment: 'BONUS_BOX', activated: true, label: '40% korting' }
  ];
  assert.equal(filterOffers(offers, { query: 'paprika' }).length, 1);
  assert.equal(filterOffers(offers, { category: 'Zuivel', onlyActivated: true }).length, 1);
  assert.equal(filterOffers(offers, { segment: 'AH' }).length, 1);

  const habits = [
    { product: 'Witte bollen', category: 'Brood', times_bought: 37, next_due: '2026-12-21', regular: true, in_bonus: false },
    { product: 'Paprika', category: 'Groente', times_bought: 5, next_due: '2026-12-19', regular: false, in_bonus: true }
  ];
  assert.equal(filterHabits(habits, { onlyBonus: true }).length, 1);
  assert.equal(filterHabits(habits, { onlyRegular: true }).length, 1);
  assert.equal(filterHabits(habits, { sort: 'count' })[0].product, 'Witte bollen');

  const products = [
    { title: 'AH Eieren', category: 'Zuivel, eieren/Eieren', bonus: null },
    { title: 'Lay’s Naturel', category: 'Borrel/Chips', bonus: '1+1 gratis' }
  ];
  assert.equal(filterProducts(products, { onlyBonus: true }).length, 1);
  assert.equal(filterProducts(products, { category: 'Zuivel, eieren' }).length, 1);
});

test('extractAhModel ontdekt huishoudsensoren en accounts dynamisch', () => {
  const model = extractAhModel({
    'sensor.albert_heijn_huishouden_bonusweek': { state: '52' },
    'sensor.albert_heijn_vincent_account': { state: 'Vincent' },
    'binary_sensor.albert_heijn_vincent_ah_premium': { state: 'on' },
    'sensor.albert_heijn_carleen_account': { state: 'Carleen' }
  });
  assert.equal(model.household.bonusweek.state, '52');
  assert.equal(model.accounts.length, 2);
  assert.deepEqual(model.accounts.map(a => a.slug), ['carleen', 'vincent']);
  assert.equal(model.accounts[1].premium.state, 'on');
});

test('safeUrl accepteert alleen http/https', () => {
  assert.equal(safeUrl('https://www.ah.nl/bonus'), 'https://www.ah.nl/bonus');
  assert.equal(safeUrl('javascript:alert(1)'), null);
  assert.equal(safeUrl(null), null);
});
