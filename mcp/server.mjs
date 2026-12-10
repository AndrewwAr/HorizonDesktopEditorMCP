import { execFile } from 'node:child_process';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { orbitMarker, verifyOrbit } from './orbit-verification.mjs';
import { motionMarker, verifyEntityMotion } from './entity-motion-verification.mjs';
import { changeMotionSampler } from './setup-motion-sampler.mjs';

const run = promisify(execFile);
const executable = fileURLToPath(new URL('../bin/win-x64/WorldsConsole.exe', import.meta.url));
const tool = {
  name: 'read_entity_position',
  description: 'Select a visible entity in the open Worlds Desktop Editor and read its displayed X, Y, and Z from Properties. This moves the mouse and changes the editor UI selection.',
  inputSchema: {
    type: 'object',
    properties: {
      world: { type: 'string', minLength: 1, maxLength: 128, description: 'Exact open world name' },
      entity: { type: 'string', minLength: 1, maxLength: 128, description: 'Exact visible Hierarchy row name' }
    },
    required: ['world', 'entity'],
    additionalProperties: false
  },
  annotations: { readOnlyHint: true, openWorldHint: false }
};
const setTool = {
  name: 'set_entity_position',
  description: 'Set one axis of a visible entity’s Position in Worlds Desktop Editor, then verify all three displayed coordinates. This edits the world draft.',
  inputSchema: {
    ...tool.inputSchema,
    properties: {
      ...tool.inputSchema.properties,
      axis: { type: 'string', enum: ['x', 'y', 'z'] },
      value: { type: 'number', minimum: -10000, maximum: 10000, multipleOf: 0.01 }
    },
    required: ['world', 'entity', 'axis', 'value']
  },
  annotations: { readOnlyHint: false, destructiveHint: true, idempotentHint: true, openWorldHint: false }
};
const worldArg = tool.inputSchema.properties.world;
const entityArg = tool.inputSchema.properties.entity;
function editorTool(name, description, properties, options = {}) {
  return {
    name, description,
    inputSchema: { type: 'object', properties: { world: worldArg, ...properties },
      required: ['world', ...Object.keys(properties).filter(key => !options.optional?.includes(key))], additionalProperties: false },
    annotations: { readOnlyHint: !options.write, destructiveHint: !!options.write, openWorldHint: false }
  };
}
const transformTypes = ['position', 'rotation', 'scale'];
const axes = ['x', 'y', 'z'];
const numberWithin = (value, min, max) => Number.isFinite(value) && value >= min && value <= max;
const motionArgs = {
  entity: entityArg,
  velocity: { type: 'object', required: axes, additionalProperties: false,
    description: 'Expected signed world-space velocity in meters per second',
    properties: Object.fromEntries(axes.map(axis => [axis, { type: 'number', minimum: -49, maximum: 49 }])) },
  yawRate: { type: 'number', minimum: -499, maximum: 499, description: 'Expected signed heading rate in degrees per second' },
  velocityTolerance: { type: 'number', minimum: 0, maximum: 1, default: 0.05, description: 'Per-axis tolerance in meters per second' },
  yawTolerance: { type: 'number', minimum: 0, maximum: 30, default: 2, description: 'Heading rate tolerance in degrees per second' }
};
const optionalMotionArgs = ['velocity', 'yawRate', 'velocityTolerance', 'yawTolerance'];
const maxBatchTests = 4;
const tools = [
  tool, setTool,
  editorTool('get_editor_state', 'Read the exact open world ID, window dimensions, visible panels, and visible selection.', {}),
  editorTool('capture_viewport', 'Capture the visible authoring viewport as a PNG image.', {}),
  editorTool('capture_clean_viewport', 'Verify that authoring selection is clear and capture the visible viewport as a PNG image.', {}),
  editorTool('read_editor_console', 'Read visible Console text. Optionally set the Console search filter. Pass an empty filter to clear it.', {
    filter: { type: 'string', pattern: '^[A-Za-z0-9]{0,30}$' }
  }, { optional: ['filter'] }),
  editorTool('verify_orbit_runtime', 'Check fresh runtime telemetry from the instrumented OrbitRig in world simulation. Verifies signed direction, angular speed, radius, spacing, plane, and center drift.', {
    radius: { type: 'number', minimum: 0.1, maximum: 99 },
    periodSeconds: { type: 'number', minimum: 10, maximum: 60 }
  }),
  editorTool('verify_entity_motion', 'Check a uniquely named entity sampled by RuntimeMotionSampler in simulation. Compare its measured signed world-space velocity, yaw rate, or both. Rates are averages over a roughly 1.5-second window.',
    motionArgs, { optional: optionalMotionArgs }),
  editorTool('test_entity_motion', 'Create a temporary observer for a uniquely named entity, measure its motion in world simulation, and remove the observer even if the expectation fails. Returns verification and cleanup separately.',
    motionArgs, { optional: optionalMotionArgs, write: true }),
  editorTool('batch_test_entity_motion', 'Check up to four uniquely named entities in one simulation using temporary motion samplers. Reports each expectation separately and removes the shared watcher and all of its temporary samplers even if a check fails.', {
    tests: { type: 'array', minItems: 1, maxItems: maxBatchTests, items: {
      type: 'object', required: ['entity'], properties: motionArgs, additionalProperties: false
    } }
  }, { write: true }),
  editorTool('setup_motion_sampler', 'Create a separate observer for a uniquely named, visible entity. Installs sampler scripts into the open draft and attaches the observer script to its own host. Use the exact case-sensitive entity name, then run verify_entity_motion in simulation.', {
    entity: entityArg
  }, { write: true }),
  editorTool('remove_motion_sampler', 'Remove the separate watcher and dedicated source created by setup_motion_sampler for the exact case-sensitive target name. Preserves the target, its animation script and the shared sampler module.', {
    entity: entityArg
  }, { write: true }),
  editorTool('list_hierarchy', 'List the currently visible Hierarchy rows, indentation and selection. Collapsed and offscreen rows are outside this view.', {}),
  editorTool('select_entities', 'Select and verify one unambiguous, visible Hierarchy row. This version accepts a single name in the entities array.', {
    entities: { type: 'array', items: entityArg, minItems: 1, maxItems: 1 }
  }),
  editorTool('clear_selection', 'Clear the visible authoring selection and verify the Hierarchy highlight is gone.', {}),
  editorTool('inspect_entity', 'Select a visible entity and read its displayed transform from Properties. Unread fields may be null.', { entity: entityArg }),
  editorTool('set_transform', 'Set one Position, Rotation or Scale axis in Properties and verify the displayed result. This edits the world draft.', {
    entity: entityArg,
    component: { type: 'string', enum: transformTypes },
    axis: setTool.inputSchema.properties.axis,
    value: setTool.inputSchema.properties.value
  }, { write: true }),
  editorTool('create_trigger_zone', 'Create a Trigger Zone from Build → Gizmos and verify the new entity in Properties.', {}, { write: true }),
  editorTool('create_primitive', 'Place a box or sphere from Build → Shapes and verify its new unique name.', {
    shape: { type: 'string', enum: ['box', 'sphere'] },
    entity: { ...entityArg, pattern: '^[A-Za-z][A-Za-z0-9]{2,31}$' }
  }, { write: true }),
  editorTool('rename_entity', 'Rename one visible entity and verify its new name in Hierarchy and Properties.', {
    entity: entityArg, name: { type: 'string', pattern: '^[A-Za-z][A-Za-z0-9]{2,31}$' }
  }, { write: true }),
  editorTool('set_entity_motion', 'Change the selected entity’s Motion setting and verify it in Properties.', {
    entity: entityArg, motion: { type: 'string', enum: ['none', 'animated', 'interactive'] }
  }, { write: true }),
  editorTool('set_position_vector', 'Set X, Y, and Z on one visible entity, verifying each changed field in Properties.', {
    entity: entityArg,
    x: setTool.inputSchema.properties.value,
    y: setTool.inputSchema.properties.value,
    z: setTool.inputSchema.properties.value
  }, { write: true }),
  editorTool('configure_trigger_zone', 'Set one position or scale axis on a verified Trigger Zone. Scale is the size of the trigger volume.', {
    entity: entityArg,
    component: { type: 'string', enum: ['position', 'scale'] },
    axis: setTool.inputSchema.properties.axis,
    value: setTool.inputSchema.properties.value
  }, { write: true }),
  editorTool('attach_script', 'Attach an existing, visible script from the entity’s Properties picker and verify the attachment.', {
    entity: entityArg, script: { type: 'string', minLength: 1, maxLength: 128 }
  }, { write: true }),
  editorTool('start_preview', 'Start the editor simulation and verify the Preview controls.', {}, { write: true }),
  editorTool('stop_preview', 'Stop the editor simulation and verify the Preview controls.', {}, { write: true }),
  editorTool('set_world_simulation', 'Toggle the editor’s world simulation while staying in the authoring viewport.', {
    enabled: { type: 'boolean' }
  }, { write: true }),
  editorTool('move_preview_player', 'Send a bounded WASD movement input during Preview. Reports input delivery, not avatar displacement.', {
    direction: { type: 'string', enum: ['forward', 'backward', 'left', 'right'] },
    milliseconds: { type: 'integer', minimum: 100, maximum: 4000 }
  }, { write: true }),
  editorTool('read_approach_probe_events', 'Read only ApproachProbe messages from the editor log. Pass 0 to obtain a fresh cursor before pressing Play.', {
    afterByte: { type: 'integer', minimum: 0 }
  })
];

