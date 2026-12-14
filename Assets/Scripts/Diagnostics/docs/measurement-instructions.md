# Measurement instructions (Lab #8, points 1–2)

## What is measured

Real network traffic of the existing project session: Mirror over the FizzySteamworks
(Steam networking) transport. The monitor hooks the transport layer itself
(`Transport.OnClientDataSent/Received`, `OnServerDataSent/Received`), so the numbers
are the bytes/messages actually crossing the network layer of each process.

## Preconditions

* Unity 6000.3.10f1, project opens without errors after adding `Assets/Scripts/Diagnostics/`.
* Two processes are needed for a meaningful measurement (host PC + VR client),
  exactly the normal game flow: Steam lobby → start → PC hosts, VR connects.
* For a single-machine test use two Unity instances (ParrelSync or a second copy of
  the project) or a real VR headset + PC.
* Make sure the diagnostics panel appears (top-left corner, "[NetworkDiagnostics]").

## Procedure per mode

1. Start the session normally (PC host + VR client, same as usual).
2. Get into the test activity: start the shooting exercise so NPCs move, drive the
   tank so the HullPublisher/TankLink transform sync is active, fire shells.
   Keep the activity going for the whole measurement — traffic must be comparable
   between modes.
3. In the diagnostics panel press the preset button (Baseline / Half-float only /
   Send Rate only / Interest Management only / ALL).
   The panel shows the current mode label and flags.
4. Set the duration (default 60 s; use the same duration for all modes) and press
   **Start measurement**. Wait for the "Measurement finished" console message.
5. Note the summary row appended to `Assets/Scripts/Diagnostics/Results/traffic_*.csv`.
6. Repeat for every mode. Do NOT delete previous CSV files — each measurement
   appends a new file with a unique timestamp.

## Important rules for valid comparison

* Same scene, same objects, same duration, same machine(s) for all modes.
* Let the session run ~10 s after switching a preset before starting a measurement,
  so the new rates are actually in effect.
* The mode label is written into every CSV row; keep one CSV per mode or filter by
  the `mode` column.
* Interest management with a 60-unit range only reduces traffic when objects are
  far apart; with everything in one small area it may show no effect — that is a
  valid result, record it as such.

## Where results go

* Editor (Windows/Linux): `Assets/Scripts/Diagnostics/Results/traffic_<timestamp>.csv`.
* Android build: `Application.persistentDataPath` is used instead when the project
  folder is not writable (the monitor uses `Directory.GetCurrentDirectory()`; on
  Android pull the file via `adb pull /sdcard/Android/data/<package>/files/...`
  or add a share step if needed).

## Comparative table template

| Mode | Sent bytes | Received bytes | Avg sent B/s | Avg recv B/s | Sent msgs | Recv msgs | Synced objects | Δ vs baseline |
|---|---|---|---|---|---|---|---|---|
| baseline | | | | | | | | 0% |
| half_float | | | | | | | | |
| send_rate | | | | | | | | |
| interest | | | | | | | | |
| all_optimized | | | | | | | | |