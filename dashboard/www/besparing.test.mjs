// Tests voor de rekenregels in besparing.js. Draaien met: node --test dashboard/www/besparing.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { IDS, HOUR, EARLIEST_START, LATEST_END, hoursFrom, solarSummary, priceUsage, washRuns, analyseRun, washSummary, dutch, delta, deltaText, perDay, unequalLength, metricsOf } from './besparing.js';

const near = (actual, expected, message) => assert.ok(Math.abs(actual - expected) < 1e-9, `${message ?? ''} ${actual} is niet ${expected}`);

// Dinsdag 10 november 2026: winter, Nederland is UTC+1. Het uur van de klok (0 tot en met 23) op die dag.
const at = (hour, day = 10) => Date.UTC(2026, 10, day, hour - 1);

/** Een uur zoals hoursFrom ze maakt; wat niet is opgegeven is 0, de prijs is 0,30 en de marktprijs 0,10. */
const hour = (clock, fields = {}, day = 10) => ({ t: at(clock, day), imp: 0, exp: 0, pv: 0, price: 0.3, market: 0.1, wash: 0, ...fields });

/** Alle 24 uren van een dag, met per uur eventueel afwijkende velden. */
const fullDay = (perHour = {}, day = 10) => Array.from({ length: 24 }, (_, h) => hour(h, perHour[h] ?? {}, day));

test('de Nederlandse dag en het uur, ook rond middernacht', () => {
  assert.deepEqual(dutch(Date.UTC(2026, 10, 10, 22, 59)), { day: '2026-11-10', hour: 23 });
  assert.deepEqual(dutch(Date.UTC(2026, 10, 10, 23, 0)), { day: '2026-11-11', hour: 0 });
  assert.deepEqual(dutch(Date.UTC(2026, 6, 10, 22, 0)), { day: '2026-07-11', hour: 0 }, 'zomertijd is UTC+2');
});

// ---- hoursFrom

test('hoursFrom: alleen uren waarin alles bekend is, op tijd gesorteerd', () => {
  const t = at(10);
  const stats = {
    [IDS.import]: [{ start: t + HOUR, change: 1 }, { start: t, change: 2 }],
    [IDS.export]: [{ start: t, change: 0.5 }, { start: t + HOUR, change: 0 }],
    [IDS.solar]: [{ start: t, change: 1 }, { start: t + HOUR, change: 0 }],
    [IDS.price]: [{ start: t, mean: 0.4 }], // geen prijs voor het tweede uur
    [IDS.market]: [{ start: t, mean: 0.2 }, { start: t + HOUR, mean: 0.2 }]
  };

  const hours = hoursFrom(stats);

  assert.equal(hours.length, 1);
  assert.deepEqual(hours[0], { t, imp: 2, exp: 0.5, pv: 1, price: 0.4, market: 0.2, wash: 0 });
});

test('hoursFrom: een teller die terugspringt is geen negatief verbruik, en een begintijd mag in seconden of tekst', () => {
  const t = at(10);
  const stats = {
    [IDS.import]: [{ start: t / 1000, change: -5 }],
    [IDS.export]: [{ start: new Date(t).toISOString(), change: 0 }],
    [IDS.solar]: [{ start: t, change: 0 }],
    [IDS.price]: [{ start: t, mean: 0.4 }],
    [IDS.market]: [{ start: t, mean: 0.2 }],
    [IDS.wash]: [{ start: t, change: 0.3 }]
  };

  const [h] = hoursFrom(stats);

  assert.equal(h.imp, 0);
  assert.equal(h.wash, 0.3);
});

// ---- zonnepanelen

