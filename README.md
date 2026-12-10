# HorizonDesktopEditorMCP

A Windows console app and local MCP server for Meta Horizon Worlds Desktop Editor. The server exposes 29 tools for draft inspection, scene edits, simulation, and runtime motion verification. The console app uses the visible Windows editor, including OCR for Hierarchy, Properties, and Console readback. TypeScript sampler components read world runtime data during simulation.

## 1. Install prerequisites

- A 64-bit Windows PC with Meta Horizon Worlds Desktop Editor and access to the world you want to edit.
- [.NET 9 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/9.0) for the included framework-dependent executable. Install the **Desktop Runtime** distribution. Building from source requires the .NET 9 SDK.
- Node.js 22 or later for the MCP server. The server uses Node's standard library and needs no `npm install`. [Node.js downloads](https://nodejs.org/en/download)
- Git and access to this private GitHub repository. [Git downloads](https://git-scm.com/downloads)
- A local MCP client such as Google Antigravity, Claude Desktop, Claude Code, or Codex. Run the client on the same interactive Windows desktop as the editor.
- An unlocked desktop, English editor UI, and Windows English OCR support. Keep Hierarchy and Properties visible. Use a window at least 900 × 500 pixels, or 1200 × 750 for Build placement. A maximized window works well for Console readback.

## 2. Clone the repository

Authenticate GitHub as an account with access to this private repository, then run the following in PowerShell.

```powershell
git clone https://github.com/AndrewwAr/HorizonDesktopEditorMCP.git
Set-Location HorizonDesktopEditorMCP
node --version
dotnet --list-runtimes
```

The runtime list should include `Microsoft.WindowsDesktop.App` 9.x. Keep the executable and its companion files together under `bin/win-x64/`.

## 3. Check the console app

1. Open a draft in Worlds Desktop Editor and bring the editor to the foreground. Use a disposable copy for write and playtest workflows.
2. Copy the exact draft name. For the second command, substitute an entity name visible in Hierarchy.
3. From the repository root, run the following.

```powershell
$world = 'Match 3 MCP Test'
$entity = 'SpawnPoint'
.\bin\win-x64\WorldsConsole.exe get-state --world $world
.\bin\win-x64\WorldsConsole.exe entity position --world $world --name $entity
```

The first command identifies the live world and returns `worldId`. The second selects the entity and returns its displayed position as JSON. These example world and entity names refer to the original development fixture. Substitute names from your own open draft. Commands return exit code `0` on success and `1` on error. Set `WORLDS_CONSOLE_TRACE=1` before invoking the console to emit OCR diagnostics to stderr.

## 4. Connect an AI agent over MCP

Choose the section for your client. All four connect to the same local `stdio` server.

### Google Antigravity for Windows

1. In the Antigravity app, open **Customizations → Installed → MCP Servers**. Use **Copy Config File Path** to find `mcp_config.json`. In Antigravity IDE, use the agent panel's **MCP Servers → Manage MCP Servers → View raw config**.
2. Add the `horizon_desktop` entry from the [shared JSON example](#shared-json-configuration). Use your actual Windows paths and keep any existing server entries.
3. Save the file, then restart `horizon_desktop` from its **More actions** menu or reopen Antigravity. Check that the server appears under installed MCP servers, then run the [first tool call](#verify-the-connection).

[Google Antigravity MCP documentation](https://antigravity.google/docs/mcp/)

### Claude Desktop for Windows

1. Open the Claude Desktop app and select **Settings → Developer → Edit Config** to open `claude_desktop_config.json`.
2. Add the `horizon_desktop` entry from the [shared JSON example](#shared-json-configuration). Use your actual paths and save the file.
3. Quit Claude Desktop completely and reopen it. Confirm the local tools are available in a chat, then run the [first tool call](#verify-the-connection). Use a session running on this Windows PC. Cloud sessions cannot reach this local editor process.

[Claude Desktop local MCP setup](https://modelcontextprotocol.io/docs/develop/connect-local-servers)

### Claude Code on Windows

Run these commands in native Windows PowerShell from the cloned repository root. Local scope registers the server for your user in this checkout.

```powershell
$node = (Get-Command node -ErrorAction Stop).Source
$server = (Resolve-Path .\mcp\server.mjs).Path
claude mcp add --transport stdio --scope local horizon_desktop -- $node $server
claude mcp get horizon_desktop
```

Start Claude Code from the same checkout. Use `/mcp` to verify the connection, then run the [first tool call](#verify-the-connection). [Claude Code MCP documentation](https://code.claude.com/docs/en/mcp)

### Codex on Windows

From the cloned repository root, run these PowerShell commands to register the server under `horizon_desktop`.

```powershell
$node = (Get-Command node -ErrorAction Stop).Source
$server = (Resolve-Path .\mcp\server.mjs).Path
codex mcp add horizon_desktop -- $node $server
codex mcp get horizon_desktop
```

Start a new local Codex session and run the [first tool call](#verify-the-connection). In the Codex IDE extension, you can also add a server through **MCP servers → Add server → STDIO**. Use the `command` and `args` values below, then restart the extension. [Codex MCP documentation](https://developers.openai.com/codex/mcp)

### Shared JSON configuration

For Antigravity, Claude Desktop, and other clients that use `mcpServers` JSON, replace the example paths with absolute paths to your `node.exe` and cloned `mcp/server.mjs`. Run `(Get-Command node).Source` and `(Resolve-Path .\mcp\server.mjs).Path` from the repository root to find them. Use forward slashes in the JSON paths.

```json
{
  "mcpServers": {
    "horizon_desktop": {
      "command": "C:/Program Files/nodejs/node.exe",
      "args": ["C:/Projects/HorizonDesktopEditorMCP/mcp/server.mjs"]
    }
  }
}
```

If the config file already has an `mcpServers` object, merge only the `horizon_desktop` entry into that object.

### Verify the connection

Open a draft in Worlds Desktop Editor on the same Windows desktop. Bring the editor to the foreground before the tool call. In your agent, ask the following, substituting the exact draft name.

> Call `get_editor_state` on `horizon_desktop` for the open draft `Match 3 MCP Test`. Return the `world` and `worldId` from the result.

A successful response contains `ok: true` and the draft's `worldId`. If the server connects but reports `Expected one open Worlds editor`, check that a draft is loaded and its name matches. `tools/list` is the authoritative schema for all inputs.

## 5. Run tools from an AI agent

Give the agent the exact open draft name, target entities, requested edits, and what counts as verification. This is a read-only world inspection example that changes the editor selection.

> Use `horizon_desktop`. Call `get_editor_state` for `Match 3 MCP Test`, then inspect `SpawnPoint` and return the position and world ID from the tool response.

For edits, use `inspect_entity` before the write. After the write, compare the reported readback or inspect the entity again. OCR can leave fields null. A timeout after input may leave a partial change, so inspect the current state before retrying. Keep tool calls sequential and avoid interacting with the editor during a call.

### Tool catalog

- **Editor and reads:** `get_editor_state`, `list_hierarchy`, `select_entities`, `clear_selection`, `inspect_entity`, `read_entity_position`, `capture_viewport`, `capture_clean_viewport`, `read_editor_console`.
- **Draft writes:** `set_entity_position`, `set_transform`, `set_position_vector`, `rename_entity`, `create_primitive`, `set_entity_motion`, `create_trigger_zone`, `configure_trigger_zone`, `attach_script`.
- **Simulation and Preview:** `set_world_simulation`, `start_preview`, `stop_preview`, `move_preview_player`, `read_approach_probe_events`.
- **Motion verification:** `verify_orbit_runtime`, `verify_entity_motion`, `setup_motion_sampler`, `remove_motion_sampler`, `test_entity_motion`, `batch_test_entity_motion`.

### Example tool inputs

Call `get_editor_state` with the exact open draft name.

```json
{"world":"Match 3 MCP Test"}
```

Call `inspect_entity` with a visible, unambiguous Hierarchy name. `select_entities` uses a one-item `entities` array.

```json
{"world":"Match 3 MCP Test","entity":"SpawnPoint"}
```

Call `test_entity_motion` on an animated entity you want to check. Use signed `yawRate` in degrees per second, signed world-space `velocity` in meters per second, or both.

```json
{"world":"Match 3 MCP Test","entity":"OrbitBox","velocity":{"x":0,"y":0,"z":0},"yawRate":30}
```

Call `batch_test_entity_motion` for up to four unique targets in one simulation session. This example requires the sample `Glider` and `OrbitBox` entities with their animations already configured.

```json
{
  "world": "Match 3 MCP Test",
  "tests": [
    {"entity":"Glider","yawRate":0},
    {"entity":"OrbitBox","velocity":{"x":0,"y":0,"z":0},"yawRate":30}
  ]
}
```

Use `passed` for the motion result and `cleanup.ok` for confirmed removal of a disposable watcher. `ok: true` and `passed: false` means the measurement completed and an expectation did not match. Inspect each entry in `verifications` for a batch. `ok: false` indicates a tool or evidence error. If cleanup is unconfirmed, read the reported `observer`, `script`, and `phase` before acting on the draft. Single tests may install the shared sampler module if it is absent. Batch tests use a self-contained temporary watcher. The temporary workflows sample the target without editing its animation script.

## 6. Keep the editor state observable

- `list_hierarchy` returns visible rows. Reveal collapsed or offscreen targets before targeting them. Runtime samplers use exact case-sensitive names.
- Authoring simulation and device Preview have separate controls. A successful Preview start confirms the toolbar state. Confirm that Preview has loaded and observe a player event or displacement before claiming player interaction succeeded. The original Trigger Zone test reached the loading screen without an observed entry event.
- Keep the Console panel wide enough to show telemetry. A stale or truncated sample fails verification. Glider reverses direction, so a velocity sample taken across a turn can report an intermediate rate.
- The app targets an interactive editor. World drafts, editor credentials, and machine-specific configuration live outside this repository.

## Optional sample scripts

- [`examples/OrbitRig.ts`](examples/OrbitRig.ts) animates a box named `OrbitBox` and five spheres named `OrbitA` through `OrbitE`. Create those entities, set their Motion to Animated, add the script to the draft's standard scripts, and attach its component to each entity. In authoring simulation, `verify_orbit_runtime` accepts `radius: 3` and `periodSeconds: 12` for this fixture.
- [`examples/LinearMotionTest.ts`](examples/LinearMotionTest.ts) moves an Animated box back and forth. Add it and [`mcp/RuntimeMotionProbe.ts`](mcp/RuntimeMotionProbe.ts) to the same standard scripts folder, then attach `LinearMotionTest` to the box named `Glider`.
- [`examples/ApproachProbe.ts`](examples/ApproachProbe.ts) reports player entry and exit when attached to a player-enabled Trigger Zone. `read_approach_probe_events` expects `afterByte: 0` to get the initial log cursor, then the returned `nextByte` for subsequent reads.

## Build and test from source

From the repository root on Windows with the .NET 9 SDK installed, run the following. Publish to `bin/win-x64` so the MCP server can find the rebuilt executable.

```powershell
dotnet publish .\src\WorldsConsole\WorldsConsole.csproj `
  --configuration Release --runtime win-x64 --self-contained false `
  -p:DebugType=None --output .\bin\win-x64
node --test .\mcp\entity-motion-verification.test.mjs .\mcp\orbit-verification.test.mjs
```

The Node tests exercise telemetry parsing, direction checks, stale sample rejection, and batch marker isolation. To verify the desktop path after rebuilding, repeat the console and MCP smoke checks against an open draft.
