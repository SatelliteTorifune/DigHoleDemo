using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace DigDemo
{
    /// <summary>
    /// One carved crater. All magnitudes are stored in a frame that a planet modifier can use
    /// without knowing the planet (unit-sphere chord distance for radius, meters for depth).
    /// </summary>
    public sealed class DigOperation
    {
        /// <summary>Unit surface direction of the crater center.</summary>
        public Vector3d Direction;

        /// <summary>Crater outer radius as a chord distance on the unit sphere (radiusMeters / planetRadius).</summary>
        public double Radius;

        /// <summary>Crater inner (flat bottom) radius as a chord distance on the unit sphere.</summary>
        public double Inner;

        /// <summary>Maximum depth in meters.</summary>
        public double Depth;
    }

    /// <summary>
    /// Immutable snapshot of all holes carved on one planet. Published atomically and read from
    /// terrain-generation worker threads through the modifier, so it must never be mutated after creation.
    /// </summary>
    public sealed class DigSnapshot
    {
        public readonly string PlanetName;
        public readonly double PlanetRadius;

        /// <summary>Sea level of the planet (same datum as the terrain height), in meters.</summary>
        public readonly double SeaLevel;

        /// <summary>Whether the planet has water (pits below sea level become water-filled).</summary>
        public readonly bool HasWater;

        public readonly DigOperation[] Operations;
        public readonly DigTunnel[] Tunnels;
        public readonly int Version;

        public DigSnapshot(string planetName, double planetRadius, double seaLevel, bool hasWater,
            DigOperation[] operations, int version, DigTunnel[] tunnels = null)
        {
            this.PlanetName = planetName ?? string.Empty;
            this.PlanetRadius = planetRadius;
            this.SeaLevel = seaLevel;
            this.HasWater = hasWater;
            this.Operations = operations ?? new DigOperation[0];
            this.Tunnels = tunnels ?? Array.Empty<DigTunnel>();
            this.Version = version;
        }

        public double GroundAt(Vector3d surfacePosition, double terrainHeight)
        {
            foreach (var tunnel in Tunnels)
            {
                double ground;
                if (tunnel.TryHeight(surfacePosition, PlanetRadius, terrainHeight, out ground)) return ground;
            }
            return terrainHeight;
        }

        /// <summary>
        /// Returns how many meters should be removed from the terrain height at the specified
        /// normalized surface position (0 = untouched).
        /// </summary>
        public double DepthAt(Vector3d normalizedPosition)
        {
            DigOperation[] ops = this.Operations;
            double best = 0.0;
            for (int i = 0; i < ops.Length; i++)
            {
                DigOperation op = ops[i];
                double chordSq = (normalizedPosition - op.Direction).sqrMagnitude;
                double outerSq = op.Radius * op.Radius;
                if (chordSq >= outerSq)
                {
                    continue;
                }

                double chord = Math.Sqrt(chordSq);
                double t;
                if (chord <= op.Inner)
                {
                    t = 1.0;
                }
                else
                {
                    double span = op.Radius - op.Inner;
                    t = span <= 1e-12 ? 0.0 : 1.0 - (chord - op.Inner) / span;
                }

                if (t <= 0.0)
                {
                    continue;
                }

                double smooth = t * t * (3.0 - 2.0 * t);
                double depth = op.Depth * smooth;
                if (depth > best)
                {
                    best = depth;
                }
            }

            return best;
        }

        /// <summary>
        /// True if the specified normalized surface position lies inside (or very close to) any crater.
        /// </summary>
        public bool Intersects(Vector3d normalizedPosition, double slackUnitChord)
        {
            DigOperation[] ops = this.Operations;
            for (int i = 0; i < ops.Length; i++)
            {
                DigOperation op = ops[i];
                double reach = op.Radius + slackUnitChord;
                if ((normalizedPosition - op.Direction).sqrMagnitude < reach * reach)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Per-planet terrain edits. DigPersistence serializes each published snapshot.
    /// </summary>
    public static class DigState
    {
        private static readonly object Sync = new object();
        private static readonly Dictionary<string, DigSnapshot> Snapshots = new Dictionary<string, DigSnapshot>();
        private static readonly Dictionary<string, PlanetEnvironment> Environments = new Dictionary<string, PlanetEnvironment>();
        private static int _nextVersion = 1;

        /// <summary>
        /// When true (default), a dig on a planet with water keeps the pit floor just above sea level,
        /// so a shallow dig produces a dry crater instead of a water-filled hole down to the seabed.
        /// Read from terrain-generation worker threads, so it is volatile.
        /// </summary>
        public static volatile bool ClampAboveSeaLevel = true;

        /// <summary>Distance above sea level that a clamped pit floor is kept at, in meters.</summary>
        public const double DryMarginMeters = 0.5;

        private sealed class PlanetEnvironment
        {
            public double Radius;
            public double SeaLevel;
            public bool HasWater;
        }

        /// <summary>
        /// Records the planet's environment (radius / sea level / water), which the snapshots use for
        /// the sea-level clamp. Must be called before loading a save and before the first dig.
        /// </summary>
        public static void SetPlanetEnvironment(string planetName, double planetRadius, double seaLevel, bool hasWater)
        {
            if (string.IsNullOrEmpty(planetName) || planetRadius <= 0.0)
            {
                return;
            }

            lock (Sync)
            {
                PlanetEnvironment environment;
                if (!Environments.TryGetValue(planetName, out environment))
                {
                    environment = new PlanetEnvironment();
                    Environments[planetName] = environment;
                }

                environment.Radius = planetRadius;
                environment.SeaLevel = seaLevel;
                environment.HasWater = hasWater;
                // The save may have loaded this planet before its terrain was initialized.
                DigSnapshot existing;
                if (Snapshots.TryGetValue(planetName, out existing) &&
                    (existing.SeaLevel != seaLevel || existing.HasWater != hasWater))
                {
                    Snapshots[planetName] = CreateSnapshot(planetName, planetRadius, existing.Operations,
                        _nextVersion++, existing.Tunnels);
                }
            }
        }

        /// <summary>Raised on the main thread after a snapshot is published.</summary>
        public static event Action<DigSnapshot> Changed;

        public static DigSnapshot GetSnapshot(string planetName)
        {
            if (string.IsNullOrEmpty(planetName))
            {
                return null;
            }

            lock (Sync)
            {
                DigSnapshot snapshot;
                return Snapshots.TryGetValue(planetName, out snapshot) ? snapshot : null;
            }
        }

        public static void AddHole(string planetName, double planetRadius, Vector3d surfaceDirection,
            double radiusMeters, double depthMeters, double flatBottomFraction = 0.35)
        {
            if (string.IsNullOrEmpty(planetName) || planetRadius <= 0.0)
            {
                Debug.LogError("[DigDemo] AddHole called with invalid planet info");
                return;
            }

            DigSnapshot snapshot;
            lock (Sync)
            {
                Vector3d direction = surfaceDirection.normalized;
                double radiusUnit = Math.Max(radiusMeters, 0.01) / planetRadius;
                double flat = Mathf.Clamp01((float)flatBottomFraction);
                DigOperation op = new DigOperation
                {
                    Direction = direction,
                    Radius = radiusUnit,
                    Inner = radiusUnit * flat,
                    Depth = Math.Max(depthMeters, 0.01)
                };

                DigSnapshot old;
                Snapshots.TryGetValue(planetName, out old);
                DigOperation[] ops = new DigOperation[(old == null ? 0 : old.Operations.Length) + 1];
                if (old != null)
                {
                    Array.Copy(old.Operations, ops, old.Operations.Length);
                }

                ops[ops.Length - 1] = op;
                snapshot = CreateSnapshot(planetName, planetRadius, ops, _nextVersion++, old?.Tunnels);
                Snapshots[planetName] = snapshot;
            }

            Action<DigSnapshot> handler = Changed;
            if (handler != null)
            {
                handler(snapshot);
            }
        }

        public static void Clear(string planetName)
        {
            if (string.IsNullOrEmpty(planetName))
            {
                return;
            }

            DigSnapshot snapshot = null;
            lock (Sync)
            {
                DigSnapshot old;
                if (Snapshots.TryGetValue(planetName, out old))
                {
                    snapshot = CreateSnapshot(planetName, old.PlanetRadius, new DigOperation[0], _nextVersion++, old.Tunnels);
                    Snapshots[planetName] = snapshot;
                }
            }

            if (snapshot != null)
            {
                Action<DigSnapshot> handler = Changed;
                if (handler != null)
                {
                    handler(snapshot);
                }
            }
        }

        internal static void SetTunnels(string planetName, double radius, DigTunnel[] tunnels)
        {
            DigSnapshot snapshot;
            lock (Sync)
            {
                DigSnapshot old;
                Snapshots.TryGetValue(planetName, out old);
                snapshot = CreateSnapshot(planetName, radius, old?.Operations, _nextVersion++, tunnels);
                Snapshots[planetName] = snapshot;
            }
            Changed?.Invoke(snapshot);
        }

        public static int GetVersion(string planetName)
        {
            DigSnapshot snapshot = GetSnapshot(planetName);
            return snapshot == null ? 0 : snapshot.Version;
        }

        /// <summary>
        /// Removes every hole on every planet (used when a different save game is loaded).
        /// </summary>
        public static void ClearAll()
        {
            lock (Sync)
            {
                Snapshots.Clear();
                _nextVersion++;
            }
        }

        /// <summary>
        /// Replaces all holes for the specified planet (used when a save game is loaded).
        /// Does not raise <see cref="Changed"/> because the loading code must not trigger a save.
        /// </summary>
        public static void LoadPlanet(string planetName, double planetRadius, IList<DigOperation> operations,
            DigTunnel[] tunnels = null)
        {
            if (string.IsNullOrEmpty(planetName))
            {
                return;
            }

            DigOperation[] ops = operations == null ? new DigOperation[0] : new DigOperation[operations.Count];
            if (operations != null)
            {
                operations.CopyTo(ops, 0);
            }

            lock (Sync)
            {
                Snapshots[planetName] = CreateSnapshot(planetName, planetRadius, ops, _nextVersion++, tunnels);
            }
        }

        private static DigSnapshot CreateSnapshot(string planetName, double planetRadius, DigOperation[] operations, int version,
            DigTunnel[] tunnels = null)
        {
            PlanetEnvironment environment;
            if (!Environments.TryGetValue(planetName, out environment))
            {
                environment = new PlanetEnvironment();
            }

            return new DigSnapshot(planetName, planetRadius, environment.SeaLevel, environment.HasWater, operations, version, tunnels);
        }

        /// <summary>
        /// Returns a snapshot of all planets that currently have holes (used when saving).
        /// </summary>
        public static List<DigSnapshot> GetAllSnapshots()
        {
            lock (Sync)
            {
                return new List<DigSnapshot>(Snapshots.Values);
            }
        }
    }
}