test('solarSummary: zelf gebruikt is opgewekt min teruggeleverd, en telt tegen de stroomprijs van dat uur', () => {
  const hours = [hour(12, { pv: 1, exp: 0.4, price: 0.3, market: 0.1 }), hour(19, { imp: 2, price: 0.4 })];

  const s = solarSummary(hours);

  near(s.pv, 1); near(s.selfUsed, 0.6); near(s.exported, 0.4); near(s.imported, 2);
  near(s.saved, 0.6 * 0.3);
  near(s.exportValue, 0.4 * 0.1);
  near(s.cost, 2 * 0.4);
  near(s.withoutSolar, 0.8 + 0.18);
  near(s.selfShare, 0.6);
  near(s.homeShare, 0.6 / 2.6);
});

test('solarSummary: meer teruggeleverd dan opgewekt (meetverschil) is geen negatieve besparing', () => {
  const s = solarSummary([hour(12, { pv: 0.5, exp: 0.7 })]);

  assert.equal(s.selfUsed, 0);
  assert.equal(s.saved, 0);
});

test('solarSummary: zonder opwek is er niets om een aandeel van te nemen', () => {
  const s = solarSummary([hour(12, { imp: 1 })]);

  assert.equal(s.selfShare, null);
  assert.equal(s.saved, 0);
});

// ---- slim verbruiken

test('priceUsage: afname in dure uren is duurder dan het gemiddelde uurtarief', () => {
  const hours = [hour(3, { imp: 1, price: 0.2 }), hour(19, { imp: 3, price: 0.4 })];

  const u = priceUsage(hours);

  near(u.paid, (0.2 + 1.2) / 4);
  near(u.average, 0.3);
  near(u.effect, 4 * (0.3 - 0.35)); // negatief: duurder
});

test('priceUsage: afname in goedkope uren levert iets op', () => {
  const u = priceUsage([hour(3, { imp: 3, price: 0.2 }), hour(19, { imp: 1, price: 0.4 })]);

  assert.ok(u.effect > 0);
});

test('priceUsage: zonder afname is er niets te zeggen', () => {
  assert.equal(priceUsage([hour(3, { price: 0.2 })]), null);
  assert.equal(priceUsage([]), null);
});

// ---- wasbeurten vinden

test('washRuns: uren achter elkaar zijn een beurt, een pauze van een uur hoort erbij, twee uur niet', () => {
  const hours = fullDay({ 9: { wash: 0.4 }, 10: { wash: 0.1 }, 12: { wash: 0.1 }, 15: { wash: 0.3 }, 16: { wash: 0.2 } });

  const runs = washRuns(hours);

  assert.equal(runs.length, 2);
  assert.equal(runs[0].first, at(9));
  assert.equal(runs[0].length, 4);
  assert.deepEqual(runs[0].profile, [0.4, 0.1, 0, 0.1]);
  assert.equal(runs[1].first, at(15));
  assert.equal(runs[1].length, 2);
});

test('washRuns: een uurtje stroom onder de drempel is geen beurt', () => {
  assert.equal(washRuns(fullDay({ 9: { wash: 0.02 } })).length, 0);
});

test('washRuns: een beurt waarvan een uur geen prijs heeft kan niet beoordeeld worden en valt weg', () => {
  const hours = fullDay({ 9: { wash: 0.4 }, 10: { wash: 0.1 }, 11: { wash: 0.1 } }).filter(h => h.t !== at(10));

  assert.equal(washRuns(hours).length, 0);
});

// ---- een beurt op een ander moment

/** Een dag met dure uren (0,40) en daarbinnen goedkope (0,10) op de gegeven uren. */
const dayWithCheap = (cheapHours, extra = {}) =>
  fullDay(Object.fromEntries(Array.from({ length: 24 }, (_, h) => [h, { price: cheapHours.includes(h) ? 0.1 : 0.4, ...(extra[h] ?? {}) }])));

