using System;
using System.Linq;
using ModApi.Common;
using ModApi.Planet;
using UnityEngine;
using Locale = ModApi.Locale;

namespace DigDemo
{
    /// <summary>AppliedUnsaved also changes the terrain. Do not repeat the stroke to retry a save.</summary>
    public enum BoreResult
    {
        Unavailable, InvalidInput, Heading, Approach, Ground, Air, Water, Overlap, Limit, Applied, AppliedUnsaved
    }

    public static partial class DigDemoController
    {
        // These controls establish a new bore. Subsequent strokes keep its axis
        // and profile unchanged, so earlier cuts and their seams never move.
        public static double BoreRadius = 8;
        public static double BoreStroke = 12;
        // Signed trim in degrees for the craft demo only. Zero follows the control axis.
        public static double BorePitch = 0;

        internal static bool UiHasBore() => DigState.GetSnapshot(UiPlanetName())?.Tunnels.Length > 0;

        public static string UiBoreProgress()
        {
            var tunnels = DigState.GetSnapshot(UiPlanetName())?.Tunnels;
            if (tunnels == null || tunnels.Length == 0) return "-";
            var t = tunnels[tunnels.Length - 1];
            return $"{t.Length:0.#} m   Ø {2 * t.Radius:0.#} m   {t.Pitch:0.#}°";
        }

        private static void TunnelStatus(string key, string fallback, params object[] values)
        {
            string text = Locale.GetStringOrFallback("DigDemo.Tunnel." + key, fallback);
            LastStatus = values.Length > 0 ? string.Format(text, values) : text;
            Debug.Log("[DigDemo] " + LastStatus);
        }

        private static Vector3d CraftForward(DigContext ctx)
        {
            // Juno's flight controls can have a different orientation from the root part.
            Transform control = ctx.Craft.CraftScript?.CenterOfMass;
            Vector3d forward = control != null && ctx.Craft.ReferenceFrame != null
                ? ctx.Craft.ReferenceFrame.FrameToPlanetVector(control.forward)
                : ctx.Craft.Heading * Vector3d.forward;
            return ctx.PlanetNode.PlanetVectorToSurfaceVector(forward);
        }

        public static string UiBoreAim()
        {
            if (!TryGetQuietContext(out var ctx) ||
                !BoreAim.TryResolve(ctx.SurfaceDirection, CraftForward(ctx), BorePitch, out var aim)) return "—";
            return $"{aim.NosePitch:+0.0;-0.0;0.0}° / {aim.Pitch:+0.0;-0.0;0.0}°";
        }

        public static void CreateTunnel()
        {
            if (!TryGetDigContext(out DigContext ctx)) return;
            Vector3d craft = ctx.PlanetNode.PlanetVectorToSurfaceVector(ctx.PlanetPosition);
            double ground = ctx.Planet.PlanetData.Radius + ProbeTerrainHeight(ctx, ctx.SurfaceDirection);
            var result = CutStroke(ctx, craft, CraftForward(ctx), BoreRadius, BoreStroke, BorePitch, ground, out var bore);
            if (result == BoreResult.Applied)
                TunnelStatus("Advanced", "Cut {0:0.#} m. Total {1:0.#} m.", bore.Stroke, bore.Length);
            else ReportBoreError(result);
        }

        /// <summary>
        /// Advance one stroke on the active planet, on Unity's main thread. Pass
        /// the cutter center in meters and the forward vector in the rotating
        /// surface frame. To continue, pass the previous bore's Face and Axis.
        /// The craft, UI trim and automatic surface placement are not used.
        /// </summary>
        public static BoreResult AdvanceBore(Vector3d surfaceCenter, Vector3d surfaceForward,
            double radius, double stroke, out DigTunnel bore)
        {
            bore = null;
            if (!TunnelRuntime.Ready || !TryGetPlanetContext(out var ctx)) return BoreResult.Unavailable;
            return CutStroke(ctx, surfaceCenter, surfaceForward, radius, stroke, 0, null, out bore);
        }

