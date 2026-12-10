import * as hz from 'horizon/core';

const sphereNames = ['OrbitA', 'OrbitB', 'OrbitC', 'OrbitD', 'OrbitE'];
const spheres = new Map<string, hz.Entity>();
const radius = 3;
const periodSeconds = 12;
const fullTurn = 2 * Math.PI;
const offsets = sphereNames.map((_, index) => {
  const phase = fullTurn * index / sphereNames.length;
  return new hz.Vec3(radius * Math.cos(phase), 0, radius * Math.sin(phase));
});

function angleOf(x: number, z: number): number {
  return Math.atan2(z, x);
}

function deltaAngle(from: number, to: number): number {
  return Math.atan2(Math.sin(to - from), Math.cos(to - from));
}

class MotionProbe {
  private previous: { at: number; angles: number[] } | undefined;

  sample(now: number, center: hz.Vec3, box: hz.Entity, orbiters: hz.Entity[]) {
    const previous = this.previous;
    if (previous && now - previous.at < 1500) return;

    // Read scene transforms back through the runtime API after the preceding updates.
    const boxPosition = box.position.get();
    const heading = hz.Quaternion.mulVec3(box.rotation.get(), new hz.Vec3(1, 0, 0));
    const relative = orbiters.map(sphere => {
      const p = sphere.position.get();
      return new hz.Vec3(p.x - boxPosition.x, p.y - boxPosition.y, p.z - boxPosition.z);
    });
    const phases = relative.map(p => angleOf(p.x, p.z));
    const angles = [angleOf(heading.x, heading.z), ...phases];
    this.previous = { at: now, angles };
    if (!previous || now - previous.at > 2500) return;

    const seconds = (now - previous.at) / 1000;
    const degrees = 180 / Math.PI;
    const speeds = angles.map((angle, index) => deltaAngle(previous.angles[index], angle) * degrees / seconds);
    const radii = relative.map(p => Math.hypot(p.x, p.z));
    const sorted = [...phases].sort((a, b) => a - b);
    const gaps = sorted.map((phase, index) => (sorted[(index + 1) % sorted.length] - phase + fullTurn) % fullTurn);
    const gapError = Math.max(...gaps.map(gap => Math.abs(gap - fullTurn / sorted.length)));
    const centerDrift = Math.hypot(boxPosition.x - center.x, boxPosition.y - center.y, boxPosition.z - center.z);
    const planeError = Math.max(...relative.map(p => Math.abs(p.y)));
    const values = [
      now,
      ...speeds.map(speed => 1500 + Math.round(speed * 10)),
      Math.min(9999, Math.round(Math.min(...radii) * 100)),
      Math.min(9999, Math.round(Math.max(...radii) * 100)),
      Math.round(gapError * degrees * 10),
      Math.min(9999, Math.round(centerDrift * 100)),
      Math.min(9999, Math.round(planeError * 100))
    ];
    if (values.slice(1).some(value => !Number.isSafeInteger(value) || value < 0 || value > 9999)) return;
    const checksum = values.reduce((sum, value, index) => (sum + (value % 97) * (index + 1)) % 97, 0);
    // Fixed-width fields survive OCR merging adjacent words.
    const payload = values.map((value, index) => String(value).padStart(index === 0 ? 13 : 4, '0'));
    console.log(`ORBV ${payload.join(' ')} ${String(checksum).padStart(2, '0')}`);
  }
}

class OrbitRig extends hz.Component<typeof OrbitRig> {
  static propsDefinition = {};

  start() {
    const name = this.entity.name.get();
    if (sphereNames.includes(name)) {
      spheres.set(name, this.entity);
      return;
    }
    if (name !== 'OrbitBox') return;

    const center = this.entity.position.get();
    let startedAt: number | undefined;
    let completed = false;
    const probe = new MotionProbe();

    this.connectLocalBroadcastEvent(hz.World.onUpdate, () => {
      if (spheres.size !== sphereNames.length) return;
      const now = Date.now();
      if (startedAt === undefined) {
        startedAt = now;
        console.log('[MCP_ORBIT] box and five spheres active');
      }
      const elapsed = Math.max(0, (now - startedAt) / 1000);
      const orbiters = sphereNames.map(sphereName => spheres.get(sphereName));
      if (orbiters.some(sphere => !sphere)) return;
      if (elapsed > 0.25) probe.sample(now, center, this.entity, orbiters as hz.Entity[]);
      const turn = (elapsed % periodSeconds) / periodSeconds;
      const rotation = hz.Quaternion.fromEuler(new hz.Vec3(0, 360 * turn, 0));
      this.entity.rotation.set(rotation);
      sphereNames.forEach((sphereName, index) => {
        const offset = hz.Quaternion.mulVec3(rotation, offsets[index]);
        spheres.get(sphereName)?.position.set(new hz.Vec3(
          center.x + offset.x, center.y + offset.y, center.z + offset.z
        ));
      });
      if (!completed && elapsed >= periodSeconds) {
        completed = true;
        console.log('[MCP_ORBIT] first revolution completed');
      }
    });
  }
}

hz.Component.register(OrbitRig);
