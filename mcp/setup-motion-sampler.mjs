import { createHash, randomInt, randomUUID } from 'node:crypto';
import { readFile, realpath, unlink, writeFile } from 'node:fs/promises';
import { homedir } from 'node:os';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { motionMarker, verifyEntityMotion } from './entity-motion-verification.mjs';

const readableLetters = 'acefghkmnprstuvw';
const samplerFile = 'RuntimeMotionProbe.ts';
const samplerUrl = new URL(`./${samplerFile}`, import.meta.url);
const legacySamplerHash = 'b941cac834d172c28cadb7f872927eaa9e531d32bab785c1e39ad76b27a73a88';
const normalizeSource = source => source.replace(/^\uFEFF/, '').replace(/\r\n/g, '\n');
const tsLiteral = value => JSON.stringify(value).replace(/\u2028/g, '\\u2028').replace(/\u2029/g, '\\u2029');

function observerName(seed) {
  const hash = createHash('sha256').update(seed, 'utf16le').digest('hex').slice(0, 8);
  return `Watcher${Array.from(hash, digit => readableLetters[parseInt(digit, 16)]).join('')}`;
}

function observerComponent(name, setup) {
  return `

class ${name} extends hz.Component<typeof ${name}> {
  static propsDefinition = {};

  start() {
    this.entity.visible.set(false);
    this.entity.collidable.set(false);
${setup}
  }
}

hz.Component.register(${name});
`;
}

export function makeObserver(entity) {
  const name = observerName(entity);
  const source = `import * as hz from 'horizon/core';
import { RuntimeMotionSampler } from './RuntimeMotionProbe';` + observerComponent(name,
    `    const target = this.world.findEntity(${tsLiteral(entity)});
    if (!target) return;
    const sampler = new RuntimeMotionSampler(target);
    this.connectLocalBroadcastEvent(hz.World.onUpdate, () => sampler.update());`);
  return { name, source };
}

export function makeBatchObserver(tests, samplerSource) {
  const name = observerName(randomUUID());
  const filter = `MOB${String(randomInt(10000000)).padStart(7, '0')}`;
  const targets = tests.map(({ entity }, index) => ({ entity, marker: `${filter}${index}` }));
  // Inline the packaged sampler so the disposable batch never edits an installed shared module.
  const source = samplerSource.trimEnd() + observerComponent(name,
    `    const samplers: RuntimeMotionSampler[] = [];
    for (const { entity, marker } of ${tsLiteral(targets)}) {
      const target = this.world.findEntity(entity);
      if (target) samplers.push(new RuntimeMotionSampler(target, marker));
    }
    this.connectLocalBroadcastEvent(hz.World.onUpdate, () => {
      for (const sampler of samplers) sampler.update();
    });`);
  return { name, source, filter, targets };
}

async function matchingFile(path, expected, compatibleHash) {
  const resolved = await realpath(path).catch(error => {
    if (error.code === 'ENOENT') return null;
    throw error;
  });
  if (resolved === null) return false;
  if (resolved.toLowerCase() !== path.toLowerCase())
    throw new Error('A sampler source path is already in use by a different file. Inspect the world scripts before retrying.');
  const actual = normalizeSource(await readFile(path, 'utf8'));
  if (actual !== normalizeSource(expected) &&
      (!compatibleHash || createHash('sha256').update(actual).digest('hex') !== compatibleHash))
    throw new Error('A sampler source path is already in use by a different file. Inspect the world scripts before retrying.');
  return true;
}

const requireSuccess = reply => {
  if (!reply.ok) throw new Error(reply.error);
  return reply;
};

const matchesObserverName = (row, observer) =>
  row.name.replace(/\s/g, '').toLowerCase() === observer.toLowerCase();

async function removeObserver(execute, observer, observerPath, source, allowUnattached = false) {
  await execute('remove-motion-observer', observer, ...(allowUnattached ? ['allow-unattached'] : []));
  if (await matchingFile(observerPath, source)) await unlink(observerPath);
  if (await matchingFile(observerPath, source)) throw new Error('The observer script is still present.');
}

async function measureNewObservers(execute, tests, targets, filter, startedAt) {
  await delay(1800);
  const results = targets.map(({ entity, marker }) => ({ entity, marker, ok: false }));
  const complete = (result, index) => result.ok &&
    (tests[index].yawRate === undefined || result.measured.yawRate !== null);
  for (let attempt = 0; attempt < 2; attempt++) {
    try {
      const consoleData = await execute('read-editor-console', filter);
      for (const [index, target] of targets.entries()) {
        if (complete(results[index], index)) continue;
        let verification = verifyEntityMotion(consoleData, tests[index], Date.now(), target.marker);
        if (verification.ok && Date.parse(verification.sampledAt) < startedAt)
          verification = { ok: false, reason: 'sample_predates_simulation', error: 'The visible motion sample predates this test.' };
        if (verification.ok || !results[index].ok) results[index] = { ...target, ...verification };
      }
      if (results.every(complete)) break;
    } catch (error) {
      for (const result of results) if (!result.ok) result.error = error.message;
    }
  }
  return results;
}

