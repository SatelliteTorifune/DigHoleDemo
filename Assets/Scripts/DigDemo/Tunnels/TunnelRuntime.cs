using System;
using System.Collections.Generic;
using ModApi.Common;
using ModApi.Flight.GameView;
using ModApi.Planet;
using UnityEngine;

namespace DigDemo
{
    // A bore lives entirely on the planet's own terrain and physics quads.
    // Juno handles their transforms, materials, floating origin and unloading.
    internal sealed class TunnelRuntime : MonoBehaviour
    {
        private const double LoadDistance = 6000;
        private readonly List<DigTunnel> _live = new List<DigTunnel>();
        private readonly List<DigTunnel> _next = new List<DigTunnel>();
        private readonly List<Vector3d> _observers = new List<Vector3d>();
        private IQuadSphere _sphere;
        private static TunnelRuntime _instance;
        public static bool Ready => _instance != null;
        public static bool HasActive => Ready && _instance._live.Count != 0;

        public static void Initialize()
        {
            if (_instance != null) return;
            GameObject go = new GameObject("DigDemo.Tunnels");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<TunnelRuntime>();
        }

        public static void Synchronize()
        {
            if (_instance != null) _instance.Sync();
        }

        private void Update()
        {
            Sync();
        }

        private void Sync()
        {
            var flight = Game.InFlightScene ? Game.Instance.FlightScene : null;
            IGameView view = flight?.ViewManager?.GameView;
            var planet = view?.PlanetNode;
            IQuadSphere sphere = view?.Planet?.QuadSphere;
            if (sphere == null || sphere.Unloaded || planet == null || flight.CraftNode == null)
            {
                Detach();
                return;
            }
            if (_sphere != sphere)
            {
                Detach();
                _sphere = sphere;
            }

            DigTunnel[] tunnels = DigState.GetSnapshot(planet.PlanetData.Name)?.Tunnels ?? Array.Empty<DigTunnel>();
            if (tunnels.Length == 0 && _live.Count == 0) return;
            _observers.Clear();
            _observers.Add(planet.PlanetVectorToSurfaceVector(flight.CraftNode.Position));
            var craftNodes = flight.FlightState?.CraftNodes;
            if (craftNodes != null)
            {
                foreach (var craft in craftNodes)
                    if (craft != null && craft != flight.CraftNode && craft.Parent == planet && craft.IsPhysicsEnabled)
                        _observers.Add(planet.PlanetVectorToSurfaceVector(craft.Position));
            }
            _next.Clear();
            foreach (var bore in tunnels)
            {
                double range = LoadDistance + bore.Reach + (_live.Contains(bore) ? 500 : 0);
                foreach (var p in _observers)
                {
                    if ((bore.Center - p).sqrMagnitude > range * range) continue;
                    _next.Add(bore);
                    break;
                }
            }
            if (_live.Count == _next.Count)
            {
                int i = 0;
                while (i < _live.Count && _live[i] == _next[i]) i++;
                if (i == _live.Count) return;
            }
            try
            {
                TunnelPortals.Rebuild(sphere, _next);
                _live.Clear();
                _live.AddRange(_next);
            }
            catch
            {
                TunnelPortals.Rebuild(sphere, _live);
                throw;
            }
        }

        private void Detach()
        {
            if (_live.Count > 0) TunnelPortals.Rebuild(null, null);
            _sphere = null;
            _live.Clear();
        }

        private void OnDestroy()
        {
            Detach();
            if (_instance == this) _instance = null;
        }
    }
}
