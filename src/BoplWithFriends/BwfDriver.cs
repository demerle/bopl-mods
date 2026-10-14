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

        // host: (re)publish the mod version into the lobby data every couple of seconds
        if (Time.realtimeSinceStartup >= nextVersionPublish)
        {
            nextVersionPublish = Time.realtimeSinceStartup + 2f;
            SteamManager sm = SteamManager.instance;
            if (sm != null && sm.currentLobby.Id.Value != 0 && sm.currentLobby.IsOwnedBy(Steamworks.SteamClient.SteamId))
                CheckLobbyModVersion();
        }
#if BWF_AUTOTEST
        AutoTest.OnFrame();
#endif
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
        CheckLobbyModVersion();
    }

    const string VersionKey = "bwf_version";
    static float nextVersionPublish;

    /// <summary>
    /// Host publishes its mod version in the lobby data; anyone joining a lobby with a different
    /// (or missing) version gets a clear warning instead of a silent hang/desync.
    /// </summary>
    private static void CheckLobbyModVersion()
    {
        try
        {
            SteamManager sm = SteamManager.instance;
            if (sm == null || sm.currentLobby.Id.Value == 0)
                return;
            if (sm.currentLobby.IsOwnedBy(Steamworks.SteamClient.SteamId))
            {
                if (sm.currentLobby.GetData(VersionKey) != ModInfo.PLUGIN_VERSION)
                    sm.currentLobby.SetData(VersionKey, ModInfo.PLUGIN_VERSION);
                return;
            }
            string hostVersion = sm.currentLobby.GetData(VersionKey);
            // empty = host hasn't published yet (or is pre-0.3.0): stay quiet, only flag real mismatches
            if (string.IsNullOrEmpty(hostVersion) || hostVersion == ModInfo.PLUGIN_VERSION)
                return;
            string msg = $"BoplWithFriends version mismatch: host has {hostVersion}, you have {ModInfo.PLUGIN_VERSION}. Everyone needs the same version.";
            Bwf.Warn(msg);
            TestMode.Toast(msg, 15f);
        }
        catch (System.Exception e)
        {
            Bwf.Warn($"lobby version check failed: {e.Message}");
        }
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
