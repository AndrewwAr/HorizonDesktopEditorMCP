import { readTelemetry } from './runtime-telemetry.mjs';

export const orbitMarker = 'ORBV';
const fieldWidths = [13, ...Array(11).fill(4)];
const sphereNames = ['OrbitA', 'OrbitB', 'OrbitC', 'OrbitD', 'OrbitE'];

export function verifyOrbit(consoleResult, { radius, periodSeconds }, now = Date.now()) {
  const { world, worldId, lines } = consoleResult;
  const context = { world, worldId, source: `Editor Console / OrbitRig / ${orbitMarker}` };
  const { latest, hasReadableSamples } = readTelemetry(lines, orbitMarker, fieldWidths, now);
  if (!latest) return { ok: false, ...context, error: hasReadableSamples
    ? 'The visible orbit telemetry is stale. Confirm world simulation is running.'
    : 'No readable orbit telemetry passed its checksum. Confirm the instrumented OrbitRig is active.' };

  const [at, box, ...measurements] = latest;
  const decodeRate = value => (value - 1500) / 10;
  const boxRate = decodeRate(box);
  const rates = measurements.slice(0, 5).map(decodeRate);
  const [minRadius, maxRadius, gapError, centerDrift, planeError] = measurements.slice(5, 10);
  const speed = 360 / periodSeconds;
  const speedTolerance = Math.max(1, speed * 0.05);
  const measured = {
    boxDegreesPerSecond: boxRate,
    sphereDegreesPerSecond: Object.fromEntries(sphereNames.map((name, index) => [name, rates[index]])),
    minRadiusMeters: minRadius / 100, maxRadiusMeters: maxRadius / 100,
    maxGapErrorDegrees: gapError / 10, centerDriftMeters: centerDrift / 100,
    maxHeightErrorMeters: planeError / 100
  };
  const checks = {
    sameDirection: boxRate !== 0 && rates.every(rate => Math.sign(rate) === Math.sign(boxRate)),
    expectedAngularSpeed: [boxRate, ...rates].every(rate => Math.abs(Math.abs(rate) - speed) <= speedTolerance),
    matchedAngularSpeed: rates.every(rate => Math.abs(Math.abs(rate) - Math.abs(boxRate)) <= speedTolerance),
    radius: [measured.minRadiusMeters, measured.maxRadiusMeters].every(value => Math.abs(value - radius) <= 0.05),
    spacing: measured.maxGapErrorDegrees <= 2,
    fixedCenter: measured.centerDriftMeters <= 0.05,
    plane: measured.maxHeightErrorMeters <= 0.05
  };
  return { ok: true, ...context, passed: Object.values(checks).every(Boolean),
    sampledAt: new Date(at).toISOString(), expected: { radiusMeters: radius, periodSeconds,
      gapDegrees: 72, speedDegreesPerSecond: speed, speedToleranceDegreesPerSecond: speedTolerance },
    measured, checks };
}
