using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Mirror;
using UnityEngine;

namespace VRDev.Diagnostics
{
    // Collects REAL network traffic statistics for the current run and writes them to CSV.
    //
    // Measurement points:
    //   * Transport level: hooks Transport.OnClientDataSent / OnClientDataReceived /
    //     OnServerDataSent / OnServerDataReceived -> bytes and message counts that
    //     actually cross the network layer. Works with any Mirror transport
    //     (here: FizzySteamworks over Steam networking).
    //   * Identity level: counts spawned NetworkIdentities (synced object count).
    //
    // This component is fully additive: no existing project file is modified for it
    // to work. It is created at runtime by NetworkDiagnosticsRunner.
    public class NetworkTrafficMonitor : MonoBehaviour
    {
        public static NetworkTrafficMonitor Instance { get; private set; }

        [Header("Results")]
        [Tooltip("Folder for CSV results, relative to the project folder.")]
        public string resultsFolder = "Assets/Scripts/Diagnostics/Results";
        [Tooltip("Write one row per second while measuring.")]
        public bool writePerSecondRows = true;
        [Tooltip("Allow overwriting an existing result file with the same name.")]
        public bool allowOverwrite = false;

        // ----- accumulated counters -----
        long sentBytes;
        long receivedBytes;
        long sentMessages;
        long receivedMessages;
        float measurementStartRealTime;

        // peak per-second values
        long peakSentBytesPerSec;
        long peakReceivedBytesPerSec;
        long peakSentMessagesPerSec;
        long peakReceivedMessagesPerSec;

        // current 1-second sampling window
        long windowSentBytes, windowReceivedBytes, windowSentMessages, windowReceivedMessages;
        float nextSampleRealTime;

        bool hooked;
        bool measuring;
        Coroutine runCo;
        string currentModeLabel = "baseline";
        string currentNotes = "";

        public bool IsMeasuring => measuring;
        public long SentBytes => sentBytes;
        public long ReceivedBytes => receivedBytes;
        public long SentMessages => sentMessages;
        public long ReceivedMessages => receivedMessages;

        // Raised when a measurement finishes, with the results file path.
        public event Action<string> OnMeasurementCompleted;

