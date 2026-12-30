// Tests voor de helpers en EAN-13 barcodegenerator in albert-heijn.js.
// Draaien met: node --test dashboard/www/albert-heijn.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import {
  aggregateReceiptLines,
  computeReceiptStats,
  dutchDateParts,
  ean13CheckDigit,
  encodeEan13Bits,
  extractAhModel,
  extractProductDetails,
  filterHabits,
  filterOffers,
  filterProducts,
  filterReceiptsByPeriod,
  findMatchingOffer,
  findMatchingProduct,
  formatCategories,
  formatSegmentLabel,
  isItemOnList,
  mergeSearchOptions,
  monthRows,
  renderEan13Svg,
  safeUrl,
  segmentToneClass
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
  assert.equal(formatSegmentLabel('AH'), 'AH');
  assert.equal(formatSegmentLabel('AH_ONLINE_ONLY'), 'AH Online');
  assert.equal(formatSegmentLabel('ETOS'), 'Etos');
  assert.equal(formatSegmentLabel('FESTIVE_FAVOURITE'), 'Feestfavorieten');
  assert.equal(formatSegmentLabel('GALL_CUSTOMER_CARD'), 'Gall & Gall (Klantenkaart)');
  assert.equal(formatSegmentLabel('GALL_CUSTOMER_CARD', true), 'Gall & Gall');
  assert.equal(segmentToneClass('ETOS'), 'seg-etos');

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

test('extractProductDetails verwerkt het echte get_product-antwoord inclusief voedingswaarden en varianten', () => {
  const details = extractProductDetails({
    id: 597760,
    title: 'AH Excellent Verse pinsa caprese',
    brand: 'AH Excellent',
    salesUnitSize: '360 g',
    category: 'Maaltijden, salades/Verse Pizza',
    icons: ['NUTRISCORE_C'],
    highlights: ['Italiaanse receptuur'],
    priceV2: {
      now: { amount: 5.99 },
      was: { amount: 5.99 },
      discount: { description: '2 voor 10.00', availability: { endDate: '2026-12-27' } },
      unitInfo: { description: 'KG', price: { amount: 16.64 } }
    },
    imagePack: [{ large: { url: 'https://static.ah.nl/pinsa.webp' } }],
    tradeItem: {
      ingredients: { statement: 'Ingrediënten: tarwebloem', allergens: { contains: ['Melk', 'Tarwe'] } },
      nutritions: [{ servingSize: '100.0 Gram', nutrients: [{ name: 'Energie', value: '995.0 kJ' }] }]
    },
    otherSorts: [{ id: 597761, title: 'AH Excellent Verse pinsa spek ui', salesUnitSize: '375 g' }]
  });
  assert.equal(details.id, 597760);
  assert.equal(details.nutriscore, 'C');
  assert.equal(details.discount, '2 voor 10.00');
  assert.equal(details.ingredients, 'Ingrediënten: tarwebloem');
  assert.deepEqual(details.allergensContains, ['Melk', 'Tarwe']);
  assert.equal(details.nutrients[0].value, '995.0 kJ');
  assert.equal(details.otherSorts[0].id, 597761);
  assert.equal(details.url, 'https://www.ah.nl/producten/product/wi597760');
});

test('findMatchingProduct en findMatchingOffer koppelen verkorte bonnamen aan producten en aanbiedingen', () => {
  const products = [
    { id: 536152, title: 'AH Biologisch Witte landbollen', category: 'Bakkerij/Afbakbroodjes wit, mix' },
    { id: 526382, title: "Lay's Paprika", category: 'Borrel, chips, snacks/Paprika chips' }
  ];
  assert.equal(findMatchingProduct('WITTE BOLLEN', 'Brood, bakkerij', products)?.id, 536152);
  assert.equal(findMatchingProduct('PAPRIKA', 'Borrel, chips, snacks', products)?.id, 526382);
  assert.equal(findMatchingProduct('LIPTON SPARK', 'Frisdrank', products), null);

  const offers = [
    { id: 'FREE5226_F', title: 'Red Bull: gratis bezorging bij 12 euro', image: 'https://static.ah.nl/redbull.png' }
  ];
  assert.equal(findMatchingOffer('RED BULL', offers)?.id, 'FREE5226_F');
});

