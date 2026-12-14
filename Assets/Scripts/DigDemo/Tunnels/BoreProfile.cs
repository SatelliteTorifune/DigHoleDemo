using System;
using UnityEngine;

namespace DigDemo
{
    // Half-spaces use the convention dot(N,p) <= Offset for the removed volume.
    internal readonly struct BorePlane
    {
        public readonly Vector3d N;
        public readonly double Offset;
        public BorePlane(Vector3d n, double offset) { N = n; Offset = offset; }
        public double At(Vector3d p) => Vector3d.Dot(N, p) - Offset;
    }

    // Each slice is a short polygonal frustum. Its outer faces are the rock cut
    // surfaces. Internal section disks never become part of the planet mesh.
    internal sealed class BoreProfile
    {
        public const int Sides = 24;
        private readonly DigTunnel _t;
        private readonly double[] _radii;
        private readonly Vector3d[] _rim = new Vector3d[Sides];
        private readonly Vector3d[] _side = new Vector3d[Sides];
        private readonly double[] _support = new double[Sides];
        public readonly Vector3d Axis;
        public readonly double Spacing;
        public int Count => _radii.Length - 1;

        public BoreProfile(DigTunnel tunnel)
        {
            _t = tunnel;
            Axis = tunnel.SectionPoint(0, 0, 1);
            int slices = (int)Math.Ceiling(tunnel.Stroke / 3.0);
            Spacing = tunnel.Stroke / slices;
            _radii = new double[tunnel.Strokes * slices + 1];
            for (int i = 0; i < Sides; i++)
            {
                double a = (i + .085 * Math.Sin(i * Math.PI / 2)) * 2 * Math.PI / Sides;
                _rim[i] = tunnel.SectionPoint(Math.Cos(a), Math.Sin(a), 0);
            }
            for (int i = 0; i < Sides; i++)
            {
                _side[i] = (_rim[i] + _rim[(i + 1) % Sides]).normalized;
                _support[i] = Vector3d.Dot(_rim[i], _side[i]);
            }
            // Small, repeatable differences between successive cuts. Existing
            // rings must not move when the cutter advances or a save is reloaded.
            double seed = Vector3d.Dot(tunnel.Origin, new Vector3d(.17,.27,.61));
            for (int i = 0; i <= Count; i++)
            {
                double chip = .5 * Math.Sin(seed + i * 1.83) + .5 * Math.Sin(seed * 1.7 + i * .93);
                _radii[i] = tunnel.Radius + (i == 0 ? 0 : Math.Min(.16, tunnel.Radius * .02) * chip);
            }
        }

        public int Slice(double along) => Math.Max(0, Math.Min(Count - 1, (int)Math.Floor(along / Spacing)));
        public Vector3d Rim(int ring, int j) => Axis * (Spacing * ring) + _rim[j % Sides] * _radii[ring];

        public BorePlane Side(int slice, int j)
        {
            double slope = (_radii[slice + 1] - _radii[slice]) / Spacing;
            return new BorePlane(_side[j] - Axis * (slope * _support[j]),
                _support[j] * (_radii[slice] - slope * (slice * Spacing)));
        }

        public bool Contains(Vector3d p, double along)
        {
            int slice = Slice(along);
            for (int j = 0; j < Sides; j++)
                if (Side(slice, j).At(p) > 1e-6) return false;
            return true;
        }

        // Step across adjoining frusta along the radial ray, stopping on the
        // first exposed side or the actual end cap, never on an internal disk.
        public double DistanceToRock(Vector3d start, Vector3d direction)
        {
            double along = _t.Axial(start), step = _t.Axial(direction);
            int sign = step > 0 ? 1 : -1;
            for (int i = Slice(along); i >= 0 && i < Count; i += sign)
            {
                double edge = (i + (sign > 0 ? 1 : 0)) * Spacing;
                double end = Math.Abs(step) < 1e-12 ? double.PositiveInfinity : (edge - along) / step;
                double limit = double.PositiveInfinity;
                for (int j = 0; j < Sides; j++)
                {
                    BorePlane side = Side(i, j);
                    double v = Vector3d.Dot(side.N, direction);
                    if (v > 1e-12) limit = Math.Min(limit, -side.At(start) / v);
                }
                if (limit <= end || i + sign < 0 || i + sign >= Count) return Math.Max(0, Math.Min(limit, end));
            }
            return 0;
        }
    }
}
