// Tests voor de rekenregels in perioden.js. Draaien met: node --test dashboard/www/perioden.test.mjs
// De periodes zijn in de tijd van de klok; de tijdzone wordt hier vastgezet, zodat de tests overal hetzelfde uitkomen.
process.env.TZ = 'Europe/Amsterdam';

import test from 'node:test';
import assert from 'node:assert/strict';
import { rangeOf, previousOf, labelOf, spanOf, isoWeek, parseDate, isoDate, lastDays, daysIn } from './perioden.js';

// Woensdag 2 december 2026, half drie 's middags (winter)
const NOW = new Date(2026, 11, 2, 14, 30);
const at = (y, m, d, h = 0) => new Date(y, m - 1, d, h).getTime();

test('de tijdzone staat goed: 25 oktober 2026 is de dag dat de wintertijd ingaat', () => {
  assert.equal((new Date(2026, 9, 26) - new Date(2026, 9, 25)) / 3600000, 25);
});

test('datums: een echte datum wordt gelezen, een niet-bestaande niet', () => {
  assert.equal(isoDate(parseDate('2026-11-30')), '2026-11-30');
  assert.equal(parseDate('2026-02-30'), null);
  assert.equal(parseDate('30-11-2026'), null);
  assert.equal(parseDate(''), null);
  assert.equal(parseDate(undefined), null);
});

test('weeknummers volgens de Nederlandse regels, ook rond de jaarwisseling', () => {
  assert.equal(isoWeek(new Date(2026, 10, 16)), 47);
  assert.equal(isoWeek(new Date(2026, 0, 1)), 1);
  assert.equal(isoWeek(new Date(2025, 11, 29)), 1, 'maandag 29 december 2025 is al week 1 van 2026');
  assert.equal(isoWeek(new Date(2027, 0, 1)), 53, '1 januari 2027 hoort nog bij de laatste week van 2026');
});

// ---- de periodes zelf

test('vandaag loopt van middernacht tot middernacht en is nog bezig; gisteren niet', () => {
  const today = rangeOf({ kind: 'dag', offset: 0 }, NOW);
  assert.equal(today.start, at(2026, 12, 2));
  assert.equal(today.end, at(2026, 12, 3));
  assert.equal(today.until, NOW.getTime());
  assert.equal(today.running, true);
  assert.equal(today.label, 'Vandaag');

  const yesterday = rangeOf({ kind: 'dag', offset: -1 }, NOW);
  assert.equal(yesterday.start, at(2026, 12, 1));
  assert.equal(yesterday.until, yesterday.end);
  assert.equal(yesterday.running, false);
  assert.equal(yesterday.label, 'Gisteren');
});

test('een week begint op maandag', () => {
  const week = rangeOf({ kind: 'week', offset: 0 }, NOW);
  assert.equal(week.start, at(2026, 11, 30));
  assert.equal(week.end, at(2026, 12, 7));
  assert.equal(week.label, 'Deze week');
  assert.equal(rangeOf({ kind: 'week', offset: -1 }, NOW).start, at(2026, 11, 23));
  assert.equal(rangeOf({ kind: 'week', offset: -1 }, NOW).label, 'Vorige week');
  assert.equal(labelOf({ kind: 'week', offset: -2 }, NOW), 'Week 47 · ma 16 nov – zo 22 nov');
  assert.equal(spanOf({ kind: 'week', offset: 0 }, NOW), 'ma 30 nov – zo 6 dec');
});

test('een zondag hoort bij de week ervoor', () => {
  const sunday = new Date(2026, 11, 6, 10);
  assert.equal(rangeOf({ kind: 'week', offset: 0 }, sunday).start, at(2026, 11, 30));
});

test('een week waarin de klok verzet wordt is een uur langer, niet 7 keer 24 uur', () => {
  const now = new Date(2026, 9, 28, 12);
  const week = rangeOf({ kind: 'week', offset: -1 }, now); // 19 tot en met 25 oktober
  assert.equal(week.start, at(2026, 10, 19));
  assert.equal((week.end - week.start) / 3600000, 7 * 24 + 1);
});