const versions = new Set(['2024-11-05', '2025-03-26', '2025-06-18', '2025-11-25']);
let active = false;
const send = message => process.stdout.write(JSON.stringify({ jsonrpc: '2.0', ...message }) + '\n');
const fail = (id, code, message) => send({ id, error: { code, message } });

function result(data) {
  if (data.ok && typeof data.png === 'string') {
    const { png, ...metadata } = data;
    return { content: [{ type: 'image', mimeType: 'image/png', data: png }],
      structuredContent: metadata, isError: false };
  }
  return {
    content: [{ type: 'text', text: JSON.stringify(data, null, 2) }],
    structuredContent: data,
    isError: data.ok !== true
  };
}

const validName = value => typeof value === 'string' && value.trim().length > 0 &&
  value.length <= 128 && !/[\x00-\x1f]/.test(value);

function validateMotionExpectation(test) {
  const { velocity, yawRate, velocityTolerance, yawTolerance } = test;
  if (velocity === undefined && yawRate === undefined)
    throw new Error('Pass an expected velocity, yawRate, or both.');
  if (velocity !== undefined && (velocity === null || typeof velocity !== 'object' ||
      Object.keys(velocity).length !== axes.length || !axes.every(axis => numberWithin(velocity[axis], -49, 49))))
    throw new Error('Pass a velocity with numeric x, y, and z in the supported range.');
  if ((yawRate !== undefined && !numberWithin(yawRate, -499, 499)) ||
      (velocityTolerance !== undefined && (velocity === undefined || !numberWithin(velocityTolerance, 0, 1))) ||
      (yawTolerance !== undefined && (yawRate === undefined || !numberWithin(yawTolerance, 0, 30))))
    throw new Error('Use a supported yaw rate and a tolerance only for a requested check.');
}

