using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using ThinkAndFeel.Scone;
using ThinkAndFeel.Scone.Adventure;
using ThinkAndFeel.Scone.AdventurePlayer;
using UnityEngine;

namespace KarinStoryViewer
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BasePlugin
    {
        public const string PluginGuid = "com.karinrpgx.storyviewer";
        public const string PluginName = "KarinStoryViewer";
        public const string PluginVersion = "1.0.0";

        public new static ManualLogSource Log { get; private set; }
        private Harmony _harmony;

        public override void Load()
        {
            Log = base.Log;
            Log.LogInfo($"{PluginName} v{PluginVersion} loading...");

            ClassInjector.RegisterTypeInIl2Cpp<StoryViewerBehaviour>();

            var host = new GameObject("KarinStoryViewerHost");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.hideFlags = HideFlags.HideAndDontSave;
            host.AddComponent<StoryViewerBehaviour>();

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(Patches));

            Log.LogInfo($"{PluginName} loaded! Press F9 in-game to open StoryViewer.");
        }
    }

    internal static class Patches
    {
        // Skip AdventureController.SceneStart when we loaded Adventure.unity directly without SceneChanger
        [HarmonyPatch(typeof(AdventureController), nameof(AdventureController.SceneStart))]
        [HarmonyPrefix]
        private static bool AdventureController_SceneStart_Prefix()
        {
            if (StoryViewerBehaviour.IsUsingDirectAdventureLoad)
            {
                Plugin.Log.LogInfo("[StoryViewer] Skipping default AdventureController.SceneStart (direct load mode).");
                return false;
            }
            return true;
        }

        // Intercept AdventureController.EndScene so scenes launched from StoryViewer return to the viewer cleanly
        [HarmonyPatch(typeof(AdventureController), nameof(AdventureController.EndScene))]
        [HarmonyPrefix]
        private static bool AdventureController_EndScene_Prefix()
        {
            if (StoryViewerBehaviour.IsPlayingFromViewer)
            {
                Plugin.Log.LogInfo("[StoryViewer] Intercepted AdventureController.EndScene -> returning to StoryViewer.");
                StoryViewerBehaviour.Instance?.OnViewerSceneEnded();
                return false;
            }
            return true;
        }

        // Log AdventureController2.Play calls to confirm exact script path format
        [HarmonyPatch(typeof(AdventureController2), nameof(AdventureController2.Play))]
        [HarmonyPrefix]
        private static void AdventureController2_Play_Prefix(string filePath, bool autoFadeFlag)
        {
            Plugin.Log.LogInfo($"[Trace] AdventureController2.Play(filePath='{filePath}', autoFade={autoFadeFlag})");
        }

        // Log AdventureUtil.SetPlayPath to confirm path resolution
        [HarmonyPatch(typeof(AdventureUtil), nameof(AdventureUtil.SetPlayPath))]
        [HarmonyPrefix]
        private static void AdventureUtil_SetPlayPath_Prefix(string path)
        {
            Plugin.Log.LogInfo($"[Trace] AdventureUtil.SetPlayPath(path='{path}')");
        }

        // Automatically extract and cache the Japanese scene title whenever AdventurePlayer loads a script
        [HarmonyPatch(typeof(AdventurePlayerController), nameof(AdventurePlayerController.AddScript))]
        [HarmonyPrefix]
        private static void AdventurePlayerController_AddScript_Prefix(string script)
        {
            try
            {
                if (!string.IsNullOrEmpty(script))
                    StoryViewerBehaviour.Instance?.CaptureTitleFromScript(script);
            }
            catch { }
        }

        // Hook AdventurePlayerView.OpenOptionWindow so the in-game Settings button opens our offline Settings popup
        [HarmonyPatch(typeof(AdventurePlayerView), nameof(AdventurePlayerView.OpenOptionWindow))]
        [HarmonyPrefix]
        private static bool AdventurePlayerView_OpenOptionWindow_Prefix()
        {
            if (StoryViewerBehaviour.IsPlayingFromViewer)
            {
                Plugin.Log.LogInfo("[StoryViewer] Intercepted AdventurePlayerView.OpenOptionWindow -> opening StoryViewer Settings.");
                StoryViewerBehaviour.Instance?.ToggleSettingsPopup();
                return false;
            }
            return true;
        }

        // Block all Adventure click/advance input while StoryViewer or Settings overlay is open
        [HarmonyPatch(typeof(AdventureUtil), nameof(AdventureUtil.IsUserInput))]
        [HarmonyPrefix]
        private static bool AdventureUtil_IsUserInput_Prefix(ref bool __result)
        {
            if (StoryViewerBehaviour.IsOverlayOpen)
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(AdventureUtil), nameof(AdventureUtil.AnyAdvInput))]
        [HarmonyPrefix]
        private static bool AdventureUtil_AnyAdvInput_Prefix(ref bool __result)
        {
            if (StoryViewerBehaviour.IsOverlayOpen)
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(AdventureUtil), nameof(AdventureUtil.AnyAdvSkipInput))]
        [HarmonyPrefix]
        private static bool AdventureUtil_AnyAdvSkipInput_Prefix(ref bool __result)
        {
            if (StoryViewerBehaviour.IsOverlayOpen)
            {
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(AdventureUtil), nameof(AdventureUtil.OnClickBackground))]
        [HarmonyPrefix]
        private static bool AdventureUtil_OnClickBackground_Prefix()
        {
            return !StoryViewerBehaviour.IsOverlayOpen;
        }

        // Prevent fatal error popups from closing the app when launched standalone without DMM Game Player
        [HarmonyPatch(typeof(GManager), nameof(GManager.ErrorPopupTerminate))]
        [HarmonyPrefix]
        private static bool GManager_ErrorPopupTerminate_Prefix(string caption, string message)
        {
            Plugin.Log.LogWarning($"[StoryViewer] Suppressed GManager.ErrorPopupTerminate: [{caption}] {message}");
            if (StoryViewerBehaviour.SuppressFatalErrors)
            {
                StoryViewerBehaviour.Instance?.ToggleWindow();
                return false;
            }
            return true;
        }
    }
}