        private static BoreResult CutStroke(DigContext ctx, Vector3d position, Vector3d forward,
            double radius, double stroke, double trim, double? ground, out DigTunnel bore)
        {
            bore = null;
            if (!TunnelRuntime.Ready || !(ctx.QuadSphere is Assets.Scripts.Terrain.QuadSphereScript))
                return BoreResult.Unavailable;
            IPlanetData planet = ctx.Planet.PlanetData;
            var previous = DigState.GetSnapshot(planet.Name)?.Tunnels ?? Array.Empty<DigTunnel>();
            if (!(position.magnitude > planet.Radius * .5 && position.magnitude < planet.Radius * 2))
                return BoreResult.InvalidInput;
            var plan = PlanStroke(previous, position, forward, radius, stroke, trim, ground,
                out var prior, out var next);
            if (plan != BoreResult.Applied) return plan;

            var addedCenter = next.Face - next.Axis * (.5 * next.Stroke);
            foreach (var other in previous)
            {
                if (other == prior) continue;
                double along = Math.Max(0, Math.Min(other.Length, Vector3d.Dot(addedCenter-other.Origin,other.Axis)));
                double reach = next.Stroke * .5 + next.Radius + other.Radius + .5;
                if ((addedCenter - other.Origin - other.Axis * along).sqrMagnitude < reach * reach)
                    return BoreResult.Overlap;
            }
            if (planet.HasWater && addedCenter.magnitude - next.Radius*1.05 - .5*next.Stroke*Math.Abs(next.Sin)
                <= planet.Radius + planet.SeaLevel + 1) return BoreResult.Water;
            if (!ReachesRock(ctx, next)) return BoreResult.Air;

            var edits = previous.ToList();
            if (prior != null) edits.Remove(prior);
            edits.Add(next);
            var result = PublishTunnels(planet, edits.ToArray(), previous);
            if (result == BoreResult.Applied || result == BoreResult.AppliedUnsaved) bore = next;
            return result;
        }

        // No game objects here. Tests can exercise exactly the same positioning
        // and orientation math as the craft demo and explicit API calls.
        internal static BoreResult PlanStroke(DigTunnel[] previous, Vector3d position, Vector3d forward,
            double radius, double stroke, double trim, double? ground, out DigTunnel prior, out DigTunnel next)
        {
            prior = next = null;
            if (!DigTunnel.ValidSize(radius, stroke)) return BoreResult.InvalidInput;
            Vector3d up = position.normalized;
            if (!BoreAim.TryResolve(up, forward, trim, out var aim)) return BoreResult.Heading;
            foreach (var existing in previous)
            {
                Vector3d p = existing.Local(position);
                double a = existing.Axial(p), crown = existing.Crown(p);
                if (a < -existing.Radius || a > existing.Length + 1 ||
                    p.x*p.x + crown*crown > (existing.Radius+1.5)*(existing.Radius+1.5)) continue;
                // API callers specify a physical cutter. Never silently snap a different
                // request to a nearby bore. Only the demo lets a craft stand back.
                if (!ground.HasValue && ((existing.Face-position).sqrMagnitude > 1e-6 ||
                    Math.Abs(radius-existing.Radius) > 1e-6 || Math.Abs(stroke-existing.Stroke) > 1e-6))
                    return BoreResult.Overlap;
                double minAlignment = ground.HasValue ? .5 - 1e-9 : 1 - 1e-8;
                if (Vector3d.Dot(existing.Axis, aim.Direction) < minAlignment ||
                    existing.Length - a > 2*existing.Stroke + existing.Radius) return BoreResult.Approach;
                if (existing.Length + existing.Stroke > DigTunnel.MaxLength) return BoreResult.Limit;
                prior = existing;
                next = existing.WithStrokes(existing.Strokes + 1);
                return BoreResult.Applied;
            }

            if (ground.HasValue)
            {
                if (Math.Abs(position.magnitude - ground.Value) > 2 * radius + 5) return BoreResult.Ground;
                // Put the bottom of the first cutter ring on the surface beneath
                // the craft, including on steep descents with a short stroke.
                double angle = aim.Pitch * Math.PI / 180;
                position = up * ground.Value + (up * Math.Cos(angle) - aim.Heading * Math.Sin(angle)) * radius;
            }
            else if (Math.Abs(aim.NosePitch) > DigTunnel.MaxPitch + 1e-8)
                return BoreResult.Heading;
            next = new DigTunnel(position, up, aim.Heading, radius, stroke, aim.Pitch);
            return BoreResult.Applied;
        }

