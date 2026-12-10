import assert from 'node:assert/strict';
import { test } from 'node:test';
import { orbitMarker, verifyOrbit } from './orbit-verification.mjs';

const now = 1796857700000;
const expected = { radius: 3, periodSeconds: 12 };
const correctRates = [-30, -30, -30, -30, -30, -30];

function consoleSample({ at = now, rates = correctRates, radius = 300, corrupt = false, separator = ' ' } = {}) {
  const values = [at, ...rates.map(rate => 1500 + rate * 10), radius, 300, 0, 0, 0];
  const checksum = values.reduce((sum, value, index) => (sum + (value % 97) * (index + 1)) % 97, 0);
  const fields = values.map((value, index) => String(value).padStart(index === 0 ? 13 : 4, '0'));
  fields.push(String(checksum + Number(corrupt)).padStart(2, '0'));
  return { lines: [`[User] ${orbitMarker} ${fields.join(separator)}`] };
}

test('a fresh sample with all six signed rates aligned passes', () => {
  for (const separator of [' ', '']) {
    assert.equal(verifyOrbit(consoleSample({ separator }), expected, now).passed, true);
  }
});

test('same speed with one sphere or all spheres reversed fails direction', () => {
  for (const rates of [[-30, 30, -30, -30, -30, -30], [-30, 30, 30, 30, 30, 30]]) {
    const report = verifyOrbit(consoleSample({ rates }), expected, now);
    assert.equal(report.ok, true);
    assert.equal(report.checks.matchedAngularSpeed, true);
    assert.equal(report.checks.sameDirection, false);
    assert.equal(report.passed, false);
  }
});

test('rejects stale measurements and text with an invalid checksum', () => {
  for (const sample of [consoleSample({ at: now - 6001 }), consoleSample({ corrupt: true })]) {
    assert.equal(verifyOrbit(sample, expected, now).ok, false);
  }
});

test('fails when the measured radius differs from the requested radius', () => {
  const report = verifyOrbit(consoleSample({ radius: 290 }), expected, now);
  assert.equal(report.checks.radius, false);
  assert.equal(report.passed, false);
});
