#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Xml.Linq;
using Assets.Scripts.Terrain;
using Assets.Scripts.Terrain.Pooling;
using Assets.Scripts.Terrain.Rendering;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DigDemo
{
    // Run inside an isolated editor copy, using -executeMethod DigDemo.TunnelChecks.Run.
    public static class TunnelChecks
    {
        private static int _count;
        private static void Check(bool ok, string detail)
        {
            if (!ok) throw new Exception("Tunnel check failed: " + detail);
            _count++;
        }

        public static void Run()
        {
            var t = new DigTunnel(new Vector3d(0, 1000100, 0), Vector3d.forward, 8, 12, 0, 6);
            Check(TunnelPortals.Ready, "game fields");
            CheckPitchAndApi();
            CheckCentimeterInputs();
            var oblique = new DigTunnel(new Vector3d(300000, 800000, -500000), new Vector3d(1,2,3), 7.5, 10.1, -9.5, 8);
            var loaded = DigTunnel.FromXml(XElement.Parse(oblique.ToXml().ToString()), 1000000);
            Check(loaded != null && (loaded.Origin - oblique.Origin).magnitude < 1e-6 &&
                (loaded.Face-oblique.Face).magnitude < 1e-6 && loaded.Pitch == oblique.Pitch &&
                loaded.Stroke == oblique.Stroke && loaded.Radius == oblique.Radius, "XML");
            Vector3d local = new Vector3d(12, -31, -185);
            Check((loaded.Local(loaded.Surface(local)) - local).magnitude < 1e-6, "reference frame");
            DigState.SetTunnels("test", 1000000, new[] { t });
            DigState.AddHole("test", 1000000, Vector3d.forward, 10, 12);
            Check(DigState.GetSnapshot("test").Tunnels.Length == 1, "add hole");
            DigState.Clear("test");
            Check(DigState.GetSnapshot("test").Tunnels.Length == 1, "clear holes");
            DigState.SetTunnels("test", 1000000, Array.Empty<DigTunnel>());
            Check(DigState.GetSnapshot("test").Tunnels.Length == 0, "undo");
            DigState.ClearAll();
            CheckSave(t);

            foreach (int cells in new[] { 1, 8, 33, 64 })
                CheckBuried(t, cells);
            CheckSlope(new DigTunnel(t.Origin, t.Forward, 8,12,-12,10));
            CheckHill(t);
            CheckDeepTile(t);
            CheckSeams(oblique);
            CheckPoolRestore(t);
            Debug.Log("[TunnelChecks] physical checks passed");
            var harmony = new Harmony("DigDemo.TestSession");
            harmony.PatchAll(typeof(TunnelChecks).Assembly);
            Check(harmony.GetPatchedMethods().Count(m => m.Name == "OnCameraBelowTerrain") >= 4 && harmony.GetPatchedMethods().Count() >= 12, "Harmony binding");
            harmony.UnpatchAll("DigDemo.TestSession");
            Debug.Log("[TunnelChecks] PASS " + _count);
        }

        private static void CheckPitchAndApi()
        {
            var none = Array.Empty<DigTunnel>();
            const double ground = 1000100;
            Check(DigDemoController.BorePitch == 0, "zero default trim");
            foreach (var up in new[] { Vector3d.up, -Vector3d.up, new Vector3d(2, -5, 3).normalized })
            {
                Vector3d heading = Vector3d.Cross(up, new Vector3d(1,3,4)).normalized;
                foreach (int nose in new[] { -70,-60,-25,0,17,60,75 })
                foreach (int trim in new[] { -12,0,8 })
                {
                    double angle = nose * Math.PI / 180;
                    Vector3d direction = (heading * Math.Cos(angle) + up * Math.Sin(angle)) * 3.5;
                    double expected = Math.Max(-60, Math.Min(60, nose + trim));
                    Check(BoreAim.TryResolve(up, direction, trim, out var aim) &&
                        Math.Abs(aim.NosePitch - nose) < 1e-8 && Math.Abs(aim.Pitch - expected) < 1e-8 &&
                        (aim.Heading - heading).magnitude < 1e-8, "local horizon and signed trim");
                    var result = DigDemoController.PlanStroke(none, up * (ground+2), direction,
                        8,12,trim,ground,out var prior,out var cut);
                    Check(result == BoreResult.Applied && prior == null && Math.Abs(cut.Pitch-expected)<1e-8,
                        "trimmed bore pitch");
                    var foot = cut.Surface(cut.Profile.Rim(0,18));
                    Check((foot - up * ground).magnitude < 1e-7, "rim touches ground below craft");
                    double pitch = expected * Math.PI / 180;
                    Vector3d axis = heading*Math.Cos(pitch) + up*Math.Sin(pitch);
                    Check((cut.Axis-axis).magnitude < 1e-10, "new stroke follows 3D forward");
                    Check(DigDemoController.PlanStroke(new[] {cut},cut.Face,cut.Axis,8,12,0,null,
                        out var first, out var longer) == BoreResult.Applied && first == cut &&
                        (longer.Face - cut.Face - cut.Axis*12).magnitude < 1e-6, "API advance preserves axis");
                }
            }
            foreach (var invalid in new[] { Vector3d.up, -Vector3d.up, Vector3d.zero,
                new Vector3d(double.NaN,0,1), new Vector3d(0,0,double.PositiveInfinity) })
                Check(!BoreAim.TryResolve(Vector3d.up, invalid, 0, out _), "invalid or vertical direction");
            Vector3d center = Vector3d.up * ground;
            var downtilt = new Vector3d(0,-1,1);
            Check(DigDemoController.PlanStroke(none,center,downtilt,5,14,0,null,out _,out var t) ==
                BoreResult.Applied && (t.Origin-center).magnitude < 1e-9 &&
                (t.Axis-downtilt.normalized).magnitude < 1e-9, "explicit API center and direction");
            Check(DigDemoController.PlanStroke(none,center,new Vector3d(0,-3,1),5,14,0,null,out _,out _) ==
                BoreResult.Heading, "API does not silently clamp a steep direction");
            Check(DigDemoController.PlanStroke(none,center,downtilt,double.NaN,14,0,null,out _,out _) ==
                BoreResult.InvalidInput, "reject invalid API size");
            var existing = new[] { t };
            var inside = t.Face-t.Axis;
            Check(DigDemoController.PlanStroke(existing,inside,new Vector3d(0,1,1),5,14,0,ground,out _,out _) ==
                BoreResult.Approach, "same horizontal heading, incorrect pitch");
            Check(DigDemoController.PlanStroke(existing,inside,downtilt,9,8,38,ground,out _,out var continued) ==
                BoreResult.Applied && continued.Pitch == t.Pitch && continued.Stroke == 14 && continued.Radius == 5,
                "new settings cannot rotate an old bore");
            Check(DigDemoController.PlanStroke(existing,inside,downtilt,5,14,0,null,out _,out _) ==
                BoreResult.Overlap, "API does not move a cutter to another position");
            Check(DigDemoController.AdvanceBore(center,downtilt,5,14,out var unloaded) == BoreResult.Unavailable &&
                unloaded == null, "public API outside flight");

            // A 2 m stroke at -60 degrees used to stop above the surface for an 8 m cutter.
            var steep = new Vector3d(0,-Math.Sqrt(3),1);
            Check(DigDemoController.PlanStroke(none,center,steep,8,2,0,ground,out _,out var shortCut) ==
                BoreResult.Applied, "short steep opening");
            Check(DigDemoController.PlanStroke(none,Vector3d.up*1000,Vector3d.forward,40,2,-60,1000,
                out _, out var moon) == BoreResult.Applied, "tilted bore on small body");
            var reloaded = DigTunnel.FromXml(moon.ToXml(),1000);
            Check(reloaded != null && (reloaded.Axis - moon.Axis).magnitude < 1e-10 &&
                (reloaded.Surface(reloaded.Profile.Rim(0,18)) - Vector3d.up*1000).magnitude < 1e-8,
                "cutter shift survives save on a small body");
            Check(DigDemoController.PlanStroke(new[] {reloaded},Vector3d.up*1000,Vector3d.forward,
                40,2,-60,1000,out _,out var step) == BoreResult.Applied &&
                (step.Axis - moon.Axis).magnitude < 1e-10, "exact 60-degree approach and no accumulated rotation");
            var flat = Grid(24,z => (float)(ground-shortCut.Origin.y));
            WithCut(flat,shortCut,body => {
                Vector3 p = (center-shortCut.Origin).ToVector3() + new Vector3(.11f,4,.65f);
                Check(Hit(body,p,Vector3.down)>4.15, "steep first stroke reaches real terrain");
            });
            Object.DestroyImmediate(flat);
        }

        private static void CheckCentimeterInputs()
        {
            const double radius = 1274200;
            Vector3d center = Vector3d.up * (radius + 100);
            DigState.AddHole("cm-test",radius,Vector3d.up,.01,.01);
            var state = DigState.GetSnapshot("cm-test");
            double centerDepth = state.DepthAt(Vector3d.up);
            Check(Math.Abs(centerDepth-.01)<1e-10,"centimeter depth at crater center");
            Check(state.DepthAt((Vector3d.up * radius + Vector3d.right*.02).normalized)==0,
                "two centimeters outside point sample");
            int touched = 0;
            foreach (double x in new[] {-10d,10d})
            foreach (double z in new[] {-10d,10d})
                if (state.DepthAt(new Vector3d(x,radius,z).normalized) > 0) touched++;
            Check(touched == 0,"a one-centimeter crater can miss every vertex of a 20 m cell");
            DigState.ClearAll();

            // Use two independent cuts since a continuation keeps its original stroke.
            var source = Grid(15, z => 12);
            float[] depths = new float[2];
            for (int i = 0; i < depths.Length; i++)
            {
                Check(DigDemoController.PlanStroke(Array.Empty<DigTunnel>(),center,Vector3d.forward,
                    2,2+i*.01,0,null,out _,out var bore) == BoreResult.Applied,"fractional stroke");
                WithCut(source,bore,body => {
                    depths[i]=Hit(body,new Vector3(.19f,.11f,.25f),Vector3.forward)+.25f;
                });
            }
            Object.DestroyImmediate(source);
            Check(Math.Abs(depths[1]-depths[0]-.01)<1e-4,"one-centimeter change in face position");
            Check(DigDemoController.PlanStroke(Array.Empty<DigTunnel>(),center,Vector3d.forward,2,.01,0,null,
                out _,out _) == BoreResult.InvalidInput,"one-centimeter stroke below supported range");
            Debug.Log($"[TunnelChecks] crater center={centerDepth:F4}m corners={touched}/4, face={depths[0]:F5}m vs {depths[1]:F5}m");
        }

        private static void CheckSave(DigTunnel t)
        {
            string root = Path.Combine(Application.temporaryCachePath, "DigDemoTests-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(root, "DigDemo-DigData.xml");
            Directory.CreateDirectory(root);
            try
            {
                object first = new object(), restored = new object(), legacy = new object();
                DigPersistence.EnsureLoaded(root, first);
                DigState.SetTunnels("test", 1000000, new[] { t });
                Check(DigPersistence.TrySave(root, first), "tunnel only save");
                string saved = File.ReadAllText(path);
                Check(XElement.Parse(saved).Descendants("Tunnel").Count() == 1, "tunnel only XML");
                DigState.SetTunnels("test", 1000000, Array.Empty<DigTunnel>());
                Check(DigPersistence.TrySave(root, first), "atomic overwrite");
                File.WriteAllText(path, saved);
                Check(!DigPersistence.TrySave(root, restored) && File.ReadAllText(path) == saved, "outgoing save guard");
                DigPersistence.EnsureLoaded(root, restored);
                Check(DigState.GetSnapshot("test").Tunnels.Length == 1, "same-directory quickload");
                DigState.AddHole("test", 1000000, Vector3d.forward, 12.5, 2.75);
                Check(DigPersistence.TrySave(root, restored), "save tunnel and crater");
                var doc = XDocument.Load(path);
                doc.Root.SetAttributeValue("version", 2);
                var road = new XElement("Tunnel", new XAttribute("shape",1), new XAttribute("grade",.05));
                doc.Descendants("Tunnel").Single().ReplaceWith(road);
                doc.Save(path);
                var v2 = new object();
                DigPersistence.EnsureLoaded(root, v2);
                Check(DigState.GetSnapshot("test").Tunnels.Length == 0, "old road inactive");
                Check(DigPersistence.TrySave(root,v2) &&
                    XElement.DeepEquals(XDocument.Load(path).Root.Element("LegacyRoads").Descendants("Tunnel").Single(), road),
                    "preserve old road data");
                doc.Root.SetAttributeValue("version", 1);
                doc.Descendants("Tunnel").Remove();
                doc.Save(path);
                DigPersistence.EnsureLoaded(root, legacy);
                var state = DigState.GetSnapshot("test");
                Check(state.Tunnels.Length == 0 && state.Operations.Length == 1 &&
                    Math.Abs(state.Operations[0].Depth - 2.75) < .0001, "v1 compatibility");
            }
            finally
            {
                DigState.ClearAll();
                File.Delete(path);
                File.Delete(path + ".tmp");
                Directory.Delete(root);
            }
        }

        private static Mesh Grid(int cells, Func<float,float> top)
        {
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            for (int j = 0; j <= cells; j++)
            for (int i = 0; i <= cells; i++)
            {
                float z = -150f + 300f*j/cells;
                vertices.Add(new Vector3(-150f + 300f*i/cells, top(z), z));
                if (i == 0 || j == 0) continue;
                int k = vertices.Count - 1;
                indices.AddRange(new[] { k-cells-2, k-1, k, k-cells-2, k, k-cells-1 });
            }
            var source = new Mesh();
            source.SetVertices(vertices);
            source.SetTriangles(indices, 0);
            source.RecalculateNormals();
            source.SetColors(vertices.Select(v => new Color(.8f,.5f,.25f,.77f)).ToList());
            for (int i = 0; i < 4; i++) source.SetUVs(i, vertices.Select(v => new Vector4(v.x,v.z,1,i)).ToList());
            return source;
        }

        private static void WithCut(Mesh source, DigTunnel t, Action<MeshCollider> probe)
        {
            var vertices = source.vertices;
            var indices = source.triangles;
            Mesh visual = TunnelPortals.CutMesh(source, t.Origin, 300, true, new[] { t });
            Mesh physical = TunnelPortals.CutMesh(source, t.Origin, 300, false, new[] { t });
            var go = new GameObject("cut terrain");
            try
            {
                Check(source.vertices.SequenceEqual(vertices) && source.triangles.SequenceEqual(indices), "intact pool mesh");
                Check(visual != null && physical != null && visual.triangles.SequenceEqual(physical.triangles) &&
                    visual.vertices.SequenceEqual(physical.vertices), "mesh parity");
                var uv = new List<Vector4>();
                visual.GetUVs(3,uv);
                Check(uv.Count == visual.vertexCount && uv.All(v => Mathf.Abs(v.w-3) < 1e-4f) &&
                    visual.normals.Length == visual.vertexCount && visual.colors.Length == visual.vertexCount &&
                    visual.colors.All(v => Mathf.Abs(v.a-.77f) < .001f), "interpolated channels");
                if (t.Pitch == 0 && vertices.Length == 4)
                {
                    var tex = visual.uv;
                    var tri = visual.triangles;
                    var normals = visual.normals;
                    double area = 0;
                    for (int i = 0; i < tri.Length; i += 3)
                    {
                        int a = tri[i], b = tri[i+1], c = tri[i+2];
                        if (normals[a].z > -.9999f) continue;
                        Vector2 v = tex[b]-tex[a], w = tex[c]-tex[a];
                        area += .5 * Math.Abs(v.x*w.y - v.y*w.x);
                    }
                    Check(area > 185 && area < 215, "end face texture area " + area);
                }
                var body = go.AddComponent<MeshCollider>();
                body.sharedMesh = physical;
                Physics.SyncTransforms();
                probe(body);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(physical);
                Object.DestroyImmediate(visual);
            }
        }

        private static float Hit(MeshCollider body, Vector3 point, Vector3 direction)
        {
            Check(body.Raycast(new Ray(point,direction),out RaycastHit hit,350), "missing rock from " + point + " " + direction);
            return hit.distance;
        }

        private static void CheckBuried(DigTunnel t, int cells)
        {
            var source = Grid(cells, z => 18);
            var p = new Vector3(.33f,.14f,24.37f);
            WithCut(source,t,body => {
                foreach (var dir in new[] {Vector3.up, Vector3.down, Vector3.right, Vector3.left})
                    Check(Math.Abs(Hit(body,p,dir)-8) < .7, "intact wall " + dir);
                Check(Math.Abs(Hit(body,p,Vector3.forward)+p.z-t.Length) < .001, "working face");
                Check(Math.Abs(Hit(body,p,Vector3.back)-p.z) < .001, "rear face");
                Check(Math.Abs(Hit(body,p+Vector3.up*40,Vector3.down)-22-p.y) < .001, "intact roof above");
                Vector3d planetPoint = t.Surface((Vector3d)p);
                double distance = Hit(body,p,-planetPoint.normalized.ToVector3());
                Check(t.TryHeight(planetPoint,1000000,118,out double h) &&
                    Math.Abs(h + distance - (planetPoint.magnitude-1000000)) < .001, "inside AGL");
                Check(!t.TryHeight(planetPoint+t.Up*30,1000000,118,out h) && h == 118, "outside AGL");
                Check(!t.TryHeight(t.Face+t.Axis,1000000,118,out h), "unexcavated rock");
            });
            var longer = t.WithStrokes(t.Strokes+1);
            WithCut(source,longer,body => {
                Check(Math.Abs(Hit(body,p,Vector3.forward)+p.z-longer.Length) < .001, "no old face");
                Check(Math.Abs(Hit(body,new Vector3(.1f,.1f,79),Vector3.back)-79) < .001, "open joint");
            });
            Object.DestroyImmediate(source);
        }

        private static void CheckSlope(DigTunnel t)
        {
            float surface = (float)(-t.Radius/t.Cos);
            var source = Grid(30,z => surface);
            foreach (int strokes in new[] { 1, 3, t.Strokes })
            {
                var bore = t.WithStrokes(strokes);
                WithCut(source,bore,body => {
                    Vector3 axis = bore.Profile.Axis.ToVector3();
                    Vector3 point = bore.SectionPoint(.31,-3.5,bore.Length-5).ToVector3();
                    if (strokes >= 3) Check(Math.Abs(Hit(body,point,axis)-5) < .002, "inclined face");
                    var start = new Vector3(.23f,15,strokes == 1 ? 6 : 20);
                    double distance = Hit(body,start,Vector3.down);
                    Check(distance > 15-surface+.5, "slot at the entrance");
                    Check(Math.Abs(Hit(body,start+Vector3.right*14,Vector3.down) - (15-surface)) < .002,"uncut flank");
                    Check(bore.TryHeight(bore.Surface((Vector3d)start),1000000,100+surface,out double h) &&
                        Math.Abs(h-(115-distance)) < .005, "entry AGL");
                    if (strokes < 10) return;
                    Check(Math.Abs(Hit(body,new Vector3(.33f,15,95),Vector3.down)-(15-surface)) < .002,"roof after entry");
                    for (int i = 1; i < 118; i++)
                    {
                        Vector3 inside = t.SectionPoint(.39,.1,i+.43).ToVector3();
                        Check(Math.Abs(Hit(body,inside,axis)+i+.43-t.Length) < .002, "no internal disk at " + i);
                        Vector3d world = t.Surface((Vector3d)inside);
                        double down = Hit(body,inside,-world.normalized.ToVector3());
                        Check(t.TryHeight(world,1000000,100+surface,out double floor) &&
                            Math.Abs(world.magnitude-1000000-down-floor) < .005,"floor AGL " + i);
                    }
                });
            }
            Object.DestroyImmediate(source);
        }

        private static void CheckHill(DigTunnel t)
        {
            var air = Grid(8,z => -30);
            Check(TunnelPortals.CutMesh(air,t.Origin,300,true,new[] {t}) == null,"no lining in air");
            Object.DestroyImmediate(air);
            var hill = Grid(30,z => 24-.8f*Mathf.Abs(z-60));
            var start = new Vector3(.2f,.13f,-10);
            WithCut(hill,t.WithStrokes(5),body => {
                Check(Math.Abs(Hit(body,start,Vector3.forward)-70) < .002,"blind hill bore");
            });
            WithCut(hill,t.WithStrokes(10),body => {
                Check(!body.Raycast(new Ray(start,Vector3.forward),out _,150),"breakthrough");
                Check(!body.Raycast(new Ray(start+Vector3.forward*140,Vector3.back),out _,150),"clear return");
                Check(Hit(body,start+Vector3.right*12,Vector3.forward) < 50,"rock beside opening");
                Check(Math.Abs(Hit(body,new Vector3(.21f,40,60),Vector3.down)-16) < .002,"hill silhouette");
                Check(Math.Abs(Hit(body,new Vector3(.21f,0,60),Vector3.up)-8) < .3,"stone ceiling");
            });
            Object.DestroyImmediate(hill);
        }

        private static void CheckDeepTile(DigTunnel t)
        {
            var deep = new DigTunnel(t.Origin,t.Forward,8,20,-60,100);
            Vector3d center = t.Origin + t.Up*700 + t.Forward*900;
            var tile = Grid(2, z => 0);
            var mesh = TunnelPortals.CutMesh(tile,center,300,true,new[] { deep });
            Check(mesh != null && mesh.bounds.min.y < -2300, "deep side walls in elevated terrain");
            Check(deep.OverlapsColumn(center,300) && !deep.OverlapsColumn(center+t.Right*500,300), "projected overlap");
            Object.DestroyImmediate(mesh);
            Object.DestroyImmediate(tile);
        }

        private static void CheckSeams(DigTunnel t)
        {
            // Neighbouring quads can have different, independently rounded origins.
            var shared = new List<Vector3d>();
            foreach (int side in new[] { -1, 1 })
            {
                Vector3d center = (Vector3d)t.Surface(new Vector3d(20*side,15,40)).ToVector3();
                var points = new List<Vector3>();
                foreach (double z in new[] { -5d,100d })
                foreach (double x in new[] { Math.Min(40*side,0), Math.Max(40*side,0) })
                    points.Add((t.Surface(new Vector3d(x,15,z))-center).ToVector3());
                var triangles = new List<int> {0,2,1,1,2,3};
                var clipper = new TerrainBoreCut(points);
                Check(clipper.Cut(t,center,ref triangles), "oblique bore");
                clipper.Finish(triangles);
                foreach (int sideIndex in new[] {6,18})
                {
                    Vector3d expected = t.Surface(t.Profile.Rim(12,sideIndex));
                    Vector3d closest = triangles.Select(i => center + (Vector3d)points[i])
                        .OrderBy(v => (v-expected).sqrMagnitude).First();
                    Check((closest-expected).magnitude < .0001,"wall at quad boundary");
                    shared.Add(closest);
                }
            }
            Check((shared[0]-shared[2]).magnitude < .0001 && (shared[1]-shared[3]).magnitude < .0001, "adjacent edges");
        }

        // Exercise Juno's real quad and pool types without booting a flight scene.
        // Constructors which require the running game's singleton are skipped here.
        private static void CheckPoolRestore(DigTunnel tunnel)
        {
            var terrain = new Mesh();
            terrain.vertices = new[] { new Vector3(-400,10,-400), new Vector3(-400,10,400),
                new Vector3(400,10,400), new Vector3(400,10,-400) };
            terrain.triangles = new[] { 0,1,2,0,2,3 };
            terrain.RecalculateNormals();
            var root = new GameObject("pool check");
            root.SetActive(false);
            var ground = new GameObject("loaded physics tile");
            try
            {
                var sphere = root.AddComponent<QuadSphereScript>();
                var quad = (QuadScript)FormatterServices.GetUninitializedObject(typeof(QuadScript));
                quad.QuadSphere = sphere;
                quad.PlanetPosition = tunnel.Origin;
                AccessTools.Property(typeof(QuadScript), "RenderingData").SetValue(quad,
                    new QuadRenderingData { TerrainMesh = terrain, BoundingBoxRotation = Quaterniond.identity });
                AccessTools.Field(typeof(QuadSphereScript), "_roots").SetValue(sphere, new List<QuadScript> { quad });
                AccessTools.Field(typeof(QuadSphereScript), "_quadStack").SetValue(sphere, new Stack<QuadScript>());
                var manager = (PhysicsQuadManager)FormatterServices.GetUninitializedObject(typeof(PhysicsQuadManager));
                AccessTools.Field(typeof(QuadSphereScript), "_physicsQuadManager").SetValue(sphere, manager);
                var body = ground.AddComponent<MeshCollider>();
                body.sharedMesh = terrain;
                var type = AccessTools.Inner(typeof(PhysicsQuadManager), "PhysicsQuadData");
                var data = FormatterServices.GetUninitializedObject(type);
                AccessTools.Field(type, "Collider").SetValue(data, new QuadSpherePoolItem<MeshCollider>(1,null) { Item = body });
                AccessTools.Field(type, "MeshCenter").SetValue(data, tunnel.Origin);
                var listField = AccessTools.Field(typeof(PhysicsQuadManager), "_quadsLoaded");
                var list = Activator.CreateInstance(listField.FieldType);
                listField.FieldType.GetMethod("AddLast", new[] { type }).Invoke(list, new[] { data });
                listField.SetValue(manager, list);
                TunnelPortals.Rebuild(sphere, new[] { tunnel });
                Check(TunnelPortals.VisualCount == 1 && TunnelPortals.PhysicsCount == 1, "replace both quads");
                Check(body.sharedMesh != terrain && quad.RenderingData.TerrainMesh != terrain, "private copies");
                Physics.SyncTransforms();
                var camera = new Vector3(.21f,2,13.7f);
                float headroom = TunnelPortals.CameraClearance(camera,camera+Vector3.up*9);
                Check(Math.Abs(headroom-6) < .3f, "camera blocked by roof");
                Check(TunnelPortals.CameraClearance(camera,camera+Vector3.up*3) == 3, "unobstructed lift");
                TunnelPortals.ReleaseVisual(quad);
                TunnelPortals.ReleasePhysics(data);
                Check(body.sharedMesh == terrain && quad.RenderingData.TerrainMesh == terrain, "restore on unload");
                TunnelPortals.ApplyVisual(quad);
                TunnelPortals.ApplyPhysics(manager, data);
                Check(body.sharedMesh != terrain && quad.RenderingData.TerrainMesh != terrain, "reapply on re-use");
                var initial = body.sharedMesh;
                int count = initial.vertexCount;
                TunnelPortals.Rebuild(sphere, new[] { tunnel.WithStrokes(tunnel.Strokes+1) });
                Check(body.sharedMesh.vertexCount > count, "advance in loaded tile");
                TunnelPortals.Rebuild(sphere, new[] { tunnel });
                Check(body.sharedMesh.vertexCount == count, "backfill in loaded tile");
                TunnelPortals.Rebuild(sphere, new[] { tunnel.WithStrokes(120) });
                Mesh unchanged = body.sharedMesh, view = quad.RenderingData.TerrainMesh;
                TunnelPortals.Rebuild(sphere, new[] { tunnel.WithStrokes(121) });
                Check(body.sharedMesh == unchanged && quad.RenderingData.TerrainMesh == view, "distant stroke retains mesh");
                TunnelPortals.Rebuild(sphere, Array.Empty<DigTunnel>());
                Check(body.sharedMesh == terrain && quad.RenderingData.TerrainMesh == terrain, "restore on undo");
                Check(TunnelPortals.VisualCount == 0 && TunnelPortals.PhysicsCount == 0, "no retained copies");
            }
            finally
            {
                TunnelPortals.Rebuild(null, null);
                Object.DestroyImmediate(ground);
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(terrain);
            }
        }

    }
}
#endif
