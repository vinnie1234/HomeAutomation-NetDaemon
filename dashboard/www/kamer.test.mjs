// Tests voor de rekenregels in kamer.js. Draaien met: node --test dashboard/www/kamer.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { PRICE_ID, HOUR, deviceTotals, change } from './kamer.js';

const near = (actual, expected, message) => assert.ok(Math.abs(actual - expected) < 1e-9, `${message ?? ''} ${actual} is niet ${expected}`);

const T0 = Date.UTC(2026, 10, 10, 0); // het begin van de periode in de tests
const DEVICES = [['Plafond', 'sensor.plafond_power', 'sensor.plafond_energy'], ['Gamehoek', 'sensor.game_power', 'sensor.game_energy']];
const rows = (field, values, offset = 0) => values.map((v, i) => ({ start: T0 + (offset + i) * HOUR, [field]: v }));

test('deviceTotals: verbruik, kosten tegen de prijs van elk uur, gemiddeld vermogen en piek', () => {
  const stats = {
    'sensor.plafond_energy': rows('change', [0.1, 0.3, 0.2, 0.0]),
    'sensor.game_energy': rows('change', [1, 0, 0, 0]),
    [PRICE_ID]: rows('mean', [0.2, 0.4, 0.3, 0.3])
  };

  const t = deviceTotals(DEVICES, stats, { start: T0, until: T0 + 4 * HOUR });

  const plafond = t.rows[0];
  near(plafond.kwh, 0.6);
  near(plafond.cost, 0.1 * 0.2 + 0.3 * 0.4 + 0.2 * 0.3);
  near(plafond.avgW, 150); // 0,6 kWh in 4 uur
  near(plafond.peakW, 300);
  assert.equal(plafond.peakAt, T0 + HOUR);
  near(t.rows[1].kwh, 1);
  near(t.kwh, 1.6);
  near(t.cost, plafond.cost + 0.2);
  assert.equal(t.covered, 1);
  near(t.hours, 4);
});

test('deviceTotals: een uur buiten de periode telt niet mee, het eerste uur wel en het laatste (waarin de periode eindigt) niet', () => {
  const stats = { 'sensor.plafond_energy': rows('change', [5, 1, 1, 5]), [PRICE_ID]: rows('mean', [1, 1, 1, 1]) };

  const t = deviceTotals(DEVICES, stats, { start: T0 + HOUR, until: T0 + 3 * HOUR });

  near(t.rows[0].kwh, 2);
});

test('deviceTotals: uren zonder prijs tellen voor het verbruik maar niet voor de kosten, en dat staat in de dekking', () => {
  const stats = {
    'sensor.plafond_energy': rows('change', [1, 1, 1, 1]),
    [PRICE_ID]: rows('mean', [0.5, 0.5], 2) // alleen de laatste twee uur hebben een prijs
  };

  const t = deviceTotals(DEVICES, stats, { start: T0, until: T0 + 4 * HOUR });

  near(t.rows[0].kwh, 4);
  near(t.rows[0].cost, 1);
  near(t.covered, 0.5);
});

test('deviceTotals: een teller die terugspringt is geen negatief verbruik, een ontbrekende waarde is nul', () => {
  const stats = { 'sensor.plafond_energy': [{ start: T0, change: -3 }, { start: T0 + HOUR, change: null }, { start: T0 + 2 * HOUR, change: 0.5 }] };

  const t = deviceTotals(DEVICES, stats, { start: T0, until: T0 + 3 * HOUR });

  near(t.rows[0].kwh, 0.5);
});

test('deviceTotals: een apparaat zonder statistieken is gewoon nul, en zonder verbruik is er geen dekking om te noemen', () => {
  const t = deviceTotals(DEVICES, {}, { start: T0, until: T0 + 3 * HOUR });

  assert.equal(t.rows.length, 2);
  assert.equal(t.kwh, 0);
  assert.equal(t.covered, null);
  assert.equal(t.rows[0].peakAt, null);
});

test('deviceTotals: de begintijd mag in seconden of tekst zijn', () => {
  const stats = { 'sensor.plafond_energy': [{ start: new Date(T0).toISOString(), change: 1 }, { start: (T0 + HOUR) / 1000, change: 1 }], [PRICE_ID]: [{ start: T0, mean: 1 }] };

  near(deviceTotals(DEVICES, stats, { start: T0, until: T0 + 2 * HOUR }).rows[0].kwh, 2);
});

test('change: meer verbruik is slechter, minder beter, en gelijk blijft gelijk', () => {
  assert.deepEqual(change(12, 10), { text: '+20%', tone: 'bad' });
  assert.deepEqual(change(8, 10), { text: '−20%', tone: 'good' });
  assert.deepEqual(change(10, 10), { text: '=', tone: 'neutral' });
});

test('change: ten opzichte van niets is er geen percentage, en zonder vergelijking niets', () => {
  assert.deepEqual(change(3, 0), { text: '+', tone: 'bad' });
  assert.deepEqual(change(3, null), { text: '–', tone: 'neutral' });
});

test('specFor: de periode van het detail volgt de periode van de kamerkaart', async () => {
  const { specFor } = await import('./kamer.js');
  assert.deepEqual(specFor('dag'), { spec: { kind: 'dag', offset: 0 }, compare: { mode: 'uit' } });
  assert.deepEqual(specFor('jaar').spec, { kind: 'jaar', offset: 0 });
  const days = key => { const { spec } = specFor(key); return (Date.UTC(...spec.to.split('-').map((x, i) => i === 1 ? x - 1 : +x)) - Date.UTC(...spec.from.split('-').map((x, i) => i === 1 ? x - 1 : +x))) / 86400000 + 1; };
  assert.equal(specFor('week').spec.kind, 'eigen');
  assert.equal(days('week'), 7);
  assert.equal(days('maand'), 30);
});
