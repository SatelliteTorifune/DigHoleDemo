using System;
using System.Threading;
using System.Xml.Linq;
using ModApi.Planet;
using ModApi.Planet.Modifiers;
using ModApi.Planet.Modifiers.Attributes;
using ModApi.Planet.Modifiers.VertexData;

namespace DigDemo
{
    /// <summary>
    /// Runtime terrain modifier that subtracts the accumulated holes (see <see cref="DigState"/>)
    /// from the planet height field. Runs in the 'HeightFinal' common pass, after all stock modifiers.
    /// </summary>
    [PlanetModifierInfo("Dig Demo Points", "Carves holes produced by the DigDemo prototype into the planet height field.")]
    [PlanetModifierTypeId("DigDemo.DigPoints")]
    public class DigPointsModifier : VertexDataCommonPassPlanetModifier
    {
        // Diagnostics (written from terrain-generation worker threads, read by the dev console command).
        public static int AppliedVertexCount;
        public static int AppliedHoleCount;
        public static int LastAppliedVersion;

        private string _planetName;

        /// <summary>
        /// Only the common vertex data path is used (a single modifier per planet, not per biome).
        /// </summary>
        public override VertexDataType VertexDataType
        {
            get { return VertexDataType.Common; }
        }

        public override void Initialize(IPlanetData planetData)
        {
            base.Initialize(planetData);
            this._planetName = planetData == null ? string.Empty : planetData.Name;
        }

        public override void GetVertexData(PlanetVertexDataInput input, PlanetVertexData data)
        {
            // Read the live snapshot on every vertex: no cached field, no subscription, so a hole
            // published on the main thread is guaranteed to be visible to the very next generation pass.
            DigSnapshot snapshot = DigState.GetSnapshot(this._planetName);
            if (snapshot == null || snapshot.Operations.Length == 0)
            {
                return;
            }

            double cut = snapshot.DepthAt(input.Position);
            if (cut <= 0.0)
            {
                return;
            }

            // Never allow a dig to carve through the whole planet (safety floor for the prototype).
            double floor = -0.40 * snapshot.PlanetRadius;
            double newHeight = data.Height - cut;

            // Keep dry craters dry: on a planet with water, a dig that starts above sea level is not
            // allowed to go below the water surface (otherwise a shallow dig looks like it was carved
            // straight down to the seabed). The clamp can be disabled in the mod settings.
            if (DigState.ClampAboveSeaLevel && snapshot.HasWater && data.Height > snapshot.SeaLevel)
            {
                double dryFloor = Math.Min(snapshot.SeaLevel + DigState.DryMarginMeters, data.Height);
                if (newHeight < dryFloor)
                {
                    newHeight = dryFloor;
                }
            }

            data.Height = newHeight < floor ? floor : newHeight;

            Interlocked.Increment(ref AppliedVertexCount);
            Interlocked.Exchange(ref LastAppliedVersion, snapshot.Version);
            if (cut > 0.5)
            {
                Interlocked.Exchange(ref AppliedHoleCount, (int)System.Math.Round(cut));
            }
        }

        public override void GetVertexData(PlanetVertexDataInput input, PlanetBiomeVertexData data)
        {
            // Common-only modifier; the biome overload is never used.
        }

        public static string GetDiagnostics()
        {
            return string.Format(
                "version={0} verticesCut={1} lastMaxCut~{2}m",
                Volatile.Read(ref LastAppliedVersion),
                Volatile.Read(ref AppliedVertexCount),
                Volatile.Read(ref AppliedHoleCount));
        }
    }
}
