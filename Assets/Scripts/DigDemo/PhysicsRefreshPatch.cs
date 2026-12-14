using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Assets.Scripts.Terrain;
using HarmonyLib;
using UnityEngine;

namespace DigDemo
{
    /// <summary>
    /// Rebuilds physics colliders that the visual quad refresh does not touch.
    ///
    /// Physics quads are baked exactly once when they are created (PhysicsQuadManager), and while the
    /// craft stays next to the dig site they remain "required", so their colliders keep the pre-dig
    /// surface. This postfix unloads the fully loaded physics quads near a freshly carved hole; the next
    /// UpdateQuads pass re-creates them from the current terrain generator state (1-2 frames of lag).
    /// </summary>
    [HarmonyPatch(typeof(PhysicsQuadManager), "UpdateQuads")]
    internal static class PhysicsQuadManagerUpdateQuadsPatch
    {
        private static void Postfix(PhysicsQuadManager __instance)
        {
            try
            {
                DigPhysics.Refresh(__instance);
            }
            catch (Exception ex)
            {
                Debug.LogError("[DigDemo] physics refresh failed: " + ex);
            }
        }
    }

    internal static class DigPhysics
    {
        private const double PhysicsSlackMeters = 800.0;

        private static readonly FieldInfo QuadSphereField =
            AccessTools.Field(typeof(PhysicsQuadManager), "_quadSphere");

        private static readonly FieldInfo QuadsLoadedField =
            AccessTools.Field(typeof(PhysicsQuadManager), "_quadsLoaded");

        private static readonly MethodInfo UnloadQuadMethod =
            AccessTools.Method(typeof(PhysicsQuadManager), "UnloadQuad");

        private sealed class AppliedTerrain
        {
            public DigSnapshot Snapshot;
        }

        private static readonly ConditionalWeakTable<PhysicsQuadManager, AppliedTerrain> Applied =
            new ConditionalWeakTable<PhysicsQuadManager, AppliedTerrain>();

        public static void Refresh(PhysicsQuadManager manager)
        {
            if (manager == null || QuadSphereField == null || QuadsLoadedField == null || UnloadQuadMethod == null)
            {
                return;
            }

            QuadSphereScript sphere = QuadSphereField.GetValue(manager) as QuadSphereScript;
            if (sphere == null || sphere.PlanetData == null)
            {
                return;
            }

            string planetName = sphere.PlanetData.Name;
            DigSnapshot snapshot = DigState.GetSnapshot(planetName);
            if (snapshot == null) return;
            AppliedTerrain applied = Applied.GetOrCreateValue(manager);
            DigSnapshot previous = applied.Snapshot;
            // Tunnel edits replace their own colliders, leaving the height field alone.
            if (ReferenceEquals(previous?.Operations, snapshot.Operations)) return;
            if (snapshot.Operations.Length == 0 && (previous == null || previous.Operations.Length == 0))
            {
                applied.Snapshot = snapshot;
                return;
            }

            IEnumerable loadedQuads = QuadsLoadedField.GetValue(manager) as IEnumerable;
            if (loadedQuads == null)
            {
                return;
            }

            double slackUnit = PhysicsSlackMeters / Math.Max(sphere.PlanetData.Radius, 1.0);
            List<object> staleQuads = new List<object>();
            foreach (object quad in loadedQuads)
            {
                if (quad == null)
                {
                    continue;
                }

                FieldInfo centerField = quad.GetType().GetField("Center", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (centerField == null)
                {
                    continue;
                }

                Vector3d center = (Vector3d)centerField.GetValue(quad);
                if (snapshot.Intersects(center.normalized, slackUnit) ||
                    (previous != null && previous.Intersects(center.normalized, slackUnit)))
                {
                    staleQuads.Add(quad);
                }
            }

            for (int i = 0; i < staleQuads.Count; i++)
            {
                UnloadQuadMethod.Invoke(manager, new[] { staleQuads[i] });
            }

            applied.Snapshot = snapshot;
            if (staleQuads.Count > 0)
            {
                Debug.Log(string.Format(
                    "[DigDemo] PHYSICS unloaded {0} stale quad(s) on {1} (dig version {2})",
                    staleQuads.Count, planetName, snapshot.Version));
            }
        }
    }
}
