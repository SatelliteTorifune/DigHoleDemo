using System;
using System.Linq;
using System.Xml.Linq;
using Assets.Scripts;
using ModApi.GameLoop;
using ModApi.Ui;
using ModApi.Ui.Inspector;
using UnityEngine;
using Game = ModApi.Common.Game;
using Locale = ModApi.Locale;

namespace DigDemo
{
    /// <summary>
    /// In-flight UI for the dig prototype, modeled after Droodism's UI:
    ///  - a button injected into the flight NavPanel (stock flight UI XML),
    ///  - an inspector panel with live values and action buttons.
    /// All user-visible text is localized (see Assets/Content/Languages/*.xml).
    /// </summary>
    public class DigUI:MonoBehaviourBase
    {

        public DigUI Instance;
        
        public const string ButtonId = "toggle-digdemo-panel";

        private static IInspectorPanel _panel;


        private void Awake()
        {
            Instance = this;
            Initialize();
        }
        

        static void Initialize()
        {
            
            Game.Instance.UserInterface.AddBuildUserInterfaceXmlAction(UserInterfaceIds.Flight.NavPanel, OnBuildNavPanel);
            Game.Instance.SceneManager.SceneLoading += (sender, args) => _panel = null;
            Debug.Log("[DigDemo] UI initialized (nav panel button id: " + ButtonId + ").");
        }

        /// <summary>
        /// Injects an extra button next to the stock flight inspector button.
        /// The click handler is bound by <see cref="NavPanelButtonPatch"/> after the layout is built.
        /// </summary>
        private static void OnBuildNavPanel(BuildUserInterfaceXmlRequest request)
        {
            try
            {
                XNamespace ns = XmlLayoutConstants.XmlNamespace;
                XElement inspectorButton = request.XmlDocument
                    .Descendants(ns + "ContentButton")
                    .FirstOrDefault(x => (string)x.Attribute("id") == "toggle-flight-inspector");

                if (inspectorButton == null || inspectorButton.Parent == null)
                {
                    Debug.LogWarning("[DigDemo] could not find the stock flight inspector button; nav button not added.");
                    return;
                }

                inspectorButton.Parent.Add(
                    new XElement(
                        ns + "ContentButton",
                        new XAttribute("id", ButtonId),
                        new XAttribute("class", "panel-button audio-btn-click"),
                        new XAttribute("tooltip", Locale.GetString("DigDemo.UI.NavTooltip")),
                        new XAttribute("name", "NavPanel.ToggleDigDemoPanel"),
                        new XElement(
                            ns + "Image",
                            new XAttribute("class", "panel-button-icon"),
                            new XAttribute("sprite", "Ui/Sprites/Flight/IconCameraPlanetAligned"))));
            }
            catch (Exception ex)
            {
                Debug.LogError("[DigDemo] failed to add nav panel button: " + ex);
            }
        }

        public static void TogglePanel()
        {
            try
            {
                if (_panel != null)
                {
                    _panel.Visible = !_panel.Visible;
                    return;
                }

                _panel = CreatePanel();
                _panel.Visible = true;
            }
            catch (Exception ex)
            {
                Debug.LogError("[DigDemo] failed to toggle UI panel: " + ex);
                _panel = null;
                try
                {
                    _panel = CreatePanel();
                    _panel.Visible = true;
                }
                catch (Exception createEx)
                {
                    Debug.LogError("[DigDemo] failed to create UI panel: " + createEx);
                    _panel = null;
                }
            }
        }

        static void ClosePanel(IInspectorPanel panel)
        {
            try
            {
                if (panel != null)
                {
                    panel.Visible = false;
                }
            }
            catch (Exception)
            {
                panel = null;
            }
        }

