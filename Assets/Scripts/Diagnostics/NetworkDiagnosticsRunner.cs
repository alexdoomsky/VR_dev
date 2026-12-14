using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Mirror;
using Smooth;
using UnityEngine;

namespace VRDev.Diagnostics
{
    // Runtime bootstrap for the lab #8 network diagnostics tooling.
    //
    // Created automatically via RuntimeInitializeOnLoadMethod - no scene, prefab
    // or existing script has to be modified. It:
    //   * creates the NetworkTrafficMonitor (transport-level byte/message counters),
    //   * creates the DistanceInterestManagementDiagnostics component,
    //   * applies "Send Rate reduction" and "Half-float packing" flags to the
    //     live network components at runtime,
    //   * shows an OnGUI panel to switch presets and start/stop measurements.
    //
    // Everything is additive: deleting the Diagnostics folder returns the project
    // to its previous behavior exactly.
    public class NetworkDiagnosticsRunner : MonoBehaviour
    {
        static NetworkDiagnosticsRunner instance;

        NetworkOptimizationSettings settings;
        NetworkTrafficMonitor monitor;
        DistanceInterestManagementDiagnostics interest;

        // ----- GUI state -----
        bool guiVisible = true;
        string durationText = "60";
        string labelInput = "";
        string lastResultPath = "";
        Vector2 scroll;
        bool panelOpen = true;

        // original values captured once, so Baseline restores project defaults
        int originalManagerSendRate = -1;
        readonly List<SmoothSyncMirror> smoothSyncs = new List<SmoothSyncMirror>();
        readonly Dictionary<string, float> intervalOverrides = new Dictionary<string, float>();
        int smoothSyncRefreshFrame = -1000;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoStart()
        {
            if (instance) return;
            var go = new GameObject("[NetworkDiagnostics]");
            UnityEngine.Object.DontDestroyOnLoad(go);
            instance = go.AddComponent<NetworkDiagnosticsRunner>();
        }

        void Awake()
        {
            if (instance && instance != this) { Destroy(gameObject); return; }
            instance = this;

            settings = NetworkOptimizationSettings.Load();
            durationText = settings.measurementDurationSec.ToString(CultureInfo.InvariantCulture);

            var monitorGo = new GameObject("[NetworkTrafficMonitor]");
            monitorGo.hideFlags = HideFlags.DontSave;
            monitor = monitorGo.AddComponent<NetworkTrafficMonitor>();
            monitor.writePerSecondRows = true;

            var imGo = new GameObject("[DistanceInterestManagement]");
            imGo.hideFlags = HideFlags.DontSave;
            interest = imGo.AddComponent<DistanceInterestManagementDiagnostics>();
        }

        void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        // ------------------------------------------------------------------
        // Optimization application. Every write is idempotent and only happens
        // when the value actually differs from the target.
        // ------------------------------------------------------------------
        void Update()
        {
            if (!settings) return;

            ApplySendRate();
            ApplyHalfFloatPacking();
            EnsureTransportHooks();
        }

        void EnsureTransportHooks()
        {
            if (monitor != null) monitor.HookTransport();
        }

        void ApplySendRate()
        {
            var nm = NetworkManager.singleton;
            if (nm)
            {
                int targetRate = settings.sendRateReduction ? settings.reducedSendRate : settings.baselineSendRate;
                if (nm.sendRate != targetRate)
                {
                    if (originalManagerSendRate < 0) originalManagerSendRate = nm.sendRate;
                    nm.sendRate = targetRate; // NetworkManager.ApplyConfiguration pushes it to NetworkServer.tickRate
                }
            }

            CollectSmoothSyncsIfNeeded();
            float targetSmooth = settings.sendRateReduction ? settings.reducedSmoothSyncRate : settings.baselineSmoothSyncRate;
            foreach (var ss in smoothSyncs)
            {
                if (ss != null && Math.Abs(ss.sendRate - targetSmooth) > 0.001f)
                    ss.sendRate = targetSmooth;
            }

            // Stretch Mirror NetworkBehaviour.syncInterval (e.g. TankLink's 0.04 s)
            // in Send Rate reduction mode; restore the original value otherwise.
            var behaviours = FindObjectsOfType<Mirror.NetworkBehaviour>();
            foreach (var nb in behaviours)
            {
                if (nb == null) continue;
                string key = nb.GetType().FullName + "|" + nb.netId;
                if (!intervalOverrides.TryGetValue(key, out float original))
                {
                    original = nb.syncInterval;
                    intervalOverrides[key] = original;
                }

                float target = original;
                if (settings.sendRateReduction && original > 0)
                    target = original * settings.syncIntervalMultiplier;

                if (Math.Abs(nb.syncInterval - target) > 0.0001f)
                    nb.syncInterval = target;
            }
        }

