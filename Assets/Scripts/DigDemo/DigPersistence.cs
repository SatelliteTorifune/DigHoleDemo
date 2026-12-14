using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
using ModApi.Common;
using UnityEngine;

namespace DigDemo
{
    /// <summary>
    /// Persists carved holes inside the current game-state directory (a sibling file of
    /// FlightState.xml), so the game's own tag copying (Active -> PreFlight/QuickSave) and the
    /// save-game folder carry the data. The celestial database is never touched, so no content
    /// hash / planetary system references are affected.
    ///
    /// Loading happens before the planet's TerrainGenerator is created, so the holes are part of
    /// the very first terrain generation pass when a save is loaded.
    /// </summary>
    public static class DigPersistence
    {
        private const string FileName = "DigDemo-DigData.xml";
        private const int FileVersion = 3;
        private static XElement _legacyRoads;

        private static readonly object IoLock = new object();
        private static string _loadedRootPath;
        private static readonly WeakReference LoadedState = new WeakReference(null);
        private static bool _readFailed;
        private static bool _dirty;
        private static bool _initialized;
        private static bool _loading;

        public static void Initialize()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            DigState.Changed += OnDigStateChanged;
            Application.quitting += OnApplicationQuitting;
            DigPersistenceRunner.Ensure();

            var game = Game.Instance;
            if (game != null && game.SceneManager != null)
            {
                game.SceneManager.SceneUnloading += (sender, args) => SaveIfPending(true);
            }

            Debug.Log("[DigDemo] persistence initialized (file: " + FileName + " in the game state directory).");
        }

        /// <summary>
        /// Returns the current game-state tag directory (e.g. .../UserData/GameStates/{id}/Active).
        /// </summary>
        public static string GetCurrentRootPath()
        {
            return GetCurrentRootPath(out _);
        }

