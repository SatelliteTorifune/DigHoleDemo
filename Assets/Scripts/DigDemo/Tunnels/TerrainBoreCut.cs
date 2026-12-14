using System;
using System.Collections.Generic;
using UnityEngine;

namespace DigDemo
{
    // Treat each original planet triangle as the top of a solid column. Keep the
    // part of its surface outside the cutter, then add just the cutter faces that
    // lie inside that column. The result uses the quad's own shader and collider.
    internal sealed class TerrainBoreCut
    {
        private const double Eps = 1e-7;
        private readonly List<Vector3> _points;
        private readonly List<int> _rock = new List<int>();
        private readonly List<Sample> _samples = new List<Sample>();
        private readonly List<Vector3d> _source = new List<Vector3d>();
        private readonly List<Vector3d> _polygon = new List<Vector3d>(32);
        private readonly List<Vector3d> _rest = new List<Vector3d>(32);
        private readonly List<Vector3d> _outside = new List<Vector3d>(32);
        private readonly List<Vector3d> _slice = new List<Vector3d>(32);
        private readonly List<Vector3d> _temp = new List<Vector3d>(32);
        private readonly BorePlane[] _column = new BorePlane[4];

        private struct Sample
        {
            public int A, B, C;
            public float Wa, Wb, Wc, TextureB, TextureC;
            public Vector3 Normal;
            public float Tint;
        }

        private DigTunnel _t;
        private Vector3d _center;
        private Vector3d _a, _b, _c, _normal;
        private int _ia, _ib, _ic;
        private bool _changed;

        public TerrainBoreCut(List<Vector3> points) { _points = points; }

        public void Finish(List<int> indices) => indices.AddRange(_rock);

        // Interpolate all four texture channels, including both biome splat maps.
        public void Extend(List<Vector4> uv, int channel)
        {
            foreach (Sample s in _samples)
            {
                Vector4 a = uv[s.A], b = uv[s.B]-a, c = uv[s.C]-a;
                // Juno stores both pairs of texture coordinates in TEXCOORD0.
                // The other three channels are material and biome weights.
                float wb = channel == 0 ? s.TextureB : s.Wb;
                float wc = channel == 0 ? s.TextureC : s.Wc;
                uv.Add(a + b*wb + c*wc);
            }
        }

        public void Extend(List<Vector3> normals)
        {
            if (normals.Count == 0) return;
            foreach (Sample s in _samples)
                normals.Add(s.Normal.sqrMagnitude > .5f ? s.Normal :
                    (normals[s.A]*s.Wa + normals[s.B]*s.Wb + normals[s.C]*s.Wc).normalized);
        }

        public void Extend(List<Color> colors)
        {
            if (colors.Count == 0) return;
            foreach (Sample s in _samples)
            {
                Color color = colors[s.A]*s.Wa + colors[s.B]*s.Wb + colors[s.C]*s.Wc;
                color.r *= s.Tint;
                color.g *= s.Tint;
                color.b *= s.Tint;
                colors.Add(color);
            }
        }

        public bool Cut(DigTunnel tunnel, Vector3d center, ref List<int> triangles, int paddedEdge = 0)
        {
            _t = tunnel;
            _center = center;
            _changed = false;
            _source.Clear();
            foreach (Vector3 v in _points) _source.Add(_t.Local(center + (Vector3d)v));
            var next = new List<int>(triangles.Count);
            double r = _t.Radius * 1.05;
            for (int i = 0; i < triangles.Count; i += 3)
            {
                _ia = triangles[i]; _ib = triangles[i+1]; _ic = triangles[i+2];
                _a = _source[_ia]; _b = _source[_ib]; _c = _source[_ic];
                double minZ = Min(_a.z, _b.z, _c.z), maxZ = Max(_a.z, _b.z, _c.z);
                double dz = r * Math.Abs(_t.Sin);
                if (Min(_a.x,_b.x,_c.x) > r || Max(_a.x,_b.x,_c.x) < -r ||
                    maxZ < -dz || minZ > _t.Cos * _t.Length + dz ||
                    Max(_a.y,_b.y,_c.y) < Math.Min(0, _t.Length * _t.Sin) - r)
                {
                    Keep(next);
                    continue;
                }

                _normal = Vector3d.Cross(_b-_a, _c-_a);
                if (_normal.sqrMagnitude < 1e-18) { Keep(next); continue; }
                double ca = _t.Crown(_a), cb = _t.Crown(_b), cc = _t.Crown(_c);
                if (Min(ca,cb,cc) > r || Max(ca,cb,cc) < -r) Keep(next);
                else CutSurface(next);

                // Juno duplicates the outside row and drops it below each visual
                // quad as a skirt. Clip that skirt but do not extrude it into rock.
                if (Math.Abs(_normal.y) < 1e-10 || OnSkirt(_ia,paddedEdge) ||
                    OnSkirt(_ib,paddedEdge) || OnSkirt(_ic,paddedEdge)) continue;
                FillColumn(minZ, maxZ, dz);
            }
            if (_changed) triangles = next;
            return _changed;
        }