export async function changeMotionSampler(args, runConsole, operation) {
  const { world, entity } = args;
  const batch = operation === 'batch';
  const tests = batch ? args.tests : [args];
  const plan = batch ? makeBatchObserver(tests, await readFile(samplerUrl, 'utf8')) : makeObserver(entity);
  const { name: observer, source } = plan;
  const info = { world, ...(batch ? {} : { entity }), observer, script: observer };
  const temporary = batch || operation === 'verify';
  let execute;
  let observerPath;
  let restore = false;
  let createdHere = false;
  let attached = false;
  let simulationTestStarted = false;
  let phase = 'check_world';
  let result;
  try {
    const state = requireSuccess(await runConsole(['get-state', '--world', world]));
    if (!/^\d+$/.test(state.worldId)) throw new Error('Could not verify the open world ID.');
    info.worldId = state.worldId;
    execute = async (command, ...values) => requireSuccess(await runConsole([
      command, '--world', world, ...values, '--expect-id', state.worldId
    ]));
    const root = await realpath(join(homedir(), 'AppData', 'LocalLow', 'Meta', 'Horizon Worlds'));
    const scriptDir = join(root, state.worldId, 'scripts');
    if ((await realpath(scriptDir)).toLowerCase() !== scriptDir.toLowerCase())
      throw new Error('Could not verify the open world’s script directory.');

    phase = 'check_observer';
    observerPath = join(scriptDir, `${observer}.ts`);
    const hasObserverScript = await matchingFile(observerPath, source);
    if (operation !== 'remove' && !batch) await execute('select-entities', entity);
    const { rows } = await execute('list-hierarchy');
    if (batch && tests.some(test => rows.filter(row => matchesObserverName(row, test.entity)).length !== 1))
      throw new Error('Each batch target must appear as one visible row in Hierarchy.');
    const matchingHosts = rows.filter(row => matchesObserverName(row, observer));
    if (matchingHosts.length > 1 || (matchingHosts.length !== 0) !== hasObserverScript)
      throw new Error(`Observer ${observer} and its script must either be absent or both present with the observer visible in Hierarchy.`);
    if (temporary && hasObserverScript)
      throw new Error(batch ? 'A watcher with the generated name already exists.'
        : `An observer already exists for '${entity}'. Use verify_entity_motion to read it directly.`);
    if (operation === 'remove' && !hasObserverScript)
      return { ok: true, ...info, removed: false, alreadyAbsent: true };

    phase = 'stop_simulation';
    const simulation = await execute('set-world-simulation', 'off');
    restore = simulation.simulation.changed;
    if (operation === 'remove') {
      phase = 'remove_observer';
      await removeObserver(execute, observer, observerPath, source);
      result = { ok: true, ...info, removed: true, alreadyAbsent: false, observerScriptRemoved: true };
    } else {
      phase = 'check_sampler_source';
      const template = batch ? undefined : await readFile(samplerUrl, 'utf8');
      const samplerPath = join(scriptDir, samplerFile);
      const hasSampler = batch || await matchingFile(samplerPath, template, legacySamplerHash);
      if (!hasObserverScript) {
        phase = 'create_observer';
        try {
          await execute('create-primitive', 'box', observer);
        } catch (error) {
          if (!error.message.startsWith(`Could not verify the rename to '${observer}'.`)) throw error;
          const readback = await execute('list-hierarchy');
          const namedRows = readback.rows.filter(row => matchesObserverName(row, observer));
          if (namedRows.length !== 1 || !namedRows[0].selected) throw error;
        }
        createdHere = true;
      }
      if (!hasObserverScript || !hasSampler) {
        phase = 'install_scripts';
        if (!hasSampler) await writeFile(samplerPath, template, { flag: 'wx' });
        if (!hasObserverScript) await writeFile(observerPath, source, { flag: 'wx' });
        await delay(8000);
      }
      phase = 'attach_observer';
      let attachment;
      try {
        attachment = await execute('attach-script', observer, observer);
      } catch (error) {
        if (!error.message.includes('component was not visible in the script picker')) throw error;
        attachment = await execute('attach-script', observer, observer);
      }
      attached = true;
      result = { ok: true, ...info, created: !hasObserverScript, attachment: attachment.attachment };
      if (temporary) {
        phase = 'start_verification';
        const startedAt = Date.now();
        simulationTestStarted = true;
        await execute('set-world-simulation', 'on');
        phase = 'verify_motion';
        const filter = batch ? plan.filter : motionMarker(entity);
        const targets = batch ? plan.targets : [{ entity, marker: filter }];
        const verifications = await measureNewObservers(execute, tests, targets, filter, startedAt);
        const incomplete = verifications.find(verification => !verification.ok);
        result = { ...result, ok: !incomplete, passed: verifications.every(verification => verification.passed === true),
          ...(batch ? { verifications } : { verification: verifications[0] }),
          ...(incomplete ? { phase, error: incomplete.error } : {}) };
      }
    }
  } catch (error) {
    result = { ok: false, ...info, phase, error: error.message };
  } finally {
    if (temporary && createdHere) {
      try {
        if (simulationTestStarted) await execute('set-world-simulation', 'off');
        await removeObserver(execute, observer, observerPath, source, !attached);
        result.cleanup = { ok: true, removed: true, observerScriptRemoved: true };
      } catch (error) {
        if (result.ok) Object.assign(result, { phase: 'cleanup', error: error.message });
        result.ok = false;
        result.cleanup = { ok: false, error: error.message };
      }
    }
  }

  if (restore) {
    try {
      await execute('set-world-simulation', 'on');
      result.simulationRestored = true;
    } catch (error) {
      return { ...result, ok: false, phase: result.ok ? 'restore_simulation' : result.phase,
        error: result.ok ? error.message : result.error, simulationRestoreError: error.message };
    }
  }
  return result;
}
