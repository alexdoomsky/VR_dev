# Lab #8 — Network Traffic Diagnostics, Optimization & CI/CD

Unity project: `VR_dev` (Unity 6 / Mirror 96 + FizzySteamworks transport over Steam networking).

## Contents

| File | Purpose |
|---|---|
| `NetworkOptimizationSettings.cs` | Central switchboard for optimization modes (ScriptableObject asset, auto-created on first load). |
| `NetworkTrafficMonitor.cs` | Counts real bytes/messages at the Mirror transport layer, samples per second, writes CSV results. |
| `DistanceInterestManagementDiagnostics.cs` | Distance-based Interest Management driven by the settings asset (runtime-toggleable). |
| `NetworkDiagnosticsRunner.cs` | Runtime bootstrap: creates monitor + interest management, applies Send Rate / half-float flags to live components, provides an on-screen control panel. |
| `Results/` | CSV output folder (created automatically on first measurement). |

All strings, comments and class names are in English, as required. Nothing in existing
scenes, prefabs or gameplay scripts was modified — the runner attaches everything at
runtime via `RuntimeInitializeOnLoadMethod` and removes its own GameObjects on quit.

## Optimization modes

Switch presets with the on-screen panel (created automatically at runtime, top-left
corner). Presets:

* **Baseline** — no optimizations. This is the "before" measurement.
* **Half-float only** — enables SmoothSyncMirror's built-in half compression
  (`isPositionCompressed` / `isRotationCompressed` / `isScaleCompressed`), which writes
  position/rotation components as 2-byte halfs instead of 4-byte floats (≈50% per value).
* **Send Rate only** — sets `NetworkManager.sendRate` 60 → 15, SmoothSyncMirror
  `sendRate` 30 → 8, and stretches every `NetworkBehaviour.syncInterval` by 4×.
* **Interest Management only** — enables the distance-based interest management
  component (default visibility range 60 units, rebuild every 0.5 s).
* **ALL** — everything at once.
* Flags can also be toggled individually in `NetworkOptimizationSettings.asset`
  (Inspector) and the preset set to `Custom`.

## Measurement methodology

1. Launch the normal two-player session (PC = host, VR = client) exactly as the
   project normally does (Steam lobby → start). Do not change scenes.
2. Wait until both players are in-game and the exercise/NPCs are running so that
   the traffic reflects real synchronized objects.
3. Use the diagnostics panel: pick a preset, set duration, press **Start measurement**.
   The panel prints live sent/received bytes and message counts.
4. After the measurement finishes, a CSV is appended under
   `Assets/Scripts/Diagnostics/Results/traffic_<timestamp>.csv`. Previous files are
   never overwritten (unique timestamped filenames; overwrite only via
   `NetworkTrafficMonitor.allowOverwrite`).
5. Repeat for each preset, in the same conditions (same scene, same objects, same
   duration). Record the `mode` column of each summary row.

CSV columns: `mode, kind, elapsed_s, sent_bytes, received_bytes, sent_msgs,
received_msgs, window_sent_bytes, window_received_bytes, window_sent_msgs,
window_received_msgs, synced_identities, avg_sent_bps, avg_received_bps,
peak_sent_bps, peak_received_bps, peak_sent_msgs, peak_received_msgs,
send_rate, interest_range, half_float, notes, timestamp, host, network, client_server`.

Rows with `kind=per_second` are sampled once per second during the measurement;
`kind=summary` is written once when the measurement finishes.

### Honest-limitation notes

* The transport is **FizzySteamworks (Steam P2P)**. Transport-level hooks count the
  bytes actually handed to/from the Steam networking layer on each process, which is
  the real on-wire payload for this project. Steam adds its own framing overhead that
  is not visible here; that overhead is identical between modes, so relative
  percentages remain valid.
* A meaningful comparison requires the **same scenario** in every mode: same two
  clients, same objects moving (NPC exercise running, tank driving, shells fired).
* If only a single machine is available, run Host + client via two Unity instances
  (e.g. ParrelSync) — see `docs/measurement-instructions.md`.

## Comparative results table (template)

Fill in with real numbers from the CSV summary rows. Do not invent data.

| Mode | Sent (bytes) | Received (bytes) | Avg sent B/s | Avg recv B/s | Messages sent | Messages recv | Synced objects | Δ vs baseline |
|---|---|---|---|---|---|---|---|---|
| baseline | | | | | | | | 0% |
| half_float | | | | | | | | |
| send_rate | | | | | | | | |
| interest | | | | | | | | |
| all_optimized | | | | | | | | |

## GitHub Actions

See `docs/github-actions-manual.md` for the complete step-by-step manual,
including the workflow YAML for Windows client and Android VR client builds.