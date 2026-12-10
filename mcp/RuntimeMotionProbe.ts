import * as hz from 'horizon/core';

// Keep this identity calculation in sync with entity-motion-verification.mjs.
function markerFor(name: string): string {
  let hash = 2166136261;
  for (let index = 0; index < name.length; index++) {
    hash = Math.imul(hash ^ name.charCodeAt(index), 16777619) >>> 0;
  }
  return `MOT${String(hash % 100000000).padStart(8, '0')}`;
}

function encodeRate(rate: number, scale: number): number {
  const value = 5000 + Math.round(rate * scale);
  return Number.isFinite(value) && value >= 0 && value < 9999 ? value : 9999;
}

export class RuntimeMotionSampler {
  private readonly forward = new hz.Vec3(0, 0, 1);
  private sampleAt = Date.now();
  private samplePosition: hz.Vec3;
  private previousAt = this.sampleAt;
  private previousHeading: number | undefined;
  private yawChange = 0;
  private yawReadable = false;

  constructor(private readonly target: hz.Entity, private readonly marker?: string) {
    this.samplePosition = target.position.get();
    this.previousHeading = this.readHeading();
    this.yawReadable = this.previousHeading !== undefined;
  }

  private readHeading(): number | undefined {
    const direction = hz.Quaternion.mulVec3(this.target.rotation.get(), this.forward);
    return Math.hypot(direction.x, direction.z) >= 0.1
      ? Math.atan2(direction.x, direction.z) : undefined;
  }

  update() {
    const now = Date.now();
    const heading = this.readHeading();
    if (heading === undefined || this.previousHeading === undefined || now - this.previousAt > 250) {
      this.yawReadable = false;
    } else {
      const delta = heading - this.previousHeading;
      this.yawChange += Math.atan2(Math.sin(delta), Math.cos(delta));
    }
    this.previousHeading = heading;
    this.previousAt = now;
    const elapsed = now - this.sampleAt;
    if (elapsed >= 0 && elapsed < 1500) return;

    const position = this.target.position.get();
    if (elapsed >= 1500 && elapsed <= 2500) {
      const seconds = elapsed / 1000;
      const values = [now, elapsed,
        encodeRate((position.x - this.samplePosition.x) / seconds, 100),
        encodeRate((position.y - this.samplePosition.y) / seconds, 100),
        encodeRate((position.z - this.samplePosition.z) / seconds, 100),
        this.yawReadable ? encodeRate(this.yawChange * 180 / Math.PI / seconds, 10) : 9999
      ];
      const checksum = values.reduce((sum, value, index) => (sum + (value % 97) * (index + 1)) % 97, 0);
      const payload = values.map((value, index) => String(value).padStart(index === 0 ? 13 : 4, '0'));
      console.log(`${this.marker ?? markerFor(this.target.name.get())} ${payload.join(' ')} ${String(checksum).padStart(2, '0')}`);
    }
    this.sampleAt = now;
    this.samplePosition = position;
    this.yawChange = 0;
    this.yawReadable = heading !== undefined;
  }
}
