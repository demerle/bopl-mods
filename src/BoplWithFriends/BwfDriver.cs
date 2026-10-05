using UnityEngine;
using UnityEngine.SceneManagement;

namespace BoplWithFriends;

/// <summary>
/// Own driver MonoBehaviour. The BepInEx chainloader GameObject's instance callbacks
/// (Update / sceneLoaded) were observed NOT firing in this game, while static Harmony
/// patches and button handlers work fine. Everything that needs per-frame or scene-event
/// callbacks lives here on our own DontDestroyOnLoad object.
/// </summary>
public class BwfDriver : MonoBehaviour
{
    public static BwfDriver Instance { get; private set; }

    private int heartbeatFrames;
    private int heartbeatsLogged;

    public static void Create()
    {
        if (Instance != null)
            return;
        var go = new GameObject("BoplWithFriends_Driver");
        DontDestroyOnLoad(go);
        Instance = go.AddComponent<BwfDriver>();
        Bwf.Info("driver created");
    }

    private void Awake()
    {
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    private void Update()
    {
        heartbeatFrames++;
        if (Time.realtimeSinceStartup >= nextHeartbeat && heartbeatsLogged < 3)
        {
            nextHeartbeat = Time.realtimeSinceStartup + 5f;
            heartbeatsLogged++;
            Bwf.Info($"heartbeat: driver Update running (frames={heartbeatFrames}, inMenus={GameSession.inMenus})");
        }
        TestMode.OnUpdate();
    }

    private float nextHeartbeat;

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        Bwf.Info($"scene loaded: {scene.name} (build index {scene.buildIndex})");

        Plugin.RaiseCaps();
        Plugin.EnsurePalettes();
        Plugin.LogPalettes();
    }
}