function cliCommand(spec, args) {
  if (!args || typeof args !== 'object' ||
      Object.keys(args).some(key => !Object.hasOwn(spec.inputSchema.properties, key)) ||
      !spec.inputSchema.required.every(key => Object.hasOwn(args, key)) ||
      !validName(args.world) || ('entity' in args && !validName(args.entity))) {
    throw new Error('Pass the required arguments and nonempty names.');
  }
  if ('value' in args && (!setTool.inputSchema.properties.axis.enum.includes(args.axis) ||
      typeof args.value !== 'number' || !Number.isFinite(args.value) ||
      Math.abs(args.value) > 10000 || Number(args.value.toFixed(2)) !== args.value)) {
    throw new Error('Pass axis x, y, or z and a value from -10000 to 10000 with up to two decimal places.');
  }
  const world = ['--world', args.world];
  const named = [...world, '--name', args.entity];
  switch (spec.name) {
    case 'setup_motion_sampler':
    case 'remove_motion_sampler': return [];
    case 'get_editor_state': return ['get-state', ...world];
    case 'clear_selection': return ['clear-selection', ...world];
    case 'capture_viewport': return ['capture-viewport', ...world];
    case 'capture_clean_viewport': return ['capture-clean-viewport', ...world];
    case 'read_editor_console':
      if ('filter' in args && (typeof args.filter !== 'string' || !/^[A-Za-z0-9]{0,30}$/.test(args.filter)))
        throw new Error('Use up to 30 ASCII letters or digits for the Console filter.');
      return ['read-editor-console', ...world, ...('filter' in args ? [args.filter] : [])];
    case 'verify_orbit_runtime':
      if (!Number.isFinite(args.radius) || args.radius < 0.1 || args.radius > 99 ||
          !Number.isFinite(args.periodSeconds) || args.periodSeconds < 10 || args.periodSeconds > 60)
        throw new Error('Use a radius between 0.1 and 99 meters and a period between 10 and 60 seconds.');
      return ['read-editor-console', ...world, orbitMarker];
    case 'verify_entity_motion':
    case 'test_entity_motion':
      validateMotionExpectation(args);
      return ['read-editor-console', ...world, motionMarker(args.entity)];
    case 'batch_test_entity_motion': {
      if (!Array.isArray(args.tests) || args.tests.length < 1 || args.tests.length > maxBatchTests)
        throw new Error(`Pass between 1 and ${maxBatchTests} motion checks.`);
      const names = new Set();
      for (const test of args.tests) {
        if (!test || typeof test !== 'object' || !validName(test.entity) ||
            Object.keys(test).some(key => !Object.hasOwn(motionArgs, key)))
          throw new Error('Each check needs an entity and supported motion expectations.');
        const name = test.entity.replace(/\s/g, '').toLowerCase();
        if (names.has(name)) throw new Error('Each batch target must have a distinct name.');
        names.add(name);
        validateMotionExpectation(test);
      }
      return [];
    }
    case 'list_hierarchy': return ['list-hierarchy', ...world];
    case 'select_entities':
      if (!Array.isArray(args.entities) || args.entities.length !== 1 || !validName(args.entities[0]))
        throw new Error('This editor backend supports one verified entity selection per call.');
      return ['select-entities', ...world, ...args.entities];
    case 'inspect_entity': return ['inspect-entity', ...world, args.entity];
    case 'set_transform':
      if (!transformTypes.includes(args.component))
        throw new Error('Use transform component position, rotation, or scale.');
      return ['set-transform', ...world, args.entity, args.component, args.axis, args.value.toFixed(2)];
    case 'create_trigger_zone': return ['create-trigger-zone', ...world];
    case 'create_primitive':
      if (!['box', 'sphere'].includes(args.shape) || !/^[A-Za-z][A-Za-z0-9]{2,31}$/.test(args.entity))
        throw new Error('Use box or sphere and an ASCII alphanumeric entity name starting with a letter.');
      return ['create-primitive', ...world, args.shape, args.entity];
    case 'rename_entity':
      if (typeof args.name !== 'string' || !/^[A-Za-z][A-Za-z0-9]{2,31}$/.test(args.name))
        throw new Error('Use an ASCII alphanumeric name starting with a letter.');
      return ['rename-entity', ...world, args.entity, args.name];
    case 'set_entity_motion':
      if (!['none', 'animated', 'interactive'].includes(args.motion))
        throw new Error('Use none, animated, or interactive.');
      return ['set-entity-motion', ...world, args.entity, args.motion];
    case 'set_position_vector': {
      const values = [args.x, args.y, args.z];
      if (values.some(value => typeof value !== 'number' || !Number.isFinite(value) ||
          Math.abs(value) > 10000 || Number(value.toFixed(2)) !== value))
        throw new Error('Use numeric coordinates from -10000 to 10000 with up to two decimal places.');
      return ['set-position-vector', ...world, args.entity, ...values.map(value => value.toFixed(2))];
    }
    case 'configure_trigger_zone':
      if (!['position', 'scale'].includes(args.component) || (args.component === 'scale' && args.value <= 0))
        throw new Error('Use position or a positive scale.');
      return ['configure-trigger-zone', ...world, args.entity, args.component, args.axis, args.value.toFixed(2)];
    case 'attach_script':
      if (!validName(args.script)) throw new Error('Pass a nonempty script name.');
      return ['attach-script', ...world, args.entity, args.script];
    case 'start_preview': return ['preview-start', ...world];
    case 'stop_preview': return ['preview-stop', ...world];
    case 'set_world_simulation':
      if (typeof args.enabled !== 'boolean') throw new Error('Pass enabled as a boolean.');
      return ['set-world-simulation', ...world, args.enabled ? 'on' : 'off'];
    case 'move_preview_player':
      if (!['forward', 'backward', 'left', 'right'].includes(args.direction) ||
          !Number.isInteger(args.milliseconds) || args.milliseconds < 100 || args.milliseconds > 4000)
        throw new Error('Pass a supported direction and a duration between 100 and 4000 milliseconds.');
      return ['preview-move', ...world, args.direction, String(args.milliseconds)];
    case 'read_approach_probe_events':
      if (!Number.isSafeInteger(args.afterByte) || args.afterByte < 0)
        throw new Error('Pass a nonnegative log byte cursor.');
      return ['preview-probe-events', ...world, String(args.afterByte)];
    case 'read_entity_position': return ['entity', 'position', ...named];
    case 'set_entity_position':
      return ['entity', 'set-position', ...named, '--axis', args.axis, '--value', args.value.toFixed(2)];
    default: throw new Error('Unknown tool.');
  }
}

