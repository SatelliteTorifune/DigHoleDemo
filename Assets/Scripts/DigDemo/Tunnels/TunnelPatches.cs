using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Flight.GameView.Cameras;
using Assets.Scripts.Flight.Sim;
using Assets.Scripts.Terrain;
using HarmonyLib;
using ModApi.Planet;
using UnityEngine;

namespace DigDemo
{
    // A refresh uses ReturnToPool(false) + Initialize and bypasses CreateQuadCompleted.
    [HarmonyPatch(typeof(QuadScript), nameof(QuadScript.Initialize))]
    internal static class TunnelVisualPatch
    {
        private static void Postfix(QuadScript __instance) => TunnelPortals.ApplyVisual(__instance);
    }

    [HarmonyPatch(typeof(QuadScript), nameof(QuadScript.ReturnToPool))]
    internal static class TunnelVisualReleasePatch
    {
        private static void Prefix(QuadScript __instance) => TunnelPortals.ReleaseVisual(__instance);
    }

    [HarmonyPatch(typeof(PhysicsQuadManager), "CompleteJobBakePhysics")]
    internal static class TunnelColliderPatch
    {
        private static void Postfix(PhysicsQuadManager __instance, object __0) => TunnelPortals.ApplyPhysics(__instance, __0);
    }

    [HarmonyPatch(typeof(PhysicsQuadManager), "UnloadQuad")]
    internal static class TunnelColliderReleasePatch
    {
        private static void Prefix(object __0) => TunnelPortals.ReleasePhysics(__0);
    }

    // Both the craft and camera ask for vertex data using a full planet position.
    // Leave normal direction-only generation, water checks and impact logic intact.
    [HarmonyPatch(typeof(PlanetNode), nameof(PlanetNode.GetTerrainVertexData))]
    internal static class TunnelAltitudePatch
    {
        private static void Postfix(PlanetNode __instance, Vector3d __1, bool __3, PlanetVertexData __result)
        {
            if (!__3 || __result == null || !TunnelRuntime.Ready || !ModApi.Common.Game.InFlightScene || __instance.PlanetData == null) return;
            var state = DigState.GetSnapshot(__instance.PlanetData.Name);
            if (state == null || state.Tunnels.Length == 0) return;
            var position = __instance.PlanetVectorToSurfaceVector(__1);
            __result.Height = state.GroundAt(position, __result.Height);
        }
    }

    // Juno's downward near-plane probes start 10 m above the camera. In a
    // shallow bore they can hit the ground above the roof. Veto only a proposed
    // correction that would actually cross solid terrain from inside the cut.
    [HarmonyPatch]
    internal static class TunnelCameraRoofPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            var controller = typeof(CameraController);
            var parameters = new[] { typeof(Vector3), typeof(double) };
            foreach (var type in AccessTools.GetTypesFromAssembly(controller.Assembly))
            {
                if (!controller.IsAssignableFrom(type)) continue;
                var method = AccessTools.DeclaredMethod(type, "OnCameraBelowTerrain", parameters);
                if (method != null && !method.IsAbstract) yield return method;
            }
        }

        private static bool Prefix(CameraController __instance, Vector3 __0)
        {
            if (!TunnelRuntime.HasActive) return true;
            Vector3 start = __instance.CameraTransform.position;
            return TunnelPortals.CameraClearance(start, __0) + .001f >= Vector3.Distance(start,__0);
        }
    }

    [HarmonyPatch(typeof(CameraController), nameof(CameraController.PostUpdate))]
    internal static class TunnelCameraPatch
    {
        private static void Prefix(CameraController __instance, bool __0)
        {
            if (!__0 && TunnelRuntime.HasActive) TunnelPortals.LimitCamera(__instance.Target?.CameraTarget, __instance.CameraTransform);
        }
    }
}