        void Awake()
        {
            if (Instance && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        void OnDestroy()
        {
            UnhookTransport();
            if (Instance == this) Instance = null;
        }

        // Hook the active transport. Safe to call repeatedly until it succeeds.
        public bool HookTransport()
        {
            if (hooked) return true;
            var t = Transport.active;
            if (!t) return false;

            t.OnClientDataSent += CountClientSent;
            t.OnClientDataReceived += CountClientReceived;
            t.OnServerDataSent += CountServerSent;
            t.OnServerDataReceived += CountServerReceived;
            hooked = true;
            Debug.Log("[NetworkTrafficMonitor] Transport hooks installed.");
            return true;
        }

        void UnhookTransport()
        {
            var t = Transport.active;
            if (!t) return;
            t.OnClientDataSent -= CountClientSent;
            t.OnClientDataReceived -= CountClientReceived;
            t.OnServerDataSent -= CountServerSent;
            t.OnServerDataReceived -= CountServerReceived;
            hooked = false;
        }

        // ----- transport callbacks -----
        void CountClientSent(ArraySegment<byte> seg, int channelId)
        {
            sentBytes += seg.Count;
            sentMessages += 1;
            windowSentBytes += seg.Count;
            windowSentMessages += 1;
        }

        void CountClientReceived(ArraySegment<byte> seg, int channelId)
        {
            receivedBytes += seg.Count;
            receivedMessages += 1;
            windowReceivedBytes += seg.Count;
            windowReceivedMessages += 1;
        }

        void CountServerSent(int connectionId, ArraySegment<byte> seg, int channelId)
        {
            sentBytes += seg.Count;
            sentMessages += 1;
            windowSentBytes += seg.Count;
            windowSentMessages += 1;
        }

        void CountServerReceived(int connectionId, ArraySegment<byte> seg, int channelId)
        {
            receivedBytes += seg.Count;
            receivedMessages += 1;
            windowReceivedBytes += seg.Count;
            windowReceivedMessages += 1;
        }

        // ----- measurement lifecycle -----

        // Starts a timed measurement. Returns false if one is already running.
        public bool StartMeasurement(string modeLabel, string extraNote = "", int durationSec = 0)
        {
            if (measuring)
            {
                Debug.LogWarning("[NetworkTrafficMonitor] Measurement already running.");
                return false;
            }

            var settings = NetworkOptimizationSettings.Load();
            int duration = durationSec > 0 ? durationSec : settings.measurementDurationSec;

            // reset counters
            sentBytes = receivedBytes = 0;
            sentMessages = receivedMessages = 0;
            peakSentBytesPerSec = peakReceivedBytesPerSec = 0;
            peakSentMessagesPerSec = peakReceivedMessagesPerSec = 0;
            windowSentBytes = windowReceivedBytes = 0;
            windowSentMessages = windowReceivedMessages = 0;

            currentModeLabel = modeLabel;
            currentNotes = extraNote;

            measurementStartRealTime = Time.realtimeSinceStartup;
            nextSampleRealTime = measurementStartRealTime + settings.sampleIntervalSec;

            measuring = true;
            runCo = StartCoroutine(MeasurementCoroutine(duration));
            Debug.Log($"[NetworkTrafficMonitor] Measurement started: mode='{modeLabel}', duration={duration}s. Flags: {settings.FlagsSummary}");
            return true;
        }

        IEnumerator MeasurementCoroutine(int duration)
        {
            // wait until transport hooks exist (transport becomes active after NetworkManager starts)
            while (measuring && !hooked) yield return null;

            while (measuring && Time.realtimeSinceStartup - measurementStartRealTime < duration)
            {
                if (writePerSecondRows && Time.realtimeSinceStartup >= nextSampleRealTime)
                {
                    WritePerSecondRow();
                    nextSampleRealTime += NetworkOptimizationSettings.Load().sampleIntervalSec;
                }
                yield return null;
            }

            if (measuring)
                FinishMeasurement("timeout");
        }

        void WritePerSecondRow()
        {
            float elapsed = Time.realtimeSinceStartup - measurementStartRealTime;
            if (elapsed <= 0) return;

            // update peaks from the finished 1-second window
            peakSentBytesPerSec = Math.Max(peakSentBytesPerSec, windowSentBytes);
            peakReceivedBytesPerSec = Math.Max(peakReceivedBytesPerSec, windowReceivedBytes);
            peakSentMessagesPerSec = Math.Max(peakSentMessagesPerSec, windowSentMessages);
            peakReceivedMessagesPerSec = Math.Max(peakReceivedMessagesPerSec, windowReceivedMessages);

            int syncedCount = CountSyncedIdentities();

            AppendLine(string.Join(",", new[]
            {
                Csv(currentModeLabel),
                Csv("per_second"),
                Csv(elapsed.ToString("F2", CultureInfo.InvariantCulture)),
                Csv(sentBytes), Csv(receivedBytes),
                Csv(sentMessages), Csv(receivedMessages),
                Csv(windowSentBytes), Csv(windowReceivedBytes),
                Csv(windowSentMessages), Csv(windowReceivedMessages),
                Csv(syncedCount),
                Csv((sentBytes / elapsed).ToString("F1", CultureInfo.InvariantCulture)),
                Csv((receivedBytes / elapsed).ToString("F1", CultureInfo.InvariantCulture)),
            }));

            windowSentBytes = windowReceivedBytes = 0;
            windowSentMessages = windowReceivedMessages = 0;
        }

        // Count spawned network identities. Player prefab objects and spawned
        // TankLink/Shell objects appear here. sceneId != 0 means it is networked.
        int CountSyncedIdentities()
        {
            int n = 0;
            foreach (var kvp in NetworkServer.spawned)
            {
                if (kvp.Value != null) n++;
            }
            return n;
        }

        // Ends the measurement and writes a summary block into the results file.
        // Returns the results file path, or null if nothing was measured.
        public string FinishMeasurement(string modeLabel)
        {
            if (!measuring)
            {
                Debug.LogWarning("[NetworkTrafficMonitor] No measurement to finish.");
                return null;
            }
            StopCoroutine(runCo);
            measuring = false;

            float elapsed = Math.Max(0.001f, Time.realtimeSinceStartup - measurementStartRealTime);
            int synced = CountSyncedIdentities();
            var settings = NetworkOptimizationSettings.Load();

            string path = EnsureResultsFile();
            AppendLine(string.Join(",", new[]
            {
                Csv(modeLabel),
                Csv("summary"),
                Csv(elapsed.ToString("F2", CultureInfo.InvariantCulture)),
                Csv(sentBytes), Csv(receivedBytes),
                Csv(sentMessages), Csv(receivedMessages),
                Csv((sentBytes / elapsed).ToString("F1", CultureInfo.InvariantCulture)),
                Csv((receivedBytes / elapsed).ToString("F1", CultureInfo.InvariantCulture)),
                Csv(peakSentBytesPerSec), Csv(peakReceivedBytesPerSec),
                Csv(peakSentMessagesPerSec), Csv(peakReceivedMessagesPerSec),
                Csv(synced),
                Csv($"{settings.baselineSendRate}->{(settings.sendRateReduction ? settings.reducedSendRate : settings.baselineSendRate)}"),
                Csv(settings.interestManagement ? settings.interestVisibilityRange.ToString("F0", CultureInfo.InvariantCulture) : "off"),
                Csv(settings.halfFloatPacking ? "on" : "off"),
                Csv(currentNotes),
                Csv(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
                Csv(NetworkManager.singleton ? NetworkManager.singleton.networkAddress : "-"),
                Csv(Application.platform.ToString()),
                Csv($"client={NetworkClient.active},server={NetworkServer.active}"),
            }));

            Debug.Log($"[NetworkTrafficMonitor] Measurement '{modeLabel}' finished. Results: {path}\n" +
                      $"  sent: {sentBytes} bytes in {sentMessages} messages over {elapsed:F1}s\n" +
                      $"  received: {receivedBytes} bytes in {receivedMessages} messages\n" +
                      $"  avg sent: {sentBytes / elapsed:F1} B/s, avg received: {receivedBytes / elapsed:F1} B/s\n" +
                      $"  synced identities: {synced}");

            OnMeasurementCompleted?.Invoke(path);
            return path;
        }

        string EnsureResultsFile()
        {
            string dir = Path.Combine(Directory.GetCurrentDirectory(), resultsFolder);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string path = Path.Combine(dir, $"traffic_{stamp}.csv");

            // never overwrite previous results unless explicitly allowed
            if (!allowOverwrite)
            {
                int i = 1;
                string original = path;
                while (File.Exists(path))
                {
                    path = Path.Combine(dir, $"traffic_{stamp}_{i}.csv");
                    i++;
                }
            }

            if (!File.Exists(path))
            {
                File.WriteAllText(path,
                    "mode,kind,elapsed_s,sent_bytes,received_bytes,sent_msgs,received_msgs," +
                    "window_sent_bytes,window_received_bytes,window_sent_msgs,window_received_msgs," +
                    "synced_identities,avg_sent_bps,avg_received_bps,peak_sent_bps,peak_received_bps," +
                    "peak_sent_msgs,peak_received_msgs,send_rate,interest_range,half_float,notes,timestamp,host,network,client_server" + Environment.NewLine);
            }
            return path;
        }

        void AppendLine(string line)
        {
            string path = EnsureResultsFile();
            File.AppendAllText(path, line + Environment.NewLine);
        }

        static string Csv(string s) => (s ?? "").Replace(",", ";");
        static string Csv(long v) => v.ToString(CultureInfo.InvariantCulture);
    }
}