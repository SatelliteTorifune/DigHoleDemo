using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Terrain;
using Assets.Scripts.Terrain.Pooling;
using HarmonyLib;
using ModApi.Planet;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DigDemo
{
    // Keep the engine's native meshes and pools intact. Only the renderer or
    // collider gets a private, clipped copy, which expires with its source quad.
    internal static class TunnelPortals
    {
        private sealed class Replacement
        {
            public Mesh Source;
            public Mesh Cut;
            public QuadAxisAlignedBoundingBox OriginalBounds;
            public MeshCollider Body;
        }

        private static readonly Dictionary<QuadScript, Replacement> Visual = new Dictionary<QuadScript, Replacement>();
        private static readonly Dictionary<object, Replacement> PhysicsMeshes = new Dictionary<object, Replacement>();
        private static readonly FieldInfo Filter = AccessTools.Field(typeof(QuadRendererScript), "_terrainMesh");
        private static readonly FieldInfo Loaded = AccessTools.Field(typeof(PhysicsQuadManager), "_quadsLoaded");
        private static readonly Type PhysicsData = AccessTools.Inner(typeof(PhysicsQuadManager), "PhysicsQuadData");
        private static readonly FieldInfo Collider = AccessTools.Field(PhysicsData, "Collider");
        private static readonly FieldInfo Center = AccessTools.Field(PhysicsData, "MeshCenter");
        private static readonly List<DigTunnel> Active = new List<DigTunnel>();
        private static QuadSphereScript _sphere;
        public static bool Ready => Loaded != null && Center != null && Collider != null && Filter != null;
        public static int VisualCount => Visual.Count;
        public static int PhysicsCount => PhysicsMeshes.Count;

        public static void Rebuild(IQuadSphere sphere, IList<DigTunnel> tunnels)
        {
            if (sphere != null && ReferenceEquals(_sphere, sphere) && RefreshStroke(tunnels)) return;
            foreach (var pair in Visual) RestoreVisual(pair.Key, pair.Value);
            Visual.Clear();
            foreach (var pair in PhysicsMeshes) RestorePhysics(pair.Key, pair.Value);
            PhysicsMeshes.Clear();
            Active.Clear();
            _sphere = sphere as QuadSphereScript;
            if (_sphere == null || !Ready || tunnels == null) return;
            Active.AddRange(tunnels);
            if (Active.Count == 0) return;
            _sphere.ExecuteOnAllQuads(ApplyVisual);
            var manager = _sphere.PhysicsManager as PhysicsQuadManager;
            if (manager != null && Loaded.GetValue(manager) is IEnumerable loaded)
                foreach (object quad in loaded) ApplyPhysics(manager, quad);
        }

        // During normal advance/backfill, only columns touching the last stroke
        // can change. Preserve other mesh instances, including their cooked physics.
        private static bool RefreshStroke(IList<DigTunnel> tunnels)
        {
            int last = Active.Count - 1;
            if (last < 0 || tunnels == null || Active.Count != tunnels.Count) return false;
            for (int i = 0; i < last; i++)
                if (Active[i] != tunnels[i]) return false;
            DigTunnel a = Active[last], b = tunnels[last];
            if ((a.Origin-b.Origin).sqrMagnitude > 1e-12 || (a.Forward-b.Forward).sqrMagnitude > 1e-18 ||
                a.Stroke != b.Stroke || a.Pitch != b.Pitch || a.Radius != b.Radius ||
                Math.Abs(a.Strokes-b.Strokes) != 1) return false;
            DigTunnel longer = a.Strokes > b.Strokes ? a : b;
            double start = longer.Length - longer.Stroke;
            Active[last] = b;
            _sphere.ExecuteOnAllQuads(quad =>
            {
                Mesh mesh = Visual.TryGetValue(quad, out var pair) ? pair.Source : quad.RenderingData.TerrainMesh;
                if (mesh == null) return;
                Bounds bounds = mesh.bounds;
                if (!longer.OverlapsColumn(quad.PlanetPosition + (Vector3d)bounds.center, bounds.extents.magnitude, start)) return;
                ReleaseVisual(quad);
                ApplyVisual(quad);
            });
            var manager = _sphere.PhysicsManager as PhysicsQuadManager;
            if (manager != null && Loaded.GetValue(manager) is IEnumerable loaded)
            {
                foreach (object data in loaded)
                {
                    if (!longer.OverlapsColumn((Vector3d)Center.GetValue(data), PhysicsRadius, start)) continue;
                    ReleasePhysics(data);
                    ApplyPhysics(manager,data);
                }
            }
            return true;
        }

        private static double PhysicsRadius => 3 * _sphere.EstimatedMinimumQuadSize + 150;

        private static void SetVisual(QuadScript quad, Mesh mesh)
        {
            quad.RenderingData.TerrainMesh = mesh;
            if (quad.QuadRenderer != null && Filter.GetValue(quad.QuadRenderer) is MeshFilter filter)
                filter.sharedMesh = mesh;
        }

        public static void ApplyVisual(QuadScript quad)
        {
            if (Active.Count == 0 || quad.QuadSphere != _sphere || Visual.ContainsKey(quad)) return;
            Mesh source = quad.RenderingData.TerrainMesh;
            if (source == null) return;
            Bounds bounds = source.bounds;
            double radius = bounds.extents.magnitude;
            // Coarse orbital tiles need no underground detail.
            if (radius > 8192) return;
            Mesh result = CutMesh(source, quad.PlanetPosition, radius + bounds.center.magnitude, true, Active, quad.QuadSphere.NumVerticesOnPaddedQuadEdge);
            if (result == null) return;
            var data = quad.RenderingData;
            Visual.Add(quad, new Replacement { Source = source, Cut = result, OriginalBounds = data.BoundingBox });
            // Include newly exposed underground faces in Juno's own LOD/culling bounds.
            var box = data.BoundingBox;
            var bounds3 = result.bounds;
            Vector3 ext = bounds3.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = bounds3.center + new Vector3((i & 1) == 0 ? -ext.x : ext.x,
                    (i & 2) == 0 ? -ext.y : ext.y, (i & 4) == 0 ? -ext.z : ext.z);
                Vector3d p = data.BoundingBoxRotation * (quad.PlanetPosition + (Vector3d)corner);
                box.Min = new Vector3d(Math.Min(box.Min.x,p.x),Math.Min(box.Min.y,p.y),Math.Min(box.Min.z,p.z));
                box.Max = new Vector3d(Math.Max(box.Max.x,p.x),Math.Max(box.Max.y,p.y),Math.Max(box.Max.z,p.z));
            }
            data.BoundingBox = box;
            SetVisual(quad, result);
        }

        public static void ReleaseVisual(QuadScript quad)
        {
            Replacement replacement;
            if (!Visual.TryGetValue(quad, out replacement)) return;
            Visual.Remove(quad);
            RestoreVisual(quad, replacement);
        }

        private static void RestoreVisual(QuadScript quad, Replacement pair)
        {
            if (quad.RenderingData.TerrainMesh == pair.Cut)
            {
                quad.RenderingData.BoundingBox = pair.OriginalBounds;
                SetVisual(quad, pair.Source);
            }
            DiscardCopy(pair.Cut);
        }

        private static MeshCollider GetCollider(object quad)
        {
            return (Collider.GetValue(quad) as QuadSpherePoolItem<MeshCollider>)?.Item;
        }

        public static void ApplyPhysics(PhysicsQuadManager manager, object quad)
        {
            if (Active.Count == 0 || _sphere == null || _sphere.PhysicsManager != manager || PhysicsMeshes.ContainsKey(quad)) return;
            MeshCollider collider = GetCollider(quad);
            if (collider == null || collider.sharedMesh == null) return;
            Mesh source = collider.sharedMesh;
            Vector3d center = (Vector3d)Center.GetValue(quad);
            // Physics meshes upload without recomputing bounds.
            Mesh result = CutMesh(source, center, PhysicsRadius, false, Active);
            if (result == null) return;
            PhysicsMeshes.Add(quad, new Replacement { Source = source, Cut = result, Body = collider });
            collider.sharedMesh = result.GetIndexCount(0) == 0 ? null : result;
        }

        public static void ReleasePhysics(object quad)
        {
            Replacement replacement;
            if (!PhysicsMeshes.TryGetValue(quad, out replacement)) return;
            PhysicsMeshes.Remove(quad);
            RestorePhysics(quad, replacement);
        }

        private static void RestorePhysics(object quad, Replacement pair)
        {
            MeshCollider collider = GetCollider(quad);
            if (collider != null && (collider.sharedMesh == pair.Cut || collider.sharedMesh == null))
                collider.sharedMesh = pair.Source;
            DiscardCopy(pair.Cut);
        }

        private static void DiscardCopy(Mesh mesh)
        {
            if (Application.isPlaying) Object.Destroy(mesh);
            else Object.DestroyImmediate(mesh);
        }

        public static void LimitCamera(Transform target, Transform camera)
        {
            if (target == null || camera == null) return;
            Vector3 start = target.position, delta = camera.position - start;
            float distance = delta.magnitude;
            if (distance < .5f) return;
            float limit = CameraClearance(start, camera.position);
            if (limit < distance) camera.position = start + delta * (Mathf.Max(.1f, limit - .5f) / distance);
        }

        internal static float CameraClearance(Vector3 start, Vector3 end)
        {
            Vector3 delta = end - start;
            float limit = delta.magnitude;
            if (limit < .001f) return limit;
            var ray = new Ray(start, delta / limit);
            foreach (var pair in PhysicsMeshes.Values)
            {
                MeshCollider body = pair.Body;
                if (body != null && body.enabled && body.bounds.IntersectRay(ray) &&
                    body.Raycast(ray, out RaycastHit hit, limit))
                    limit = hit.distance;
            }
            return limit;
        }

        internal static Mesh CutMesh(Mesh source, Vector3d center, double radius, bool visual, IList<DigTunnel> tunnels,
            int paddedEdge = 0)
        {
            List<Vector3> vertices = null;
            List<int> indices = null;
            TerrainBoreCut clipper = null;
            bool changed = false;
            foreach (DigTunnel tunnel in tunnels)
            {
                if (!tunnel.OverlapsColumn(center, radius)) continue;
                if (clipper == null)
                {
                    vertices = new List<Vector3>(source.vertexCount);
                    source.GetVertices(vertices);
                    indices = new List<int>();
                    source.GetTriangles(indices, 0);
                    clipper = new TerrainBoreCut(vertices);
                }
                changed |= clipper.Cut(tunnel, center, ref indices, paddedEdge);
            }
            if (!changed) return null;
            clipper.Finish(indices);
            Mesh output = new Mesh { name = "DigDemo " + source.name };
            if (vertices.Count > 65535) output.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            output.SetVertices(vertices);
            if (visual)
            {
                var normals = new List<Vector3>();
                source.GetNormals(normals);
                clipper.Extend(normals);
                output.SetNormals(normals);
                var colors = new List<Color>();
                source.GetColors(colors);
                clipper.Extend(colors);
                output.SetColors(colors);
                var uv = new List<Vector4>();
                for (int i = 0; i < 4; i++)
                {
                    uv.Clear();
                    source.GetUVs(i, uv);
                    if (uv.Count == 0) continue;
                    clipper.Extend(uv, i);
                    output.SetUVs(i, uv);
                }
            }
            output.SetTriangles(indices, 0);
            return output;
        }
    }
}
