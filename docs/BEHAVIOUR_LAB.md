# Kerf Behaviour Lab — User & Technical Guide

**Behaviour Lab** is Kerf Studio's visual simulation, debugging, and automated testing workspace for interactive designs and state-machine animations. Instead of using a separate mock preview, Behaviour Lab runs directly on Kerf's actual runtime engine (`KerfRuntime`, `StateMachineRuntime`, `ConstraintsEngine`, and `RetainedSceneGraph`), matching exported `.kerf` documents and `.kfx` runtime packages.

Switch to Behaviour Lab at any time from the top Studio mode selector (**Design | Animate | Behaviour Lab**), via **Window → Behaviour Lab Workspace**, or with **`Alt+3`**.

---

## 1. Workspace Layout Overview

Behaviour Lab uses a four-region developer workspace divided into docked panels around a live interactive stage:

```
┌─────────────────────────────────────────────────────────────────────────────────────────────────┐
│ TOP BAR: [▶ Play] [⏹ Reset] [↻ Restart] [⏭ +1f] [1.0x] [Reduced Motion] │ [● Rec] [⏮][◀ Prev][Next ▶][⏯ Replay] │ [Runtime Badge] [Sync Doc] [Load .kerf/.kfx] [Verify Exported] │
├──────────────────┬───────────────────────────────────────────────────────┬──────────────────────┤
│ LEFT PANEL       │ CENTER PREVIEW VIEWPORT                               │ RIGHT PANEL          │
│                  │  Viewport bar: [Artboard/Presets] [W × H] [Apply]     │ Tabs:                │
│ • SCENARIOS      │                [SM: <name> | State: <state>] [- % + Fit] │ • State Inspector │
│   (+ New, Dup,   │                                                       │ • Test Results       │
│    Del, ↑, ↓)    │  Interactive canvas (pointer + keyboard listeners)    │ • Compatibility      │
│   [▶ Run]        ├───────────────────────────────────────────────────────┤                      │
│   [Run Checked]  │ BOTTOM PANEL: EVENT TIMELINE                          │  Live state, inputs, │
│   [Run All]      │  Filters: All | Transitions | Inputs | Interactions | │  triggers, recent    │
│ • Visual Scenario│           Animations | Errors                [Clear]  │  transitions, errors │
│   Builder        │  #1 0.00s  Event badge · target · summary   [State]   │  & test/matrix runs  │
└──────────────────┴───────────────────────────────────────────────────────┴──────────────────────┘
```

---

## 2. Top Simulation, Time-Travel & Verification Bar

The top control bar is grouped into three functional clusters:

### Live Transport & Runtime Modifiers (Left)
- **`▶ Play` / `⏸ Pause`**: Starts or pauses the 60 Hz (`16 ms`) simulation tick loop (`BehaviourSession.Start()` / `Pause()`).
- **`⏹ Reset`**: Stops live playback, resets step execution index to `0`, and restores the document's initial rest pose and entry state (`BehaviourSession.Reset()`).
- **`↻ Restart`**: Restarts the active state-machine/timeline animation clip cleanly while keeping simulation state intact.
- **`⏭ +1f`**: Stops continuous playback and advances the runtime by exactly one deterministic `1/60s` (`0.0167s`) frame step—useful for inspecting frame-accurate transitions and easing curves.
- **Speed (`1.0x` / `2.0x` / `0.5x`)**: Cycles simulation playback multiplier between `1.0x`, `2.0x`, and `0.5x`.
- **Reduced Motion (`Reduced Motion: Off` / `On`)**: Sets `StateMachineRuntime.ReducedMotion` so state transitions complete immediately with reduced or zero transition duration, matching accessibility-friendly playback behavior.

### Time-Travel Debugger (Center)
- **`● Rec On` / `○ Rec Off`**: Toggles recording of runtime events and deterministic user commands into `BehaviourRecorder`. Turning recording off preserves the current log without capturing further steps.
- **`⏮`** *(Jump to start)*: Pauses live playback and rewinds the runtime to entry index `0`.
- **`◀ Prev`** *(Previous recorded step)*: Stops live playback and seeks backward one recorded event entry (`BehaviourSession.StepBackward()`).
- **`Next ▶`** *(Next recorded step)*: Stops live playback and advances forward one recorded event entry (`BehaviourSession.StepForward()`).
- **`⏯ Replay`** *(Replay from start)*: Stops live playback and deterministically replays all recorded commands from the beginning (`BehaviourSession.ReplayFromStart()`).
- **Status Indicator (`Live` / `Ready` / `Replay @ ...`)**: Shows whether the runtime is executing live or parked at a historical time-travel step.

