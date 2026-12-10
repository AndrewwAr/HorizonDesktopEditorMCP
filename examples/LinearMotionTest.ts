import * as hz from 'horizon/core';
import { RuntimeMotionSampler } from './RuntimeMotionProbe';

class LinearMotionTest extends hz.Component<typeof LinearMotionTest> {
  static propsDefinition = {};

  start() {
    const origin = this.entity.position.get();
    const startedAt = Date.now();
    const probe = new RuntimeMotionSampler(this.entity);
    this.connectLocalBroadcastEvent(hz.World.onUpdate, () => {
      const seconds = Math.max(0, (Date.now() - startedAt) / 1000) % 24;
      const meters = Math.min(seconds, 24 - seconds) * 0.5;
      this.entity.position.set(new hz.Vec3(origin.x + meters, origin.y, origin.z));
      probe.update();
    });
  }
}

hz.Component.register(LinearMotionTest);