test('dutchDateParts, filterReceiptsByPeriod en computeReceiptStats berekenen tijden, weekdagen en records', () => {
  const thursday = dutchDateParts('2026-12-17T17:29:00+01:00');
  assert.equal(thursday.weekday, 3); // donderdag (0=ma)
  assert.equal(thursday.hour, 17);
  assert.equal(thursday.day, '2026-12-17');

  const receipts = [
    { id: 'r1', date: '2026-12-21T18:10:00+01:00', store: 'Veenslag 7, VEENENDAAL', total: 62.5, discount: 7.5, products: 14 },
    { id: 'r2', date: '2026-12-17T17:29:00+01:00', store: 'Veenslag 7, Veenendaal', total: 112.26, discount: 5.73, products: 17 },
    { id: 'r3', date: '2026-12-17T17:05:00+01:00', store: 'Centrum', total: 9.8, discount: 0, products: 3 }
  ];
  const now = Date.parse('2026-12-22T16:50:00+01:00');
  assert.equal(filterReceiptsByPeriod(receipts, 'week', now).length, 1);
  assert.equal(filterReceiptsByPeriod(receipts, '7d', now).length, 3);

  const stats = computeReceiptStats(receipts, now);
  assert.equal(stats.count, 3);
  assert.equal(stats.peakHour.hour, 17);
  assert.equal(stats.peakDay.dayIndex, 3);
  assert.equal(stats.biggestReceipt.id, 'r2');
  assert.equal(stats.bestDiscountReceipt.id, 'r1');
  assert.equal(stats.stores.length, 2);
  assert.equal(stats.stores[0].store, 'Veenslag 7, Veenendaal');
  assert.equal(stats.stores[0].count, 2);
  assert.equal(stats.basketSizes[0].count, 1); // < 15
  assert.equal(stats.basketSizes[2].count, 2); // 50+
});

test('aggregateReceiptLines telt gekochte aantallen en bestedingen per product op en slaat statiegeld over', () => {
  const agg = aggregateReceiptLines([
    {
      lines: [
        { product: 'WITTE BOLLEN', quantity: 2, amount: 3.98, bonus: false, category: 'Brood, bakkerij', product_id: 536152 },
        { product: 'STATIEGELD', quantity: 1, amount: 0.25, bonus: false, category: 'Statiegeld', product_id: null }
      ]
    },
    {
      lines: [
        { product: 'WITTE BOLLEN', quantity: 1, amount: 1.99, bonus: true, category: 'Brood, bakkerij', product_id: 536152 },
        { product: 'GOEDEMORGEN', quantity: 7, amount: 12.53, bonus: false, category: 'Overig', product_id: null }
      ]
    }
  ]);
  assert.equal(agg.uniqueProducts, 2);
  assert.equal(agg.topByCount[0].product, 'GOEDEMORGEN');
  assert.equal(agg.topByCount[0].quantity, 7);
  assert.equal(agg.topByCount[1].quantity, 3);
  assert.equal(agg.topByCount[1].times, 2);
  assert.equal(agg.topBySpent[0].product, 'GOEDEMORGEN');
});

test('isItemOnList vergelijkt actuele items op de boodschappenlijst zonder oude staat te bewaren', () => {
  const open = [{ summary: 'Witte bollen' }, { summary: 'AH Volle melk' }];
  assert.equal(isItemOnList('witte  bollen', open), true);
  assert.equal(isItemOnList('Melk', open), false);
  assert.equal(isItemOnList('Witte bollen', []), false);
});

test('mergeSearchOptions combineert catalogusmatches en live AH-resultaten zonder dubbele IDs', () => {
  const merged = mergeSearchOptions(
    [{ id: 20, title: 'AH Witte bollen 6st' }],
    [
      { id: 20, title: 'AH Witte bollen 6st' },
      { id: 21, title: 'AH Witte bollen 10st' }
    ]
  );
  assert.equal(merged.length, 2);
  assert.equal(merged[0].id, 20);
  assert.equal(merged[0].fromCatalog, true);
  assert.equal(merged[1].id, 21);
  assert.equal(merged[1].fromCatalog, false);
  assert.deepEqual(mergeSearchOptions(null, undefined), []);
});
