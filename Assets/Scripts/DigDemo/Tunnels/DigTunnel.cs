using System;
using System.Xml.Linq;
using UnityEngine;

namespace DigDemo
{
    // Both vectors refer to the planet's rotating frame. Pitch is relative to
    // the radial horizon even on a slope or near a pole.
    internal readonly struct BoreAim
    {
        public readonly Vector3d Direction, Heading;
        public readonly double NosePitch, Pitch;

        private BoreAim(Vector3d direction, Vector3d heading, double nosePitch, double offset)
        {
            Direction = direction;
            Heading = heading;
            NosePitch = nosePitch;
            Pitch = Math.Max(-DigTunnel.MaxPitch, Math.Min(DigTunnel.MaxPitch, nosePitch + offset));
        }

        public static bool TryResolve(Vector3d up, Vector3d forward, double offset, out BoreAim aim)
        {
            aim = default;
            if (!(Math.Abs(up.sqrMagnitude - 1) < 1e-6 && forward.sqrMagnitude > 1e-16 &&
                  forward.sqrMagnitude < double.PositiveInfinity && Math.Abs(offset) <= DigTunnel.MaxPitch)) return false;
            Vector3d direction = forward / forward.magnitude;
            double rise = Vector3d.Dot(direction, up);
            Vector3d horizontal = direction - up * rise;
            if (horizontal.sqrMagnitude <= .001) return false;
            double pitch = Math.Atan2(rise, horizontal.magnitude) * 180 / Math.PI;
            aim = new BoreAim(direction, horizontal.normalized, pitch, offset);
            return true;
        }
    }

    // A finite swept cutter in the planet's rotating frame. Local Y is radial, Z
    // is the horizontal heading. Axial and Crown rotate those two axes by pitch.
    public sealed class DigTunnel
    {
        public readonly Vector3d Origin, Up, Right, Forward;
        public readonly double Radius, Stroke, Pitch;
        public readonly int Strokes;
        internal readonly double Sin, Cos;
        internal readonly BoreProfile Profile;
        public double Length => Stroke * Strokes;
        public Vector3d Axis => Forward * Cos + Up * Sin;
        public Vector3d Face => Origin + Axis * Length;
        public Vector3d Center => Origin + Axis * (Length * .5);
        public double Reach => Length * .5 + Radius * 1.05;

        public DigTunnel(Vector3d origin, Vector3d heading, double radius, double stroke, double pitch, int strokes = 1)
            : this(origin, origin.normalized, heading, radius, stroke, pitch, strokes) { }

        // A tilted cutter's center is offset from its ground contact point.
        // Keep the horizon at the contact point even on a small planet.
        internal DigTunnel(Vector3d origin, Vector3d up, Vector3d heading, double radius, double stroke, double pitch, int strokes = 1)
        {
            Origin = origin;
            Up = up.normalized;
            Right = Vector3d.Cross(Up, heading).normalized;
            Forward = Vector3d.Cross(Right, Up).normalized;
            if (!(origin.sqrMagnitude > 0 && Forward.sqrMagnitude > .99 && ValidSize(radius, stroke) &&
                  Math.Abs(pitch) <= MaxPitch && strokes > 0 && stroke * strokes <= MaxLength))
                throw new ArgumentOutOfRangeException(nameof(strokes), "Invalid bore geometry");
            Radius = radius;
            Stroke = stroke;
            Strokes = strokes;
            Pitch = pitch;
            Sin = Math.Sin(pitch * Math.PI / 180);
            Cos = Math.Cos(pitch * Math.PI / 180);
            Profile = new BoreProfile(this);
        }

        public const double MaxLength = 2000;
        public const double MaxPitch = 60;
        internal static bool ValidSize(double radius, double stroke) =>
            radius >= 2 && radius <= 40 && stroke >= 2 && stroke <= 40;
        public DigTunnel WithStrokes(int count) => new DigTunnel(Origin, Up, Forward, Radius, Stroke, Pitch, count);