async function runConsole(cliArgs) {
  try {
    const { stdout, stderr } = await run(executable, cliArgs,
      { windowsHide: true, timeout: 20000, maxBuffer: 4 * 1024 * 1024, encoding: 'utf8' });
    if (process.env.WORLDS_CONSOLE_TRACE === '1' && stderr) process.stderr.write(stderr);
    return JSON.parse(stdout);
  } catch (error) {
    if (process.env.WORLDS_CONSOLE_TRACE === '1' && error.stderr) process.stderr.write(error.stderr);
    if (error.stdout) {
      try {
        const data = JSON.parse(error.stdout);
        if (data.ok === false && typeof data.error === 'string') return data;
      } catch { /* Report a process failure for invalid output. */ }
    }
    return { ok: false, error: error.killed
      ? 'WorldsConsole timed out while operating the editor. Check its current state before retrying.'
      : 'WorldsConsole failed to return a result.' };
  }
}

async function execute(spec, args) {
  let cliArgs;
  try { cliArgs = cliCommand(spec, args); }
  catch (error) { return result({ ok: false, error: error.message }); }
  if (active) {
    return result({ ok: false, error: 'Another editor command is in progress. Retry after it finishes.' });
  }
  active = true;
  try {
    const operation = { setup_motion_sampler: 'setup', remove_motion_sampler: 'remove',
      test_entity_motion: 'verify', batch_test_entity_motion: 'batch' }[spec.name];
    if (operation) {
      return result(await changeMotionSampler(args, runConsole, operation));
    }
    const data = await runConsole(cliArgs);
    if (data.ok && spec.name === 'verify_orbit_runtime') return result(verifyOrbit(data, args));
    if (data.ok && spec.name === 'verify_entity_motion') return result(verifyEntityMotion(data, args));
    return result(data);
  } catch (error) {
    return result({ ok: false, error: error.message });
  } finally {
    active = false;
  }
}

async function handle(line) {
  let request;
  try { request = JSON.parse(line); }
  catch { return fail(null, -32700, 'Invalid JSON'); }
  if (request?.jsonrpc !== '2.0' || typeof request.method !== 'string')
    return fail(request?.id ?? null, -32600, 'Invalid request');
  const { id, method, params } = request;
  if (id === undefined) return;

  let response;
  switch (method) {
    case 'initialize':
      response = {
        protocolVersion: versions.has(params?.protocolVersion) ? params.protocolVersion : '2025-11-25',
        capabilities: { tools: {} },
        serverInfo: { name: 'worlds-console', version: '1.8.0' }
      };
      break;
    case 'ping':
      response = {};
      break;
    case 'tools/list':
      response = { tools };
      break;
    case 'tools/call': {
      const spec = tools.find(candidate => candidate.name === params?.name);
      if (!spec) return fail(id, -32602, 'Unknown tool');
      response = await execute(spec, params.arguments);
      break;
    }
    default:
      return fail(id, -32601, 'Method not found');
  }
  send({ id, result: response });
}

createInterface({ input: process.stdin, crlfDelay: Infinity })
  .on('line', line => { if (line.trim()) void handle(line); });