        private static bool OnSkirt(int i, int n)
        {
            return n > 2 && i < n*n && (i < n || i >= n*(n-1) || i%n == 0 || i%n == n-1);
        }

        private static double Min(double x, double y, double z) => Math.Min(x, Math.Min(y,z));
        private static double Max(double x, double y, double z) => Math.Max(x, Math.Max(y,z));

        private void Keep(List<int> output)
        {
            output.Add(_ia); output.Add(_ib); output.Add(_ic);
        }

        // Split along the axial ring planes first. Within each slab subtract the
        // convex cross section, emitting the exterior of each successive plane.
        private void CutSurface(List<int> output)
        {
            BoreProfile shape = _t.Profile;
            double a = _t.Axial(_a), b = _t.Axial(_b), c = _t.Axial(_c);
            double min = Min(a,b,c), max = Max(a,b,c);
            if (max <= 0 || min >= _t.Length) { Keep(output); return; }
            int first = shape.Slice(min), last = shape.Slice(max);
            _polygon.Clear();
            _polygon.Add(_a); _polygon.Add(_b); _polygon.Add(_c);
            int oldPoints = _points.Count, oldSamples = _samples.Count, oldIndices = output.Count;
            Split(_polygon, new BorePlane(-shape.Axis, 0), _rest, _outside);
            Emit(_outside, output, Vector3d.zero);
            bool hit = false;
            for (int i = first; i <= last && _rest.Count >= 3; i++)
            {
                Split(_rest, new BorePlane(shape.Axis, (i+1)*shape.Spacing), _slice, _polygon);
                SwapContents(_rest, _polygon);
                List<Vector3d> current = _slice, inside = _temp;
                for (int j = 0; j < BoreProfile.Sides && current.Count >= 3; j++)
                {
                    Split(current, shape.Side(i,j), inside, _outside);
                    Emit(_outside, output, Vector3d.zero);
                    var swap = current; current = inside; inside = swap;
                }
                if (current.Count >= 3) hit = true;
            }
            Emit(_rest, output, Vector3d.zero);
            if (hit) { _changed = true; return; }
            // Preserve untouched triangles verbatim, even next to a rough rim.
            _points.RemoveRange(oldPoints, _points.Count-oldPoints);
            _samples.RemoveRange(oldSamples, _samples.Count-oldSamples);
            output.RemoveRange(oldIndices, output.Count-oldIndices);
            Keep(output);
        }

        private static void SwapContents(List<Vector3d> target, List<Vector3d> source)
        {
            target.Clear(); target.AddRange(source);
        }

        private void FillColumn(double minZ, double maxZ, double dz)
        {
            BoreProfile profile = _t.Profile;
            _column[0] = Edge(_a,_b); _column[1] = Edge(_b,_c); _column[2] = Edge(_c,_a);
            Vector3d up = _normal.normalized * Math.Sign(_normal.y);
            _column[3] = new BorePlane(up, Vector3d.Dot(up,_a));
            int first = profile.Slice((minZ-dz)/_t.Cos);
            int last = profile.Slice((maxZ+dz)/_t.Cos);
            for (int k = first; k <= last; k++)
            {
                for (int j = 0; j < BoreProfile.Sides; j++)
                {
                    Vector3d v0 = profile.Rim(k,j), v1 = profile.Rim(k+1,j);
                    Vector3d v2 = profile.Rim(k+1,j+1), v3 = profile.Rim(k,j+1);
                    _polygon.Clear();
                    _polygon.Add(v0); _polygon.Add(v1); _polygon.Add(v2); _polygon.Add(v3);
                    Expose(-profile.Side(k,j).N.normalized);
                }
            }
            if (first == 0) Cap(0, 1);
            if (last == profile.Count - 1) Cap(profile.Count, -1);
        }