test('analyseRun: de beurt gaat naar het goedkoopste blok van dezelfde dag, in één stuk', () => {
  const hours = dayWithCheap([13, 14], { 9: { wash: 1 }, 10: { wash: 1 }, 9.5: {} });
  hours.find(h => h.t === at(9)).imp = 1; hours.find(h => h.t === at(10)).imp = 1;
  const [run] = washRuns(hours);

  const result = analyseRun(hours, run);

  near(result.actual, 2 * 0.4);
  near(result.best, 2 * 0.1);
  assert.equal(result.bestStart, at(13));
  near(result.saving, 0.6);
  near(result.kwh, 2);
});

test('analyseRun: voor 08:00 en na middernacht telt niet, ook als het daar goedkoper is', () => {
  const hours = dayWithCheap([2, 3, 22, 23], { 9: { wash: 1, imp: 1 }, 10: { wash: 1, imp: 1 } });
  const [run] = washRuns(hours);

  const result = analyseRun(hours, run);

  // 22:00 is het laatste uur met een blok van twee uur dat voor middernacht klaar is: 22 + 2 = 24
  assert.equal(dutch(result.bestStart).hour, 22);
  near(result.best, 2 * 0.1);
  assert.ok(EARLIEST_START === 8 && LATEST_END === 24);
});

test('analyseRun: een blok van drie uur past niet meer om 22:00, dan is 21:00 het laatste', () => {
  const hours = dayWithCheap([21, 22, 23], { 9: { wash: 1, imp: 1 }, 10: { wash: 1, imp: 1 }, 11: { wash: 1, imp: 1 } });
  const [run] = washRuns(hours);

  assert.equal(dutch(analyseRun(hours, run).bestStart).hour, 21);
});

test('analyseRun: een andere dag telt niet, ook als die goedkoper is', () => {
  const today = dayWithCheap([], { 9: { wash: 1, imp: 1 } });
  const tomorrow = fullDay(Object.fromEntries(Array.from({ length: 24 }, (_, h) => [h, { price: 0.01 }])), 11);
  const hours = [...today, ...tomorrow];
  const [run] = washRuns(hours);

  const result = analyseRun(hours, run);

  assert.equal(dutch(result.bestStart).day, '2026-11-10');
});

test('analyseRun: draaide hij al op het goedkoopste moment, dan is er niets te besparen', () => {
  const hours = dayWithCheap([9, 10], { 9: { wash: 1, imp: 1 }, 10: { wash: 1, imp: 1 } });
  const [run] = washRuns(hours);

  const result = analyseRun(hours, run);

  assert.equal(result.saving, 0);
  assert.equal(result.bestStart, at(9));
});

test('analyseRun: een uur met zonnestroom over kost alleen de gemiste teruglevering', () => {
  const hours = dayWithCheap([], { 9: { wash: 0.3, imp: 0.3 }, 12: { exp: 0.5, pv: 0.5 } });
  const [run] = washRuns(hours);

  const result = analyseRun(hours, run);

  assert.equal(result.bestStart, at(12));
  near(result.actual, 0.3 * 0.4);
  near(result.best, 0.3 * 0.1, 'de marktprijs van dat uur');
});

test('analyseRun: is de zonnestroom die over was kleiner dan de beurt, dan betaal je voor de rest de stroomprijs', () => {
  const hours = dayWithCheap([], { 9: { wash: 1, imp: 1 }, 12: { exp: 0.25, pv: 0.25 } });
  const [run] = washRuns(hours);

  const result = analyseRun(hours, run);

  near(result.best, 0.25 * 0.1 + 0.75 * 0.4);
});

test('analyseRun: de stroom van de beurt zelf telt niet als zonnestroom die over was', () => {
  // Het huis haalt precies wat de wasmachine gebruikt van het net: zonder wasmachine was er niets over
  const hours = dayWithCheap([], { 9: { wash: 1, imp: 1 } });
  const [run] = washRuns(hours);

  near(analyseRun(hours, run).actual, 0.4);
});

