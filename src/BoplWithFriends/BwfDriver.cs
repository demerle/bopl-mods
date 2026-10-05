using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BoplWithFriends;

/// <summary>
/// Per-frame + scene-event driver. Unity's MonoBehaviour callbacks (both the BepInEx
/// chainloader GO's AND our own GameObjects') were observed NOT firing in this game,
/// while static Harmony patches and UI button handlers work fine — so we drive everything
/// from a Harmony postfix on SteamManager.Update (runs every frame) instead.
/// Scene changes are detected both via SceneManager.sceneLoaded (static handler) and by
/// polling the active scene handle every frame.
/// </summary>
public static class BwfDriver
{
    private static int frames;
    private static int heartbeatsLogged;
    private static float nextHeartbeat;
    private static Scene lastScene;
    private static bool sceneHandlerSubscribed;

    public static void Create()
    {
        if (!sceneHandlerSubscribed)
        {
            SceneManager.sceneLoaded += OnSceneLoadedStatic;
            sceneHandlerSubscribed = true;
        }
        lastScene = SceneManager.GetActiveScene();
        Bwf.Info("driver created (Harmony-driven)");
    }

    /// <summary>Runs every frame via SteamManager.Update postfix.</summary>
    public static void OnFrame()
    {
        frames++;
        if (Time.realtimeSinceStartup >= nextHeartbeat && heartbeatsLogged < 3)
        {
            nextHeartbeat = Time.realtimeSinceStartup + 5f;
            heartbeatsLogged++;
            Bwf.Info($"heartbeat: Update postfix running (frames={frames}, inMenus={GameSession.inMenus})");
        }

        // scene-change poll (in case the sceneLoaded event doesn't reach us either)
        Scene current = SceneManager.GetActiveScene();
        if (current.handle != lastScene.handle)
        {
            lastScene = current;
            OnSceneChanged(current);
        }

        TestMode.OnUpdate();
    }

    private static void OnSceneLoadedStatic(Scene scene, LoadSceneMode mode)
    {
        OnSceneChanged(scene);
    }

    private static void OnSceneChanged(Scene scene)
    {
        Bwf.Info($"scene loaded: {scene.name} (build index {scene.buildIndex})");

        Plugin.RaiseCaps();
        Plugin.EnsurePalettes();
        Plugin.LogPalettes();
    }
}

[HarmonyPatch(typeof(SteamManager), "Update")]
static class SteamManager_Update_Driver_Patch
{
    static void Postfix()
    {
        BwfDriver.OnFrame();
    }
}