test('een maand en een jaar, met de namen', () => {
  const month = rangeOf({ kind: 'maand', offset: 0 }, NOW);
  assert.equal(month.start, at(2026, 12, 1));
  assert.equal(month.end, at(2027, 1, 1));
  assert.equal(labelOf({ kind: 'maand', offset: -1 }, NOW), 'Vorige maand');
  assert.equal(labelOf({ kind: 'maand', offset: -3 }, NOW), 'september 2026');
  assert.equal(rangeOf({ kind: 'maand', offset: -1 }, NOW).start, at(2026, 11, 1));

  const year = rangeOf({ kind: 'jaar', offset: -1 }, NOW);
  assert.equal(year.start, at(2025, 1, 1));
  assert.equal(year.end, at(2026, 1, 1));
  assert.equal(year.label, 'Vorig jaar');
  assert.equal(labelOf({ kind: 'jaar', offset: -2 }, NOW), '2024');
});

test('terug door de jaarwisseling: de maand voor januari is december', () => {
  const january = new Date(2027, 0, 15);
  assert.equal(rangeOf({ kind: 'maand', offset: -1 }, january).start, at(2026, 12, 1));
});

test('een eigen periode loopt tot en met de laatste dag', () => {
  const range = rangeOf({ kind: 'eigen', from: '2026-11-01', to: '2026-11-14' }, NOW);
  assert.equal(range.start, at(2026, 11, 1));
  assert.equal(range.end, at(2026, 11, 15));
  assert.equal(range.running, false);
  assert.equal(daysIn(range), 14);
  assert.equal(range.label, 'zo 1 nov – za 14 nov');
});

test('een eigen periode waarvan het einde voor het begin ligt is een dag; zonder datum is er geen periode', () => {
  const range = rangeOf({ kind: 'eigen', from: '2026-11-10', to: '2026-11-01' }, NOW);
  assert.equal(daysIn(range), 1);
  assert.equal(rangeOf({ kind: 'eigen', from: '', to: '2026-11-01' }, NOW), null);
});

test('alles heeft geen begin: dat is het begin van de gegevens', () => {
  const all = rangeOf({ kind: 'alles', offset: 0 }, NOW);
  assert.equal(all.start, null);
  assert.equal(all.end, at(2026, 12, 3));
});

test('de laatste dagen als eigen periode, tot en met vandaag', () => {
  assert.deepEqual(lastDays(7, NOW), { kind: 'eigen', from: '2026-11-26', to: '2026-12-02' });
});

// ---- vergelijken

test('de vorige periode van een week die nog loopt is even lang als wat er van deze al geweest is', () => {
  const a = rangeOf({ kind: 'week', offset: 0 }, NOW);
  const b = previousOf({ kind: 'week', offset: 0 }, NOW);

  assert.equal(b.start, at(2026, 11, 23));
  assert.equal(b.until - b.start, a.until - a.start, 'ook tot woensdagmiddag');
  assert.equal(b.running, false);
  assert.match(b.label, /^Vorige week \(tot dezelfde tijd\)$/);
});

test('de vorige periode van een periode die klaar is, is gewoon de hele vorige periode', () => {
  const b = previousOf({ kind: 'maand', offset: -1 }, NOW);

  assert.equal(b.start, at(2026, 10, 1));
  assert.equal(b.until, b.end);
  assert.equal(b.label, 'oktober 2026');
});

test('vandaag tegen gisteren tot dezelfde tijd', () => {
  const b = previousOf({ kind: 'dag', offset: 0 }, NOW);

  assert.equal(b.start, at(2026, 12, 1));
  assert.equal(b.until, new Date(2026, 11, 1, 14, 30).getTime());
});

test('een eigen periode wordt vergeleken met de even lange periode direct ervoor', () => {
  const b = previousOf({ kind: 'eigen', from: '2026-11-15', to: '2026-11-21' }, NOW);

  assert.equal(b.start, at(2026, 11, 8));
  assert.equal(b.end, at(2026, 11, 15));
  assert.equal(daysIn(b), 7);
});

test('alles heeft niets om mee te vergelijken', () => {
  assert.equal(previousOf({ kind: 'alles', offset: 0 }, NOW), null);
});

test('de vorige periode van een eigen periode zonder datums is er niet', () => {
  assert.equal(previousOf({ kind: 'eigen', from: '', to: '' }, NOW), null);
});
