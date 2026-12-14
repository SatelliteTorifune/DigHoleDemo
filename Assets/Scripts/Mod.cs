using System;
using Assets.Packages.DevConsole;
using DigDemo;
using HarmonyLib;
using ModApi.Mods;
using UnityEngine;

namespace Assets.Scripts
{
    /// <summary>
    /// A singleton object representing this mod that is instantiated and initialize when the mod is loaded.
    /// </summary>
    public class Mod : ModApi.Mods.GameMod
    {
        /// <summary>
        /// Prevents a default instance of the <see cref="Mod"/> class from being created.
        /// </summary>
        private Mod() : base()
        {
        }

        /// <summary>
        /// Gets the singleton instance of the mod object.
        /// </summary>
        /// <value>The singleton instance of the mod object.</value>
        public static Mod Instance { get; } = GetModInstance<Mod>();

        public override void OnModLoaded()
        {
            base.OnModLoaded();

            DigDemoController.Initialize();
            
            GameObject digDemo = new GameObject("DigDemo");
            UnityEngine.Object.DontDestroyOnLoad(digDemo);
            digDemo.AddComponent<DigUI>();
            TryApplyHarmonyPatches();
            RegisterCommands();
        }

        private static void TryApplyHarmonyPatches()
        {
            try
            {
                Harmony harmony = new Harmony("DigDemo");
                harmony.PatchAll();
                if (TunnelPortals.Ready) TunnelRuntime.Initialize();
                else Debug.LogError("[DigDemo] Tunnel support unavailable for this game version.");
                Debug.Log("[DigDemo] Harmony patches applied.");
            }
            catch (Exception ex)
            {
                Debug.LogError("[DigDemo] Harmony patch failed: " + ex);
            }
        }

        private void RegisterCommands()
        {
            DevConsoleApi.RegisterCommand("DigCustom", new Action(DigDemoController.DigCustom));
            DevConsoleApi.RegisterCommand("DigTunnel", new Action(DigDemoController.CreateTunnel));
            DevConsoleApi.RegisterCommand("DigTunnelUndo", new Action(DigDemoController.UndoTunnel));
            DevConsoleApi.RegisterCommand("DigReset", new Action(DigDemoController.ResetDig));
            DevConsoleApi.RegisterCommand("DigInfo", new Action(DigDemoController.LogInfo));
            DevConsoleApi.RegisterCommand("DigVerify", new Action(DigDemoController.DigVerify));
            DevConsoleApi.RegisterCommand("DigProbe", new Action(DigDemoController.DigProbe));
            DevConsoleApi.RegisterCommand("DigSave", new Action(DigDemoController.SaveDigData));
            DevConsoleApi.RegisterCommand("DigUI", new Action(DigUI.TogglePanel));
            Debug.Log("[DigDemo] dev console commands registered.");
        }
    }
}
