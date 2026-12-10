import assert from 'node:assert/strict';
import { test } from 'node:test';
import { motionMarker, verifyEntityMotion } from './entity-motion-verification.mjs';

const now = 1796857700000;
const entity = 'RuntimeMotionBox';
const args = { entity, velocity: { x: 0.5, y: 0, z: 0 } };

function sample({ name = entity, marker = motionMarker(name), at = now, x = 5050, yaw = 5000, corrupt = false } = {}) {
  const values = [at, 1500, x, 5000, 5000, yaw];
  const checksum = values.reduce((sum, value, index) => (sum + (value % 97) * (index + 1)) % 97, 0);
  const fields = values.map((value, index) => String(value).padStart(index === 0 ? 13 : 4, '0'));
  return `${marker} ${fields.join('')}${String(checksum + Number(corrupt)).padStart(2, '0')}`;
}

const verify = (lines, expected = args) => verifyEntityMotion({ lines }, expected, now);

test('reads the latest matching measurement and compares signed velocity', () => {
  const result = verify([sample({ x: 4950, at: now - 1500 }), sample()]);
  assert.equal(result.passed, true);
  assert.equal(result.sampleDurationMs, 1500);
  assert.equal(verify([sample({ x: 4950 })]).checks.xVelocity, false);
});

test('can check signed yaw independently and reports an unavailable heading', () => {
  assert.equal(verify([sample({ yaw: 5300 })], { entity, yawRate: 30 }).passed, true);
  assert.equal(verify([sample({ yaw: 5300 })], { entity, yawRate: -30 }).passed, false);
  assert.equal(verify([sample({ yaw: 9999 })], { entity, yawRate: 0 }).passed, false);
  assert.equal(verify([sample({ yaw: 9999 })]).passed, true);
});

test('rejects stale, corrupted, and differently named readings', () => {
  for (const line of [sample({ at: now - 6001 }), sample({ corrupt: true }), sample({ name: 'OrbitBox' })]) {
    assert.equal(verify([line]).ok, false);
  }
});

test('a batch channel ignores the same entity’s regular probe and other batch targets', () => {
  const marker = 'MOB12345670';
  const lines = [sample(), sample({ marker: 'MOB12345671' }), sample({ marker, x: 4950 })];
  const result = verifyEntityMotion({ lines }, args, now, marker);
  assert.equal(result.ok, true);
  assert.equal(result.measured.velocity.x, -0.5);
  assert.equal(result.passed, false);
});
