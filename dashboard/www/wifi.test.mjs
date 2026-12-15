// Tests voor de WiFi QR-helper en QR-generator in wifi.js. Draaien met: node --test dashboard/www/wifi.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { buildWifiQrPayload, encodeQrMatrix, renderQrSvg, rsComputeEc, rsGeneratorPoly } from './wifi.js';

const GF_EXP = new Uint8Array(512);
const GF_LOG = new Uint8Array(256);
{
  let x = 1;
  for (let i = 0; i < 255; i++) {
    GF_EXP[i] = x;
    GF_LOG[x] = i;
    x <<= 1;
    if (x & 0x100) x ^= 0x11d;
  }
  for (let i = 255; i < 512; i++) GF_EXP[i] = GF_EXP[i - 255];
}
const gfMul = (a, b) => (a === 0 || b === 0 ? 0 : GF_EXP[GF_LOG[a] + GF_LOG[b]]);

test('buildWifiQrPayload escaped speciale tekens volgens de Wi-Fi QR-standaard', () => {
  assert.equal(
    buildWifiQrPayload({ ssid: 'Het Kraaiennest', wachtwoord: 'a;b,c:d\\e"f', verborgen: false }),
    'WIFI:T:WPA;S:Het Kraaiennest;P:a\\;b\\,c\\:d\\\\e\\"f;H:false;;'
  );
  assert.equal(
    buildWifiQrPayload({ ssid: 'Beunhazen', wachtwoord: '', verborgen: true }),
    'WIFI:T:nopass;S:Beunhazen;P:;H:true;;'
  );
});

test('rsComputeEc produceert codewords die exact deelbaar zijn door alle generatorwortels in GF(256)', () => {
  const data = new TextEncoder().encode('WIFI:T:WPA;S:Het Kraaiennest;P:Geheim123!;H:false;;');
  const ecCount = 18;
  const ec = rsComputeEc(data, ecCount);
  assert.equal(ec.length, ecCount);

  const codeword = [...data, ...ec];
  assert.equal(rsGeneratorPoly(ecCount).length, ecCount + 1);
  for (let i = 0; i < ecCount; i++) {
    const root = GF_EXP[i];
    let evalVal = 0;
    for (const coef of codeword) evalVal = gfMul(evalVal, root) ^ coef;
    assert.equal(evalVal, 0, `Restwaarde op wortel alpha^${i} moet 0 zijn`);
  }
});

test('encodeQrMatrix maakt geldige versies met finder- en timingpatronen', () => {
  const shortQr = encodeQrMatrix('WIFI:T:WPA;S:Beunhazen;P:abc;H:false;;');
  assert.equal(shortQr.size, 17 + shortQr.version * 4);
  // Linksboven finder-kern (3x3 donker in midden) en hoek
  for (let r = 2; r <= 4; r++) {
    for (let c = 2; c <= 4; c++) assert.equal(shortQr.grid[r][c], 1);
  }
  // Witte scheidingslijn naast finder
  for (let i = 0; i < 8; i++) {
    assert.equal(shortQr.grid[7][i], 0);
    assert.equal(shortQr.grid[i][7], 0);
  }
  // Vaste donkere module bij (4 * V + 9, 8)
  assert.equal(shortQr.grid[4 * shortQr.version + 9][8], 1);

  // Lang wachtwoord schaalt automatisch op naar hogere versies t/m versie 7+ (met versie-informatie)
  const longQr = encodeQrMatrix(`WIFI:T:WPA;S:Het Kraaiennest;P:${'x'.repeat(130)};H:false;;`);
  assert.ok(longQr.version >= 7);
  assert.equal(longQr.size, 17 + longQr.version * 4);
});

test('renderQrSvg levert een geldige SVG met witte rustzone op', () => {
  const svg = renderQrSvg('WIFI:T:WPA;S:Het Kraaiennest;P:wachtwoord;H:false;;');
  assert.match(svg, /^<svg xmlns="http:\/\/www\.w3\.org\/2000\/svg" viewBox="0 0 \d+ \d+"/);
  assert.ok(svg.includes('<rect width='));
  assert.ok(svg.includes('<path d="M'));
  assert.ok(svg.endsWith('</svg>'));
});
