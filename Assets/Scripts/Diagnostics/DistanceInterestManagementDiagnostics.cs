using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace VRDev.Diagnostics
{
    // Distance-based Interest Management for lab #8.
    //
    // Mirror already ships a DistanceInterestManagement component, but this one
    // is driven by NetworkOptimizationSettings so that the visibility range and
    // rebuild interval can be switched at runtime together with the other
    // optimization flags, without touching prefabs or scenes.
    //
    // Behavior:
    //   * OnCheckObserver: an observer connection may see an identity only if
    //     the distance to it is below the configured visibility range.
    //   * OnRebuildObservers: periodically rebuilds the observer sets for all
    //     spawned identities (same pattern as Mirror's own implementation).
    //
    // This component registers itself as NetworkServer.aoi / NetworkClient.aoi
    // through InterestManagementBase.OnEnable. When the interestManagement
    // flag in NetworkOptimizationSettings is off, OnCheckObserver returns true
    // for everything, i.e. the project behaves exactly as before.
    [DisallowMultipleComponent]
    public class DistanceInterestManagementDiagnostics : InterestManagement
    {
        public static DistanceInterestManagementDiagnostics Instance { get; private set; }

        double lastRebuildTime;

        void Awake()
        {
            if (Instance && Instance != this) { Destroy(gameObject); return; }
            Instance = this;
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        [ServerCallback]
        public override void ResetState()
        {
            lastRebuildTime = 0;
        }

        public override bool OnCheckObserver(NetworkIdentity identity, NetworkConnectionToClient newObserver)
        {
            var s = NetworkOptimizationSettings.Load();
            if (!s.interestManagement) return true;   // flag off -> no filtering
            if (newObserver == null || newObserver.identity == null) return true;
            if (identity == null) return true;

            float range = s.interestVisibilityRange;
            return Vector3.Distance(identity.transform.position, newObserver.identity.transform.position) <= range;
        }

        public override void OnRebuildObservers(NetworkIdentity identity, HashSet<NetworkConnectionToClient> newObservers)
        {
            var s = NetworkOptimizationSettings.Load();
            if (!s.interestManagement)
            {
                // interest management disabled: every ready connection observes everything
                foreach (NetworkConnectionToClient conn in NetworkServer.connections.Values)
                {
                    if (conn != null && conn.isReady && conn.identity != null)
                        newObservers.Add(conn);
                }
                return;
            }

            float range = s.interestVisibilityRange;
            Vector3 position = identity.transform.position;

            foreach (NetworkConnectionToClient conn in NetworkServer.connections.Values)
            {
                if (conn != null && conn.isReady && conn.identity != null)
                {
                    if (Vector3.Distance(conn.identity.transform.position, position) <= range)
                        newObservers.Add(conn);
                }
            }
        }

        // Periodic full rebuild, same approach as Mirror's DistanceInterestManagement.
        void LateUpdate()
        {
            if (!NetworkServer.active) return;
            var s = NetworkOptimizationSettings.Load();
            if (!s.interestManagement) return;

            if (NetworkTime.localTime >= lastRebuildTime + s.interestRebuildInterval)
            {
                RebuildAll();
                lastRebuildTime = NetworkTime.localTime;
            }
        }
    }
}