test('analyseRun: een beurt waarvan een mogelijk moment geen prijs heeft slaat dat moment over', () => {
  const hours = dayWithCheap([13, 14], { 9: { wash: 1, imp: 1 }, 10: { wash: 1, imp: 1 } }).filter(h => h.t !== at(14));
  const [run] = washRuns(hours);

  const result = analyseRun(hours, run);

  assert.notEqual(result.bestStart, at(13), '13:00 heeft een buurman zonder gegevens');
  assert.ok(result.saving >= 0);
});

// ---- samenvatting

test('washSummary: de beurten van vandaag tellen nog niet mee, die van eerdere dagen wel', () => {
  const yesterday = dayWithCheap([13, 14], { 9: { wash: 1, imp: 1 }, 10: { wash: 1, imp: 1 } });
  const today = dayWithCheap([13, 14], { 9: { wash: 1, imp: 1 }, 10: { wash: 1, imp: 1 } }).map(h => ({ ...h, t: h.t + 24 * HOUR }));
  const now = at(15, 11);

  const summary = washSummary([...yesterday, ...today], now);

  assert.equal(summary.runs.length, 1);
  near(summary.kwh, 2);
  near(summary.actual, 0.8);
  near(summary.best, 0.2);
  near(summary.saving, 0.6);
});

// ---- vergelijken

test('delta: hoger is beter bij een besparing, lager bij kosten, en zonder oordeel blijft het neutraal', () => {
  assert.equal(delta(12, 10, 'higher').tone, 'good');
  assert.equal(delta(8, 10, 'higher').tone, 'bad');
  assert.equal(delta(8, 10, 'lower').tone, 'good');
  assert.equal(delta(12, 10, 'lower').tone, 'bad');
  assert.equal(delta(12, 10, null).tone, 'neutral');
  assert.equal(delta(10, 10, 'higher').tone, 'neutral');
});

test('delta: het verschil en het percentage, en niets als een kant ontbreekt of de ander nul is', () => {
  const d = delta(12, 10, 'higher');
  near(d.diff, 2);
  near(d.pct, 0.2);
  assert.equal(delta(5, 0, 'higher').pct, null);
  assert.equal(delta(null, 3), null);
  assert.equal(delta(3, undefined), null);
  assert.equal(delta(NaN, 3), null);
  near(delta(8, 10, 'lower').pct, -0.2);
});

test('deltaText: een teken, het bedrag en het percentage; procentpunten voor een aandeel', () => {
  const euro = v => `€ ${v.toFixed(2)}`;
  assert.equal(deltaText(delta(12, 10, 'higher'), euro), '+ € 2.00 (+20%)');
  assert.equal(deltaText(delta(8, 10, 'higher'), euro), '− € 2.00 (−20%)');
  assert.equal(deltaText(delta(10, 10, 'higher'), euro), '€ 0.00');
  assert.equal(deltaText(delta(0.6, 0.5, 'higher'), v => `${Math.round(v * 100)}%`, true), '+ 10 pp');
  assert.equal(deltaText(null, euro), '–');
});

test('perDay: een waarde per dag uit het aantal uur met gegevens', () => {
  near(perDay(12, 48), 6);
  assert.equal(perDay(12, 0), null);
  assert.equal(perDay(null, 48), null);
});

test('unequalLength: periodes die meer dan 5% in lengte verschillen zijn niet direct te vergelijken', () => {
  assert.equal(unequalLength(168, 168), false);
  assert.equal(unequalLength(168, 160), false);
  assert.equal(unequalLength(168, 100), true);
  assert.equal(unequalLength(0, 0), false);
});

test('metricsOf: de kaarten van een periode uit de uren, met het aantal uren', () => {
  const hours = [hour(12, { pv: 1, exp: 0.4 }), hour(19, { imp: 2, price: 0.4 })];

  const m = metricsOf(hours, at(12, 20));

  assert.equal(m.hours, 2);
  near(m.solar.saved, 0.6 * 0.3);
  assert.ok(m.usage.paid > 0);
  assert.equal(m.wash.runs.length, 0);
});