        private static void ReportBoreError(BoreResult result)
        {
            switch (result)
            {
                case BoreResult.Heading: TunnelStatus("Heading", "Point the craft away from vertical."); break;
                case BoreResult.Approach: TunnelStatus("Approach", "Move closer and align with the bore in 3D."); break;
                case BoreResult.Ground: TunnelStatus("Ground", "Move the craft near the ground to start boring."); break;
                case BoreResult.Air: TunnelStatus("Air", "No rock in reach. Aim into a hillside or lower the pitch."); break;
                case BoreResult.Water: TunnelStatus("Water", "The cutter would enter the ocean."); break;
                case BoreResult.Overlap: TunnelStatus("Overlap", "This stroke would overlap another bore."); break;
                case BoreResult.Limit: TunnelStatus("Limit", "Maximum length reached for this bore."); break;
                case BoreResult.AppliedUnsaved: TunnelStatus("Unsaved", "Dig change is in memory only. Check the save log."); break;
                default: TunnelStatus("Unavailable", "Boring unavailable. Check the mod log."); break;
            }
        }

        private static bool ReachesRock(DigContext ctx, DigTunnel bore)
        {
            // Test the new stroke only. The mesh intersection determines the actual opening.
            int first = bore.Profile.Count - (int)Math.Ceiling(bore.Stroke / 3.0);
            for (int i = first; i <= bore.Profile.Count; i++)
            {
                for (int j = 0; j < BoreProfile.Sides; j += 3)
                {
                    // Ignore small rock chips when deciding whether a level
                    // cutter has found a slope or would simply skim flat ground.
                    Vector3d center = bore.Profile.Axis * (i * bore.Profile.Spacing);
                    Vector3d rim = (bore.Profile.Rim(i,j) - center).normalized * bore.Radius;
                    Vector3d point = bore.Surface(center + rim);
                    double height = point.magnitude - ctx.Planet.PlanetData.Radius;
                    if (height < ProbeTerrainHeight(ctx, point.normalized) - .02) return true;
                }
            }
            return false;
        }

        public static void UndoTunnel()
        {
            if (!TryGetDigContext(out DigContext ctx)) return;
            IPlanetData planet = ctx.Planet.PlanetData;
            DigTunnel[] tunnels = DigState.GetSnapshot(planet.Name)?.Tunnels;
            if (tunnels == null || tunnels.Length == 0)
            {
                TunnelStatus("Empty", "No bore on this planet.");
                return;
            }
            DigTunnel last = tunnels[tunnels.Length - 1];
            foreach (var craft in Game.Instance.FlightScene.FlightState.CraftNodes)
            {
                if (craft == null || craft.Parent != ctx.PlanetNode) continue;
                Vector3d point = ctx.PlanetNode.PlanetVectorToSurfaceVector(craft.Position);
                Vector3d p = last.Local(point);
                if (last.Axial(p) < last.Length - last.Stroke - .5 || !last.InPassage(p)) continue;
                if (point.magnitude + .05 >= planet.Radius + ProbeTerrainHeight(ctx,point.normalized)) continue;
                TunnelStatus("Occupied", "Move craft clear of the last cut before backfilling.");
                return;
            }
            var next = tunnels.Take(tunnels.Length - 1).ToList();
            if (last.Strokes > 1) next.Add(last.WithStrokes(last.Strokes - 1));
            var result = PublishTunnels(planet, next.ToArray(), tunnels);
            if (result == BoreResult.Applied) TunnelStatus("Removed", "Last stroke backfilled.");
            else ReportBoreError(result);
        }

        private static BoreResult PublishTunnels(IPlanetData planet, DigTunnel[] next, DigTunnel[] previous)
        {
            DigState.SetTunnels(planet.Name, planet.Radius, next);
            try
            {
                TunnelRuntime.Synchronize();
            }
            catch (Exception ex)
            {
                Debug.LogError("[DigDemo] Bore update failed: " + ex);
                DigState.SetTunnels(planet.Name, planet.Radius, previous);
                TunnelRuntime.Synchronize();
                return BoreResult.Unavailable;
            }
            if (!DigPersistence.TrySave()) return BoreResult.AppliedUnsaved;
            Debug.Log($"[DigDemo] BORES planet={planet.Name} count={next.Length} visualQuads={TunnelPortals.VisualCount} physicsQuads={TunnelPortals.PhysicsCount}");
            return BoreResult.Applied;
        }
    }
}
