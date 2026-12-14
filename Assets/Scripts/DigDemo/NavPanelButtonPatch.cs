using System;
using Assets.Scripts.Flight.UI;
using HarmonyLib;
using ModApi.Ui;
using UnityEngine;

namespace DigDemo
{
    /// <summary>
    /// 平平无奇,无趣的公式化patch
    /// </summary>
    [HarmonyPatch(typeof(NavPanelController), "LayoutRebuilt")]
    internal static class NavPanelButtonPatch
    {
        private static void Postfix(NavPanelController __instance)
        {
            try
            {
                IXmlLayout layout = ((IXmlLayoutController)__instance).XmlLayout;
                IXmlElement element = layout == null ? null : layout.GetElementById(DigUI.ButtonId);
                if (element == null)
                {
                    return;
                }

                element.AddOnClickEvent(DigUI.TogglePanel, true);
            }
            catch (Exception ex)
            {
                Debug.LogError("[DigDemo] failed to bind nav panel button: " + ex);
            }
        }
    }
}
