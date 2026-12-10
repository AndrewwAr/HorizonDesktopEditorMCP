import { readTelemetry } from './runtime-telemetry.mjs';

const axes = ['x', 'y', 'z'];
const fields = [13, 4, 4, 4, 4, 4];

// Keep this identity calculation in sync with RuntimeMotionProbe.ts.
export function motionMarker(entity) {
  let hash = 2166136261;
  for (let index = 0; index < entity.length; index++) {
    hash = Math.imul(hash ^ entity.charCodeAt(index), 16777619) >>> 0;
  }
  return `MOT${String(hash % 100000000).padStart(8, '0')}`;
}

export function verifyEntityMotion(consoleResult, args, now = Date.now(), marker = motionMarker(args.entity)) {
  const { world, worldId, lines } = consoleResult;
  const { entity, velocity, yawRate, velocityTolerance = 0.05, yawTolerance = 2 } = args;
  const context = { world, worldId, entity, source: `Editor Console / RuntimeMotionProbe / ${marker}` };
  const { latest, lastReadable } = readTelemetry(lines, marker, fields, now);
  if (!latest) return { ok: false, ...context,
    reason: lastReadable ? 'sample_outside_time_window' : 'no_readable_sample',
    ...(lastReadable && { lastReadableAt: new Date(lastReadable[0]).toISOString() }),
    error: lastReadable
      ? 'The most recent readable motion sample is outside the freshness window.'
      : 'No readable motion sample for this entity. Check its exact name, sampler integration, and simulation.' };

  const [at, sampleDurationMs, x, y, z, yaw] = latest;
  const decode = (value, scale) => value === 9999 ? null : (value - 5000) / scale;
  const measured = { velocity: { x: decode(x, 100), y: decode(y, 100), z: decode(z, 100) },
    yawRate: decode(yaw, 10) };
  const matches = (observed, expected, tolerance) => observed !== null &&
    Math.abs(observed - expected) <= tolerance;
  const checks = {};
  if (velocity) {
    for (const axis of axes) checks[`${axis}Velocity`] = matches(measured.velocity[axis], velocity[axis], velocityTolerance);
  }
  if (yawRate !== undefined) checks.yawRate = matches(measured.yawRate, yawRate, yawTolerance);
  return { ok: true, ...context, passed: Object.values(checks).every(Boolean),
    sampledAt: new Date(at).toISOString(), sampleDurationMs,
    expected: { ...(velocity && { velocity, velocityTolerance }), ...(yawRate !== undefined && { yawRate, yawTolerance }) }, measured, checks };
}