        private BorePlane Edge(Vector3d start, Vector3d end)
        {
            Vector3d d = end-start;
            Vector3d n = new Vector3d(-d.z,0,d.x).normalized * Math.Sign(_normal.y);
            return new BorePlane(n, Vector3d.Dot(n,start));
        }

        private void Cap(int ring, int sign)
        {
            _polygon.Clear();
            for (int j = 0; j < BoreProfile.Sides; j++)
                _polygon.Add(_t.Profile.Rim(ring, sign > 0 ? j : BoreProfile.Sides - 1 - j));
            Expose(_t.Profile.Axis * sign);
        }

        private void Expose(Vector3d inward)
        {
            List<Vector3d> current = _polygon, next = _temp;
            foreach (BorePlane boundary in _column)
            {
                bool coplanar = Split(current, boundary, next, null);
                // A vertical face exactly on a tile edge belongs to the solid side.
                if (next.Count < 3 || (coplanar && Vector3d.Dot(inward,boundary.N) < 0)) return;
                var swap = current; current = next; next = swap;
            }
            int before = _rock.Count;
            Emit(current,_rock,inward);
            if (_rock.Count > before) _changed = true;
        }

        private static bool Split(List<Vector3d> input, BorePlane plane, List<Vector3d> inside, List<Vector3d> outside)
        {
            inside.Clear();
            outside?.Clear();
            if (input.Count < 3) return false;
            bool coplanar = true;
            Vector3d p = input[input.Count-1];
            double dp = plane.At(p);
            foreach (Vector3d q in input)
            {
                double dq = plane.At(q);
                if (Math.Abs(dq) > Eps) coplanar = false;
                if ((dp < -Eps && dq > Eps) || (dp > Eps && dq < -Eps))
                {
                    Vector3d mid = p + (q-p) * (dp/(dp-dq));
                    inside.Add(mid);
                    outside?.Add(mid);
                }
                if (dq <= Eps) inside.Add(q);
                if (dq >= -Eps) outside?.Add(q);
                p = q;
                dp = dq;
            }
            if (coplanar) outside?.Clear();
            return coplanar;
        }

        private void Emit(List<Vector3d> polygon, List<int> output, Vector3d inward)
        {
            if (polygon.Count < 3) return;
            int start = _points.Count;
            bool rock = inward.sqrMagnitude > .5;
            bool cap = rock && Math.Abs(Vector3d.Dot(inward, _t.Profile.Axis)) > .99;
            for (int i = 0; i < polygon.Count; i++)
            {
                Vector3d p = polygon[i];
                Vector3d ab = Vector3d.Cross(p-_a,_c-_a), ac = Vector3d.Cross(_b-_a,p-_a);
                double b = rock ? ab.y/_normal.y : Vector3d.Dot(ab,_normal)/_normal.sqrMagnitude;
                double c = rock ? ac.y/_normal.y : Vector3d.Dot(ac,_normal)/_normal.sqrMagnitude;
                double tb = b, tc = c;
                if (rock)
                {
                    // Wrap the original terrain texture around the bore with a seam
                    // at the crown. Project the face onto its own cross section.
                    // A top-down projection would collapse vertical walls to a line.
                    double y = _t.Crown(p);
                    double angle = Math.Atan2(p.x,-y);
                    if (y > 0 && Math.Abs(p.x) < Eps) angle = inward.x < 0 ? Math.PI : -Math.PI;
                    var offset = new Vector3d(cap ? 0 : _t.Radius * angle - p.x, 0, y * (_t.Sin + (cap ? 1 : 0)));
                    tb += Vector3d.Cross(offset,_c-_a).y/_normal.y;
                    tc += Vector3d.Cross(_b-_a,offset).y/_normal.y;
                }
                _points.Add((_t.Origin - _center + _t.SurfaceVector(p)).ToVector3());
                _samples.Add(new Sample {
                    A = _ia, B = _ib, C = _ic, Wa = (float)(1-b-c), Wb = (float)b, Wc = (float)c,
                    TextureB = (float)tb, TextureC = (float)tc,
                    Normal = rock ? _t.SurfaceVector(inward).ToVector3() : Vector3.zero,
                    Tint = rock ? (float)(.83 + .075 * Math.Sin(p.y*1.8 + p.x*.28 + p.z*.19)) : 1f
                });
                if (i < 2) continue;
                Vector3 v = _points[start];
                if (Vector3.Cross(_points[start+i-1]-v, _points[start+i]-v).sqrMagnitude < 1e-14f) continue;
                output.Add(start); output.Add(start+i-1); output.Add(start+i);
            }
        }
    }
}