### Runtime Source & Export Parity (Right)
- **Runtime Source Badge (`Runtime: Editor Preview` / `.kerf` / `.kfx`)**: Displays whether Behaviour Lab is inspecting the active in-memory Studio document or an externally loaded package.
- **`Sync Doc`**: Re-attaches the latest edits from Design/Animate mode into Behaviour Lab without leaving the workspace.
- **`Load .kerf/.kfx`**: Opens a standalone `.kerf` project or exported `.kfx` runtime package directly inside Behaviour Lab via `KerfRuntime.LoadFile`.
- **`Verify Exported`**: Exports the active document to temporary `.kerf` and `.kfx` artifacts, runs every saved scenario independently against `EditorPreview`, `.kerf`, and `.kfx`, and compares final states, input values, and pass/fail parity across all three targets.

---

## 3. Left Panel — Scenarios & Visual Scenario Builder

### Scenario Management (`SCENARIOS`)
Manage repeatable interaction tests saved inside your `.kerf` document (`KerfDocument.BehaviourLab`) and embedded into `.kfx` exports (`behaviour-lab.json`):

- **`+ New` / `Dup` / `Del` / `↑` / `↓`**: Create, duplicate, delete, or reorder scenarios.
- **`▶ Run`**: Runs the currently selected scenario in isolation (resets the runtime to a clean initial pose first, applies the scenario's `TestConfiguration`, executes every step, evaluates every assertion, and opens the **Test Results** tab).
- **`Run Checked` / `Run All`**: Batch-executes checked scenarios or all scenarios sequentially with full state isolation between runs so one failure never leaks state into the next test.

### Visual Scenario Builder
Selecting a scenario opens its visual editor below the scenario list:

1. **SCENARIO DETAILS**: Edit the scenario name (marked dirty in document history automatically).
2. **ACTIONS (`N`)**:
   - Use **Up (`↑`) / Down (`↓`) / Delete (`✕`)** on any action card to reorder or remove steps.
   - Click **`▶ Step #N`** in the action header to execute the scenario one step at a time while watching live state transitions, inputs, and viewport visuals update immediately.
   - Use **Add Action** to append steps without writing code. Supported `ScenarioActionType` steps:
     - `TriggerEvent`: Fires a named state-machine trigger input (`trigger`).
     - `SetInput`: Sets any input or ViewModel property (`input`, `value`).
     - `ToggleBoolInput`: Toggles a boolean input (`input`).
     - `ChangeNumberInput`: Sets a numeric input (`input`, `value`).
     - `ChangeStringInput`: Sets a string/ViewModel text input (`input`, `value`).
     - `WaitDuration`: Advances the simulation clock for a fixed duration (`seconds`).
     - `WaitUntilState`: Steps the simulation until a named state becomes active or `TimeoutSeconds` elapses (`state`, `timeout`).
     - `PointerEvent`: Dispatches `Enter`, `Exit`, `Down`, `Up`, `Move`, `Drag`, or `Click` at canvas coordinates (`kind`, `x`, `y`).
     - `KeyInput`: Dispatches a keyboard key event (`key`).
     - `SemanticAction`: Dispatches a semantic accessibility/action trigger (`action`).
     - `RestartAnimation`: Restarts the active animation clip while preserving state inputs.
     - `ResetSimulation`: Resets state machine and layers back to entry rest pose.
     - `PauseExecution` / `ResumeExecution`: Pauses or resumes simulation advancement inside a step sequence.
3. **ASSERTIONS (`N`)**:
   - Every assertion is evaluated against actual runtime state—never merely whether steps ran without throwing. Supported `ScenarioAssertionType` checks:
     - `ExpectedState`: Asserts the active state matches the expected state name.
     - `ExpectedInputValue`: Asserts an exposed input or ViewModel property matches a target value (`Equals`, `NotEquals`, `GreaterThan`, `LessThan`, `Contains`).
     - `ExpectedEvent`: Asserts a named trigger, state-entered event, reported event, or interaction event occurred during execution.
     - `ExpectedTransition`: Asserts a transition from source state to destination state executed.
     - `AnimationCompleted`: Asserts animation playback completed for a target state/clip.
     - `NoRuntimeError`: Asserts zero runtime errors were emitted during execution.
4. **TEST CONFIGURATION**:
   - Configure per-scenario **Viewport (`W × H`)**, **Speed (`PlaybackSpeed`)**, **Reduced Motion**, and optional **Start State** override (`StartingStateName`).

---

## 4. Center Panel — Live Preview Viewport

The preview stage renders your actual document through `BehaviourLabPreviewHost`, `RetainedSceneGraph`, and `GpuRenderer`:

- **Viewport Presets & Custom Dimensions**: Switch between **`Artboard`**, **`1280 x 720`**, **`768 x 1024`**, **`375 x 667`**, or type custom `W × H` pixel bounds and click **`Apply`**. The dashed teal frame outlines the simulated container/artboard bounds and triggers responsive `ConstraintsEngine.Solve`.
- **Direct Interactive Testing**: Hover, click, drag, and press keys directly inside the preview viewport. Pointer coordinates and keyboard/text events are forwarded into `StateMachineRuntime` listeners (`PointerEnter`, `PointerExit`, `PointerDown`, `PointerUp`, `PointerMove`, `PointerDrag`, `Click`, `Keyboard`, `TextInput`) while live state updates appear in the HUD (`SM: <MachineName> | State: <CurrentState>`).
- **Zoom Controls**: Adjust preview zoom with **`-`**, **`+`**, **`Fit`**, or mouse-wheel/pan navigation inside the viewport without leaving Behaviour Lab.

---

## 5. Bottom Panel — Event Timeline & Time-Travel Inspection

Every action, input mutation, state transition, animation event, and diagnostic error during live simulation or scenario execution is logged chronologically in the **EVENT TIMELINE**:

- **Category Filter Pills**: Filter entries by **`All`**, **`Transitions`**, **`Inputs`**, **`Interactions`**, **`Animations`**, or **`Errors`**, or reset the log with **`Clear`**.
- **Row Details**: Each row displays sequence index (`#1`), logical simulation timestamp (`0.00s`), color-coded `ExecutionEventKind` badge (`SimulationReset`, `PointerEvent`, `KeyboardEvent`, `EventTriggered`, `InputChanged`, `TransitionStarted`, `TransitionCompleted`, `StateEntered`, `AnimationStarted`, `AnimationCompleted`, `AnimationLooped`, `ReportedEvent`, `RuntimeWarning`, `RuntimeError`), source/target details, and `[ActiveState]` on the right.
- **Click-to-Inspect Time Travel**: Selecting any timeline entry pauses live simulation and replays/seeks the runtime deterministically to that exact recorded step index so you can inspect the canvas visual pose and State Inspector values as they existed at that moment.

### Determinism Scope
`BehaviourRecorder` records deterministic user/runtime commands (`Step`, `SetInput`, `TriggerEvent`, `PointerEvent`, `KeyInput`, `TextInput`, `SemanticAction`, `SetPlaybackSpeed`, `SetReducedMotion`, `RestartAnimation`, `Pause`, `Resume`, `SetViewportSize`) keyed by logical tick and `dt` delta. Seeking or replaying resets `KerfRuntime` to its rest pose and replays the exact command sequence up to the target entry index, ensuring repeatable reproduction without stale frame snapshots.

---

## 6. Right Inspector Tabs

### 1) `State Inspector`
Displays live internal telemetry synchronized continuously with the active runtime:
- **LIVE SIMULATION STATE**:
  - `State Machine`: Active state machine name
  - `Active State`: Current state name (`Entry`, `Hovered`, `Error`, etc.)
  - `Active Transition`: Any in-flight transition (or `None`)
  - `Playback`: `Playing` or `Paused`, simulation elapsed time (`0.00s`), and speed multiplier (`1.0x`)
  - `Viewport`: Current simulated dimensions and `ReducedMotion` status
- **INPUTS & TRIGGERS**: Lists every exposed State Machine input and ViewModel property with live interactive controls—toggle booleans (`True` / `False`), fire triggers immediately (`⚡ Fire`), or edit numeric/string values (`Set` / `Enter`).
- **RECENT TRANSITIONS**: Latest transition start/completion timestamps and paths (`Entry -> Hovered`).
- **RUNTIME DIAGNOSTICS**: Any runtime errors or validator warnings emitted during execution (or `No runtime errors.`).

### 2) `Test Results`
Shows execution summaries for single, checked, batch (`Run All`), and parity (`Verify Exported`) runs:
- Scenario name, runtime source (`EditorPreview`, `ExportedKerfFile`, `ExportedKfxPackage`), pass/fail status indicator, step count (`ExecutedSteps / TotalSteps`), passed/failed assertion breakdown, duration in milliseconds, and final active state.
- Failed assertions display clear expected vs. actual diagnostics and error messages.

### 3) `Compatibility`
Click **`▶ Run Compatibility Matrix`** to run the selected scenario automatically across multiple runtime conditions and compare results side-by-side in a single report (`CompatibilityTestMatrixRunner`):

| Variant | Viewport | Speed | Reduced Motion | Purpose |
|---|---|---|---|---|
| `Desktop 1280x720 (1.0x)` | `1280 × 720` | `1.0x` | `Off` | Standard desktop responsive bounds & constraints |
| `Tablet 768x1024 (1.0x)` | `768 × 1024` | `1.0x` | `Off` | Portrait tablet layout & constraint reflow |
| `Mobile 375x667 (1.0x)` | `375 × 667` | `1.0x` | `Off` | Narrow mobile viewport clipping & layout |
| `Slow Speed (0.5x)` | Scenario default | `0.5x` | `Off` | Transition duration & slow timing stability |
| `Fast Speed (2.0x)` | Scenario default | `2.0x` | `Off` | High-speed step advancement & completion timing |
| `Reduced Motion` | Scenario default | `1.0x` | `On` | Accessibility reduced-motion transition completion |
| `Repeated Sequence (2x)` | Scenario default | `1.0x` | Default | Back-to-back reset + replay idempotence |
| `Unexpected Events Prefix` | Scenario default | `1.0x` | Default | Resilience against unrelated `Escape` key + semantic action before scenario steps |

---

## 7. Persistence & Architecture Reference

- **Document Schema (`BehaviourLabData`)**: Stored directly on `KerfDocument.BehaviourLab` (version `1.0.0`, preserved across document save/load and schema migrations in [BehaviourLabModels.cs](../native-windows/src/Model/BehaviourLabModels.cs) and [DocumentMigrations.cs](../native-windows/src/Model/DocumentMigrations.cs)).
- **`.kfx` Package Embedding**: When `BehaviourLab.Scenarios` contains scenarios, exporting a `.kfx` archive writes `behaviour-lab.json` inside the package and restores it on import ([KfxPackage.cs](../native-windows/src/IO/KfxPackage.cs)).
- **Core Runtime & Engine Files**:
  - [IBehaviourRuntime.cs](../native-windows/src/Runtime/IBehaviourRuntime.cs) — Runtime abstraction & observability contract
  - [KerfRuntime.cs](../native-windows/src/Runtime/KerfRuntime.cs) — Independent runtime loader (`LoadFile`, rest-pose capture/restore, `ConstraintsEngine.Solve`)
  - [StateMachineObservability.cs](../native-windows/src/Engine/Animation/StateMachineObservability.cs) & [StateMachineRuntime.cs](../native-windows/src/Engine/Animation/StateMachineRuntime.cs) — Telemetry hooks & `ReducedMotion` support
  - [BehaviourSession.cs](../native-windows/src/Engine/BehaviourLab/BehaviourSession.cs) — Isolated runtime controller hosting simulation state
  - [BehaviourRecorder.cs](../native-windows/src/Engine/BehaviourLab/BehaviourRecorder.cs) — Deterministic command recording & time-travel replay
  - [BehaviourScenarioRunner.cs](../native-windows/src/Engine/BehaviourLab/BehaviourScenarioRunner.cs) — Step executor, assertion evaluator, and `.kerf`/`.kfx` parity verification
  - [CompatibilityTestMatrixRunner.cs](../native-windows/src/Engine/BehaviourLab/CompatibilityTestMatrixRunner.cs) — 8-variant compatibility matrix runner
  - [BehaviourLabView.cs](../native-windows/src/UI/BehaviourLab/BehaviourLabView.cs) & [BehaviourLabPreviewHost.cs](../native-windows/src/UI/BehaviourLab/BehaviourLabPreviewHost.cs) — Behaviour Lab workspace UI & live interactive stage
