using System;
using System.IO;
using UnityEngine;

namespace VRDev.Diagnostics
{
    // Central switchboard for lab #8 optimization modes.
    //
    // Stored as a ScriptableObject asset in Assets/Scripts/Diagnostics/ so that
    // it survives play sessions and can be inspected in the Unity Inspector.
    // No scene, prefab or existing script needs to change: this asset is loaded
    // by the new diagnostic scripts at runtime.
    //
    // Modes:
    //   Baseline        - no optimizations, measurements "before".
    //   HalfFloatOnly   - float->half packing of synced transforms.
    //   SendRateOnly    - reduced NetworkManager.sendRate + increased sync intervals.
    //   InterestOnly    - distance-based interest management.
    //   All             - everything at once.
    //   Custom          - free combination of the three flags.
    public class NetworkOptimizationSettings : ScriptableObject
    {
        public enum ModePreset { Baseline, HalfFloatOnly, SendRateOnly, InterestOnly, All, Custom }

        [Header("Optimization flags")]
        [Tooltip("Enable float->half packing for synced transform data.")]
        public bool halfFloatPacking;
        [Tooltip("Enable Send Rate reduction.")]
        public bool sendRateReduction;
        [Tooltip("Enable distance-based interest management.")]
        public bool interestManagement;

        [Header("Send rate tuning")]
        [Tooltip("NetworkManager.sendRate used in Baseline mode (project default is 60).")]
        public int baselineSendRate = 60;
        [Tooltip("NetworkManager.sendRate used when Send Rate reduction is active.")]
        public int reducedSendRate = 15;
        [Tooltip("SmoothSyncMirror.sendRate used in Baseline mode.")]
        public float baselineSmoothSyncRate = 30f;
        [Tooltip("SmoothSyncMirror.sendRate used when Send Rate reduction is active.")]
        public float reducedSmoothSyncRate = 8f;
        [Tooltip("Multiplier applied to every non-zero NetworkBehaviour.syncInterval in Send Rate reduction mode (2.0 = half the frequency).")]
        public float syncIntervalMultiplier = 4f;

        [Header("Interest management tuning")]
        [Tooltip("Visibility range in world units for distance-based interest management.")]
        public float interestVisibilityRange = 60f;
        [Tooltip("Interest management observer rebuild interval in seconds.")]
        public float interestRebuildInterval = 0.5f;

        [Header("Measurement")]
        [Tooltip("Default measurement duration in seconds.")]
        public int measurementDurationSec = 60;
        [Tooltip("How often (seconds) to append a per-second row to the results CSV.")]
        public float sampleIntervalSec = 1f;
        [Tooltip("Label of the current mode. Written into every CSV row.")]
        public string modeLabel = "baseline";
        [Tooltip("Free-form note appended to CSV summary rows.")]
        public string notes = "";

        static NetworkOptimizationSettings instance;

        public static NetworkOptimizationSettings Load()
        {
            if (instance) return instance;

            const string assetPath = "Assets/Scripts/Diagnostics/NetworkOptimizationSettings.asset";
#if UNITY_EDITOR
            instance = UnityEditor.AssetDatabase.LoadAssetAtPath<NetworkOptimizationSettings>(assetPath);
            if (!instance)
            {
                instance = CreateInstance<NetworkOptimizationSettings>();
                instance.modeLabel = "baseline";
                UnityEditor.AssetDatabase.CreateAsset(instance, assetPath);
                UnityEditor.AssetDatabase.SaveAssets();
                Debug.Log("[NetworkOptimizationSettings] Created default asset: " + assetPath);
            }
#else
            // Runtime platforms: keep in memory only. Results are still written to CSV.
            instance = CreateInstance<NetworkOptimizationSettings>();
            instance.modeLabel = "baseline";
#endif
            return instance;
        }

        // Apply one of the named presets.
        public void ApplyPreset(ModePreset preset)
        {
            switch (preset)
            {
                case ModePreset.Baseline:
                    halfFloatPacking = sendRateReduction = interestManagement = false;
                    modeLabel = "baseline";
                    break;
                case ModePreset.HalfFloatOnly:
                    halfFloatPacking = true; sendRateReduction = interestManagement = false;
                    modeLabel = "half_float";
                    break;
                case ModePreset.SendRateOnly:
                    halfFloatPacking = interestManagement = false; sendRateReduction = true;
                    modeLabel = "send_rate";
                    break;
                case ModePreset.InterestOnly:
                    halfFloatPacking = sendRateReduction = false; interestManagement = true;
                    modeLabel = "interest";
                    break;
                case ModePreset.All:
                    halfFloatPacking = sendRateReduction = interestManagement = true;
                    modeLabel = "all_optimized";
                    break;
            }
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(this);
#endif
            Debug.Log($"[NetworkOptimizationSettings] Preset '{preset}' applied: {FlagsSummary}");
        }

        public string FlagsSummary =>
            $"halfFloat={halfFloatPacking}, sendRateReduction={sendRateReduction}, interest={interestManagement}";
    }
}