        void CollectSmoothSyncsIfNeeded()
        {
            if (Time.frameCount - smoothSyncRefreshFrame < 300 && smoothSyncs.Count > 0) return;
            smoothSyncRefreshFrame = Time.frameCount;

            smoothSyncs.Clear();
            smoothSyncs.AddRange(FindObjectsOfType<SmoothSyncMirror>());
        }

        // Half-float packing uses SmoothSyncMirror's built-in compression flags:
        // position/rotation/scale components are written as 2-byte halfs instead
        // of 4-byte floats (StateMirror.Serialize switches accordingly).
        void ApplyHalfFloatPacking()
        {
            CollectSmoothSyncsIfNeeded();
            foreach (var ss in smoothSyncs)
            {
                if (ss == null) continue;
                bool want = settings.halfFloatPacking;
                if (ss.isPositionCompressed != want) ss.isPositionCompressed = want;
                if (ss.isRotationCompressed != want) ss.isRotationCompressed = want;
                if (ss.isScaleCompressed != want) ss.isScaleCompressed = want;
            }
        }

        // ------------------------------------------------------------------
        // Measurement control
        // ------------------------------------------------------------------
        public void StartMeasurement(string modeLabel)
        {
            if (string.IsNullOrEmpty(modeLabel)) modeLabel = settings.modeLabel;
            if (int.TryParse(durationText, out int dur) && dur > 0)
                settings.measurementDurationSec = dur;

            if (monitor.StartMeasurement(modeLabel, settings.notes, settings.measurementDurationSec))
                Debug.Log($"[NetworkDiagnostics] Measurement '{modeLabel}' started for {settings.measurementDurationSec}s.");
        }

        public void StopMeasurement()
        {
            var path = monitor.FinishMeasurement(settings.modeLabel + "_manual");
            if (path != null) lastResultPath = path;
        }

        void OnGUI()
        {
            if (!panelOpen)
            {
                if (GUI.Button(new Rect(10, 10, 120, 30), "Show diag")) panelOpen = true;
                return;
            }

            GUILayout.BeginArea(new Rect(10, 10, 380, Screen.height - 20));
            scroll = GUILayout.BeginScrollView(scroll);

            GUILayout.Label("<b>Lab #8 Network Diagnostics</b>");
            GUILayout.Space(4);

            GUILayout.Label($"Mode: {settings.modeLabel}   [{settings.FlagsSummary}]");
            GUILayout.Space(4);

            if (GUILayout.Button("Preset: Baseline (no optimizations)")) settings.ApplyPreset(NetworkOptimizationSettings.ModePreset.Baseline);
            if (GUILayout.Button("Preset: Half-float only")) settings.ApplyPreset(NetworkOptimizationSettings.ModePreset.HalfFloatOnly);
            if (GUILayout.Button("Preset: Send Rate only")) settings.ApplyPreset(NetworkOptimizationSettings.ModePreset.SendRateOnly);
            if (GUILayout.Button("Preset: Interest Management only")) settings.ApplyPreset(NetworkOptimizationSettings.ModePreset.InterestOnly);
            if (GUILayout.Button("Preset: ALL optimizations")) settings.ApplyPreset(NetworkOptimizationSettings.ModePreset.All);

            GUILayout.Space(8);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Duration (s):", GUILayout.Width(110));
            durationText = GUILayout.TextField(durationText, GUILayout.Width(80));
            GUILayout.EndHorizontal();

            labelInput = GUILayout.TextField(labelInput);
            if (GUILayout.Button("Start measurement"))
            {
                string label = string.IsNullOrEmpty(labelInput) ? settings.modeLabel : labelInput;
                StartMeasurement(label);
            }
            if (GUILayout.Button("Stop measurement (early)")) StopMeasurement();

            GUILayout.Space(8);
            GUILayout.Label($"Sent: { (monitor != null ? monitor.SentBytes : 0) } B / { (monitor != null ? monitor.SentMessages : 0) } msgs");
            GUILayout.Label($"Received: { (monitor != null ? monitor.ReceivedBytes : 0) } B / { (monitor != null ? monitor.ReceivedMessages : 0) } msgs");
            GUILayout.Label($"Synced identities: {CountIdentities()}");
            GUILayout.Label($"Manager sendRate: { (NetworkManager.singleton ? NetworkManager.singleton.sendRate : -1) }");

            if (!string.IsNullOrEmpty(lastResultPath))
            {
                GUILayout.Space(6);
                GUILayout.Label("Last results: " + Path.GetFileName(lastResultPath));
            }

            GUILayout.EndScrollView();
            GUILayout.EndArea();

            if (GUI.Button(new Rect(Screen.width - 90, 10, 80, 30), "Hide")) panelOpen = false;
        }

        int CountIdentities()
        {
            int n = 0;
            foreach (var kvp in NetworkServer.spawned) if (kvp.Value != null) n++;
            return n;
        }
    }
}