        private static InspectorModel CreateModel()
        {
            string title = Locale.GetString("DigDemo.UI.Title");
            var model = new InspectorModel(title, title);
            model.Add(new TextModel(Locale.GetString("DigDemo.UI.Label.LastAction"), DigDemoController.UiLastStatus,
                item => item.Tooltip = DigDemoController.LastStatus));

            var dig = model.AddGroup(new GroupModel(Locale.GetString("DigDemo.UI.Group.Dig")));
            dig.Add(new NumericInputModel(Locale.GetString("DigDemo.UI.Label.RadiusInput"), GetRadius, SetRadius, 0.1, 1500.0));
            dig.Add(new NumericInputModel(Locale.GetString("DigDemo.UI.Label.DepthInput"), GetDepth, SetDepth, 0.1, 500.0));
            dig.Add(new TextButtonModel(Locale.GetString("DigDemo.UI.Button.DigCustom"), _ => DigDemoController.DigCustom()));

            var tunnels = model.AddGroup(new GroupModel(Locale.GetString("DigDemo.Tunnel.Group")));
            var settings = tunnels.Add(new GroupModel(Locale.GetString("DigDemo.Tunnel.Settings")) { Collapsed = true });
            settings.Add(new NumericInputModel(Locale.GetString("DigDemo.Tunnel.Radius"),
                () => DigDemoController.BoreRadius, x => DigDemoController.BoreRadius = x, 2, 40));
            settings.Add(new NumericInputModel(Locale.GetString("DigDemo.Tunnel.Stroke"),
                () => DigDemoController.BoreStroke, x => DigDemoController.BoreStroke = x, 2, 40));
            settings.Add(new NumericInputModel(Locale.GetString("DigDemo.Tunnel.Pitch"),
                () => DigDemoController.BorePitch, x => DigDemoController.BorePitch = x, -DigTunnel.MaxPitch, DigTunnel.MaxPitch));
            tunnels.Add(new TextModel(Locale.GetString("DigDemo.Tunnel.Aim"), DigDemoController.UiBoreAim));
            tunnels.Add(new TextButtonModel(Locale.GetString("DigDemo.Tunnel.Build"), _ => DigDemoController.CreateTunnel()));
            // Keep the advance button in place when the first stroke reveals these rows.
            tunnels.Add(new TextModel(Locale.GetString("DigDemo.Tunnel.Progress"), DigDemoController.UiBoreProgress)
                { DetermineVisibility = DigDemoController.UiHasBore });
            tunnels.Add(new TextButtonModel(Locale.GetString("DigDemo.Tunnel.Undo"), _ => DigDemoController.UndoTunnel())
                { DetermineVisibility = DigDemoController.UiHasBore });

            var tools = model.AddGroup(new GroupModel(Locale.GetString("DigDemo.UI.Group.Tools")) { Collapsed = true });
            tools.Add(new TextModel(Locale.GetString("DigDemo.UI.Label.Planet"), DigDemoController.UiPlanetName));
            tools.Add(new TextModel(Locale.GetString("DigDemo.UI.Label.TerrainHere"), DigDemoController.UiTerrainHeightHere));
            tools.Add(new TextModel(Locale.GetString("DigDemo.UI.Label.MaxDryDepth"), DigDemoController.UiMaxDryDepth));
            tools.Add(new TextModel(Locale.GetString("DigDemo.UI.Label.DryPit"), DigDemoController.UiDryPitMode));
            tools.Add(new TextModel(Locale.GetString("DigDemo.UI.Label.MeshRange"), DigDemoController.UiMeshHeightRange));
            tools.Add(new TextModel(Locale.GetString("DigDemo.UI.Label.Holes"), () => DigDemoController.UiHoleCount().ToString()));
            tools.Add(new TextButtonModel(Locale.GetString("DigDemo.UI.Button.Verify"), _ => DigDemoController.DigVerify()));
            tools.Add(new TextButtonModel(Locale.GetString("DigDemo.UI.Button.Save"), _ => DigDemoController.SaveDigData()));
            tools.Add(new TextButtonModel(Locale.GetString("DigDemo.UI.Button.Reset"), _ => DigDemoController.ResetDig()));
            return model;
        }

        private static IInspectorPanel CreatePanel()
        {
            IInspectorPanel panel = Game.Instance.UserInterface.CreateInspectorPanel(
                CreateModel(),
                new InspectorPanelCreationInfo
                {
                    PanelWidth = 400,
                    Resizable = true,
                    CanClose = true,
                    CanPin = true
                });

            panel.CloseButtonClicked += p => p.Visible = false;
            panel.Closed+=ClosePanel;
            return panel;
        }

        private static double GetRadius()
        {
            try
            {
               return ModSettings.Instance.DigRadius.Value;
            }
            catch (Exception)
            {
                return 120.0;
            }
        }

        private static void SetRadius(double value)
        {
            try
            {
                ModSettings.Instance.DigRadius.Value = (float)value;
                
            }
            catch (Exception)
            {
                // Settings are optional; ignore.
            }
        }

        private static double GetDepth()
        {
            try
            {
                return ModSettings.Instance.DigDepth.Value;
            }
            catch (Exception)
            {
                return 60.0;
            }
        }

        private static void SetDepth(double value)
        {
            try
            {
                ModSettings.Instance.DigDepth.Value = (float)value;
            }
            catch (Exception)
            {
                // Settings are optional; ignore.
            }
        }
    }
    
   
}