        private static string GetCurrentRootPath(out object state)
        {
            state = null;
            try
            {
                var current = Assets.Scripts.Game.Instance.GameState;
                state = current;
                return current?.RootPath;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Loads the holes for the current save game if the active game state changed.
        /// QuickLoad replaces the state object while reusing the Active directory.
        /// </summary>
        public static void EnsureLoaded()
        {
            if (!_initialized)
            {
                Initialize();
            }

            string rootPath = GetCurrentRootPath(out object state);
            EnsureLoaded(rootPath, state);
        }

        private static bool IsCurrent(string rootPath, object state)
        {
            return state != null && ReferenceEquals(LoadedState.Target, state) && !string.IsNullOrEmpty(rootPath)
                && string.Equals(rootPath, _loadedRootPath, StringComparison.OrdinalIgnoreCase);
        }

        internal static void EnsureLoaded(string rootPath, object state)
        {
            if (state == null || string.IsNullOrEmpty(rootPath) || IsCurrent(rootPath, state)) return;
            LoadedState.Target = state;
            Load(rootPath);
        }

        public static void MarkDirty()
        {
            _dirty = true;
        }

        /// <summary>
        /// Saves when there are unsaved changes. Called every frame by <see cref="DigPersistenceRunner"/>
        /// (with throttling) and on scene unload / application quit (forced).
        /// </summary>
        public static void SaveIfPending(bool force)
        {
            if (!_dirty)
            {
                return;
            }

            SaveNow();
        }

        public static void SaveNow()
        {
            TrySave();
        }

        internal static bool TrySave()
        {
            string rootPath = GetCurrentRootPath(out object state);
            return TrySave(rootPath, state);
        }

        internal static bool TrySave(string rootPath, object state)
        {
            // A scene-unload callback can run after QuickLoad has already copied
            // the new files into Active. Never flush the outgoing state over them.
            if (_readFailed || !IsCurrent(rootPath, state)) return false;
            lock (IoLock)
            {
                try
                {
                    Directory.CreateDirectory(rootPath);
                    XElement root = new XElement("DigDemo", new XAttribute("version", FileVersion));
                    List<DigSnapshot> snapshots = DigState.GetAllSnapshots();
                    int holeCount = 0;
                    int tunnelCount = 0;
                    foreach (DigSnapshot snapshot in snapshots)
                    {
                        if (snapshot.Operations.Length == 0 && snapshot.Tunnels.Length == 0)
                        {
                            continue;
                        }

                        XElement planet = new XElement(
                            "Planet",
                            new XAttribute("name", snapshot.PlanetName),
                            new XAttribute("radius", snapshot.PlanetRadius));

                        foreach (DigOperation op in snapshot.Operations)
                        {
                            double radiusMeters = op.Radius * snapshot.PlanetRadius;
                            double innerFraction = op.Radius <= 0.0 ? 0.35 : op.Inner / op.Radius;
                            planet.Add(new XElement(
                                "Hole",
                                new XAttribute("x", op.Direction.x),
                                new XAttribute("y", op.Direction.y),
                                new XAttribute("z", op.Direction.z),
                                new XAttribute("radius", radiusMeters),
                                new XAttribute("depth", op.Depth),
                                new XAttribute("inner", innerFraction)));
                            holeCount++;
                        }
                        foreach (DigTunnel tunnel in snapshot.Tunnels)
                        {
                            planet.Add(tunnel.ToXml());
                            tunnelCount++;
                        }

                        root.Add(planet);
                    }

                    string targetPath = Path.Combine(rootPath, FileName);
                    string tempPath = targetPath + ".tmp";
                    if (_legacyRoads != null) root.Add(new XElement(_legacyRoads));
                    new XDocument(root).Save(tempPath);

                    if (File.Exists(targetPath))
                    {
                        File.Replace(tempPath, targetPath, null);
                    }
                    else
                    {
                        File.Move(tempPath, targetPath);
                    }

                    _dirty = false;
                    _loadedRootPath = rootPath;
                    Debug.Log(string.Format(
                        "[DigDemo] SAVED {0} hole(s), {1} tunnel(s) -> {2}", holeCount, tunnelCount, targetPath));
                    return true;
                }
                catch (Exception ex)
                {
                    Debug.LogError("[DigDemo] failed to save dig data: " + ex);
                    return false;
                }
            }
        }

        private static void Load(string rootPath)
        {
            _loading = true;
            _readFailed = false;
            _legacyRoads = null;
            try
            {
                DigState.ClearAll();
                _dirty = false;

                string filePath = Path.Combine(rootPath, FileName);
                if (!File.Exists(filePath))
                {
                    _loadedRootPath = rootPath;
                    Debug.Log("[DigDemo] LOADED no dig data for this save (" + filePath + " missing).");
                    return;
                }

                XDocument document = XDocument.Load(filePath);
                if (document.Root?.Name != "DigDemo" || ((int?)document.Root.Attribute("version") ?? 1) > FileVersion)
                    throw new InvalidDataException("Unsupported dig save format.");
                _legacyRoads = document.Root.Element("LegacyRoads");
                int planets = 0;
                int holes = 0;
                int tunnelCount = 0;

                if (document.Root != null)
                {
                    foreach (XElement planet in document.Root.Elements("Planet"))
                    {
                        string name = (string)planet.Attribute("name");
                        double radius = (double?)planet.Attribute("radius") ?? 0.0;
                        if (string.IsNullOrEmpty(name) || radius <= 0.0)
                        {
                            continue;
                        }

                        List<DigOperation> operations = new List<DigOperation>();
                        foreach (XElement hole in planet.Elements("Hole"))
                        {
                            Vector3d direction = new Vector3d(
                                (double?)hole.Attribute("x") ?? 0.0,
                                (double?)hole.Attribute("y") ?? 0.0,
                                (double?)hole.Attribute("z") ?? 1.0).normalized;
                            double radiusMeters = (double?)hole.Attribute("radius") ?? 0.0;
                            double depth = (double?)hole.Attribute("depth") ?? 0.0;
                            double innerFraction = (double?)hole.Attribute("inner") ?? 0.35;
                            if (radiusMeters <= 0.0 || depth <= 0.0)
                            {
                                continue;
                            }

                            double radiusUnit = radiusMeters / radius;
                            operations.Add(new DigOperation
                            {
                                Direction = direction,
                                Radius = radiusUnit,
                                Inner = radiusUnit * Mathf.Clamp01((float)innerFraction),
                                Depth = depth
                            });
                            holes++;
                        }

                        List<DigTunnel> tunnels = new List<DigTunnel>();
                        foreach (XElement element in planet.Elements("Tunnel"))
                        {
                            try
                            {
                                // Preserve old road coordinates without reintroducing a road
                                // or guessing where its original machine would have cut.
                                if ((int?)element.Attribute("shape") == 1)
                                {
                                    if (_legacyRoads == null) _legacyRoads = new XElement("LegacyRoads");
                                    _legacyRoads.Add(new XElement("Planet", new XAttribute("name", name),
                                        new XAttribute("radius", radius), new XElement(element)));
                                    continue;
                                }
                                DigTunnel tunnel = DigTunnel.FromXml(element, radius);
                                if (tunnel != null) tunnels.Add(tunnel);
                                else
                                {
                                    _readFailed = true;
                                    Debug.LogWarning("[DigDemo] Unsupported tunnel on " + name + ". Keeping original file.");
                                }
                            }
                            catch (Exception ex)
                            {
                                _readFailed = true;
                                Debug.LogWarning("[DigDemo] Ignored malformed tunnel on " + name + ": " + ex.Message);
                            }
                        }
                        tunnelCount += tunnels.Count;
                        DigState.LoadPlanet(name, radius, operations, tunnels.ToArray());
                        planets++;
                    }
                }

                _loadedRootPath = rootPath;
                Debug.Log(string.Format(
                    "[DigDemo] LOADED {0} hole(s), {1} tunnel(s) on {2} planet(s) from {3}",
                    holes, tunnelCount, planets, filePath));
            }
            catch (Exception ex)
            {
                _loadedRootPath = rootPath;
                _readFailed = true;
                Debug.LogError("[DigDemo] failed to load dig data: " + ex);
            }
            finally
            {
                _loading = false;
            }
        }

        private static void OnDigStateChanged(DigSnapshot snapshot)
        {
            if (!_loading)
            {
                _dirty = true;
            }
        }

        private static void OnApplicationQuitting()
        {
            SaveIfPending(true);
        }
    }

    /// <summary>
    /// Small persistent MonoBehaviour that flushes pending dig data once per frame (throttled).
    /// </summary>
    public class DigPersistenceRunner : MonoBehaviour
    {
        private static DigPersistenceRunner _instance;
        private static float _lastSaveTime;

        public static void Ensure()
        {
            if (_instance != null)
            {
                return;
            }

            GameObject gameObject = new GameObject("DigDemoPersistence");
            UnityEngine.Object.DontDestroyOnLoad(gameObject);
            _instance = gameObject.AddComponent<DigPersistenceRunner>();
        }

        private void Update()
        {
            if (Time.realtimeSinceStartup - _lastSaveTime < 1.0f)
            {
                return;
            }

            _lastSaveTime = Time.realtimeSinceStartup;
            DigPersistence.SaveIfPending(false);
        }

        private void OnApplicationQuit()
        {
            DigPersistence.SaveIfPending(true);
        }
    }
}
