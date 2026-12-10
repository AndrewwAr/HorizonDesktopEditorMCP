import * as hz from 'horizon/core';

class ApproachProbe extends hz.Component<typeof ApproachProbe> {
  static propsDefinition = {};

  start() {
    this.connectCodeBlockEvent(this.entity, hz.CodeBlockEvents.OnPlayerEnterTrigger,
      (player: hz.Player) => {
        console.log('[MCP_APPROACH] player entered');
        this.world.ui.showPopupForPlayer(player, 'Approach trigger fired', 3);
      });
    this.connectCodeBlockEvent(this.entity, hz.CodeBlockEvents.OnPlayerExitTrigger,
      () => console.log('[MCP_APPROACH] player exited'));
    console.log('[MCP_APPROACH] listening');
  }
}

hz.Component.register(ApproachProbe);