        // A high mountain tile can own a deep section of wall even when its
        // surface vertices are far above the cutter. Test the projected column.
        internal bool OverlapsColumn(Vector3d center, double tileRadius, double start = 0)
        {
            Vector3d p = Local(center);
            double r = tileRadius + Radius * 1.05;
            if (p.y + r < Math.Min(Sin * start, Sin * Length)) return false;
            double dz = Math.Max(0, Math.Max(start * Cos - p.z, p.z - Length * Cos));
            return p.x*p.x + dz*dz <= r*r;
        }

        public Vector3d LocalVector(Vector3d v)
        {
            return new Vector3d(Vector3d.Dot(v, Right), Vector3d.Dot(v, Up), Vector3d.Dot(v, Forward));
        }

        public Vector3d Local(Vector3d point) => LocalVector(point - Origin);
        public Vector3d SurfaceVector(Vector3d p) => Right * p.x + Up * p.y + Forward * p.z;
        public Vector3d Surface(Vector3d p) => Origin + SurfaceVector(p);
        public double Axial(Vector3d p) => Sin * p.y + Cos * p.z;
        public double Crown(Vector3d p) => Cos * p.y - Sin * p.z;
        public Vector3d SectionPoint(double x, double y, double a) => new Vector3d(x, y * Cos + a * Sin, a * Cos - y * Sin);

        // Intersect the true local gravity ray with the same convex slices that
        // cut the mesh. Only the connected void containing the observer (or the
        // exposed entry directly underneath) contributes a new ground height.
        public bool TryHeight(Vector3d position, double planetRadius, double original, out double height)
        {
            height = original;
            double r = position.magnitude;
            if (r <= 0) return false;
            Vector3d direction = position / r;
            double queryRadius = Math.Min(r, planetRadius + original);
            Vector3d p = Local(direction * queryRadius);
            if (!InPassage(p)) return false;
            double down = Profile.DistanceToRock(p, LocalVector(-direction));
            if (double.IsNaN(down) || double.IsInfinity(down)) return false;
            height = queryRadius - planetRadius - down;
            return true;
        }

        public bool InPassage(Vector3d p)
        {
            double along = Axial(p);
            if (along < -1e-6 || along > Length + 1e-6 || Math.Abs(p.x) > Radius * 1.05) return false;
            return Profile.Contains(p, along);
        }

        public XElement ToXml()
        {
            return new XElement("Tunnel", new XAttribute("shape", 2),
                new XAttribute("x", Origin.x), new XAttribute("y", Origin.y), new XAttribute("z", Origin.z),
                new XAttribute("fx", Forward.x), new XAttribute("fy", Forward.y), new XAttribute("fz", Forward.z),
                new XAttribute("radius", Radius), new XAttribute("stroke", Stroke),
                new XAttribute("pitch", Pitch), new XAttribute("strokes", Strokes));
        }

        public static DigTunnel FromXml(XElement e, double radius)
        {
            if ((int?)e.Attribute("shape") != 2) return null;
            Vector3d origin = new Vector3d((double)e.Attribute("x"), (double)e.Attribute("y"), (double)e.Attribute("z"));
            Vector3d forward = new Vector3d((double)e.Attribute("fx"), (double)e.Attribute("fy"), (double)e.Attribute("fz"));
            // Stored Forward is horizontal at the original contact point. Remove
            // the center's shift along it. Older center-anchored bores have zero shift.
            double cutterRadius = (double)e.Attribute("radius");
            double shift = Vector3d.Dot(origin, forward.normalized);
            if (!(origin.magnitude > radius * .5 && origin.magnitude < radius * 2 &&
                  Math.Abs(forward.sqrMagnitude - 1) < .01 && Math.Abs(shift) <= cutterRadius + 1e-5))
                return null;
            Vector3d up = origin - forward.normalized * shift;
            return new DigTunnel(origin, up, forward, cutterRadius, (double)e.Attribute("stroke"),
                (double)e.Attribute("pitch"), (int)e.Attribute("strokes"));
        }
    }
}
