using System;
using System.Linq;
using HarmonyLib;
using Steamworks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace BoplWithFriends;

/// <summary>
/// Solo test harness + in-game UI.
/// - MainMenu overlay: "BWF Players: N" label + cycle button (4 -> 8 -> 16; recreates the
///   lobby if one is open, since Steam capacity is fixed per lobby) + "test" button.
/// - Hotkeys while in menus: F7 cycles MaxPlayers, F8 launches a fake
///   MaxPlayers-player lobby on this single client through the real pipeline.
/// - On-screen toast for mod notices (test guidance, palette expansion, etc).
/// </summary>
public static class TestMode
{
    static Text overlayLabel;
    static GameObject overlayRoot;

    // ----------------------------------------------------------------- on-screen toast

    static GameObject toastRoot;
    static Text toastText;
    static float toastUntil;

    static void EnsureToastRoot()
    {
        if (toastRoot != null)
            return;

        GameObject go = new GameObject("BWF_ToastCanvas", typeof(Canvas), typeof(CanvasGroup));
        UnityEngine.Object.DontDestroyOnLoad(go);
        Canvas canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 30000;

        toastText = MakeLabel(canvas.transform as RectTransform, Vector2.zero, Vector2.one, TextAnchor.MiddleCenter, 34,
            new Color(1f, 0.85f, 0.3f), "", "toast");
        RectTransform rt = toastText.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(0.15f, 0.02f);
        rt.anchorMax = new Vector2(0.85f, 0.09f);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        toastRoot = go;
        toastRoot.SetActive(false);
    }

    public static void Toast(string msg, float seconds = 6f)
    {
        EnsureToastRoot();
        toastText.text = msg;
        toastRoot.SetActive(true);
        toastUntil = Time.realtimeSinceStartup + seconds;
        Bwf.Info($"[toast] {msg}");
    }

    static void UpdateToast()
    {
        if (toastRoot == null)
            return;
        if (toastRoot.activeSelf && Time.realtimeSinceStartup >= toastUntil)
            toastRoot.SetActive(false);
    }

    // ----------------------------------------------------------------- keybinds

    public static void OnUpdate()
    {
        UpdateToast();
        KeyboardProbe();

        var kb = Keyboard.current;
        if (kb == null)
            return; // probe logs the diagnosis
        if (kb.f7Key.wasPressedThisFrame)
            CycleMaxPlayers();
        if (kb.f8Key.wasPressedThisFrame)
            StartFakeGame(Bwf.MaxPlayers);

        // the fake-lobby button is a solo tool: hide it once real players are in the lobby
        if (testButtonRoot != null)
        {
            bool alone = SteamManager.instance == null || SteamManager.instance.connectedPlayers.Count == 0;
            if (testButtonRoot.activeSelf != alone)
                testButtonRoot.SetActive(alone);
        }
    }

    static bool OthersInLobby() => SteamManager.instance != null && SteamManager.instance.connectedPlayers.Count > 0;

    /// <summary>Logs the keyboard state while in menus so F8 failures are diagnosable.</summary>
    static void KeyboardProbe()
    {
        if (!GameSession.inMenus)
            return;
        if (Time.realtimeSinceStartup < nextProbe)
            return;
        nextProbe = Time.realtimeSinceStartup + 1f;

        var kb = Keyboard.current;
        string state = kb == null
            ? "Keyboard.current=NULL"
            : $"current={kb.displayName ?? kb.name} enabled={kb.enabled} anyKey={kb.anyKey.wasPressedThisFrame} devices={UnityEngine.InputSystem.InputSystem.devices.Count(d => d is UnityEngine.InputSystem.Keyboard)}";
        if (state != lastProbeState)
        {
            lastProbeState = state;
            Bwf.Info($"keyboard probe: {state}");
        }
    }

    static float nextProbe;
    static string lastProbeState = "";

    public static void CycleMaxPlayers()
    {
        if (OthersInLobby())
        {
            Toast("BWF: change the player count before friends join (it recreates the lobby)", 5f);
            return;
        }
        int[] options = { 4, 8, 16 };
        int idx = Array.IndexOf(options, Bwf.ConfiguredMaxPlayers);
        if (idx < 0)
            idx = 0;
        SetMaxPlayers(options[(idx + 1) % options.Length]);
    }

    public static void SetMaxPlayers(int players)
    {
        players = Math.Clamp(players, 2, ModInfo.HARD_MAX_PLAYERS);
        Bwf.MaxPlayersConfig.Value = players;
        Bwf.Info($"MaxPlayers set to {players}");
        Toast($"MaxPlayers set to {players}", 3f);
        if (Bwf.MaxPlayers > 4)
            Plugin.RaiseCaps();

        // Steam lobby capacity is fixed at creation: recreate the lobby if one is open.
        SteamManager sm = SteamManager.instance;
        if (sm != null && sm.currentLobby.Id != 0)
        {
            sm.LeaveLobby();
            Bwf.Info("recreated lobby with new capacity");
            Toast($"lobby recreated, capacity {players}");
        }
        RefreshOverlayLabel();
    }

    // ----------------------------------------------------------------- fake lobby

    /// <summary>Run a <paramref name="players"/>-player match entirely on this client.</summary>
    public static void StartFakeGame(int players)
    {
        try
        {
            players = Math.Clamp(players, 2, ModInfo.HARD_MAX_PLAYERS);
            if (OthersInLobby())
            {
                Toast("BWF test is solo-only: other players are in your lobby");
                return;
            }
            if (!GameSession.inMenus)
            {
                Toast("BWF test: start a fake match from the menus");
                return;
            }
            var selfRef = (CharacterSelectHandler_online)Bwf.Get(typeof(CharacterSelectHandler_online), "selfRef");
            if (selfRef == null)
            {
                Toast("BWF test: go ONLINE (online play -> wait until you see your slime + Ready button), then press F8 again");
                return;
            }

            SteamManager sm = SteamManager.instance;
            NamedSpriteList icons = sm.abilityIcons;
            // ability index 0 doubles as the protocol's "empty slot" sentinel; start at 1
            int icon = -1;
            for (int i = 1; i < icons.sprites.Count && icon < 0; i++)
            {
                if (icons.sprites[i].sprite != null && icons.sprites[i].associatedGameObject != null)
                    icon = i;
            }
            if (icon < 0)
            {
                Bwf.Warn("no ability sprite with index >= 1 available; aborting fake lobby");
                Toast("BWF test: no ability icons found", 6f);
                return;
            }

            int teamPalette = CountTeamPalette();
            int colorPalette = CountColorPalette();

            var sp = default(StartRequestPacket);
            sp.seqNum = 1;
            sp.seed = (uint)Environment.TickCount;
            sp.frameBufferSize = 8;
            sp.isDemoMask = byte.MaxValue;
            sp.nrOfAbilites = (byte)Settings.Get().NumberOfAbilities;
            sp.currentLevel = GameSession.CurrentLevel();
            sp.nrOfPlayers = (byte)players;
            sp.p1_id = SteamClient.SteamId.Value;
            sp.p1_color = 1;
            sp.p1_team = 0;
            sp.p1_ability1 = (byte)icon;
            sp.p1_ability2 = (byte)icon;
            sp.p1_ability3 = (byte)icon;

            Bwf.ResetExtras();
            Bwf.ResetExtraInputQueues();
            for (int slot = 2; slot <= players; slot++)
            {
                Bwf.Extras[slot] = new Bwf.ExtraPlayer
                {
                    Slot = slot,
                    SteamId = 0xF0 + (ulong)slot,
                    Color = (slot - 1) % colorPalette,
                    Team = (slot - 1) % teamPalette,
                    Ab1 = (byte)icon,
                    Ab2 = (byte)icon,
                    Ab3 = (byte)icon,
                };
            }
            Bwf.FakeTestMode = true;

            // The vanilla scene-reload path (LoadPreviousChoices -> CharSelectClickToJoin) reads
            // our fake local player's input device. Give the local player a keyboard+mouse device
            // so LoadPlayerChoice takes the keyboard branch instead of reading a null device.
            var lpi = (PlayerInit)Bwf.Get(typeof(CharacterSelectHandler_online), "localPlayerInit");
            lpi.usesKeyboardMouse = true;
            lpi.inputDevice = Keyboard.current;
            lpi.keybindOverride = null;
            Bwf.Set(typeof(CharacterSelectHandler_online), "localPlayerInit", lpi);

            SteamManager.startParameters = sp;
            Bwf.Info($"FAKE LOBBY: {players} players (icon {icon}, teamPalette {teamPalette}, colorPalette {colorPalette})");
            Toast($"BWF test: {players} players staged. On the ability screen: pick your abilities, press START (jump) to begin the round", 12f);

            CharacterSelectHandler_online.ForceStartGame();
        }
        catch (Exception e)
        {
            Bwf.Error($"fake lobby failed: {e}");
            Toast($"BWF test failed — check the BepInEx log", 8f);
        }
    }

    static int CountTeamPalette()
    {
        foreach (TeamColors tc in Resources.FindObjectsOfTypeAll(typeof(TeamColors)).Cast<TeamColors>())
            if (tc.teamColors != null && tc.teamColors.Length > 0)
                return tc.teamColors.Length;
        return 4;
    }

    static int CountColorPalette()
    {
        foreach (PlayerColors pc in Resources.FindObjectsOfTypeAll(typeof(PlayerColors)).Cast<PlayerColors>())
            if (pc.playerColors != null && pc.playerColors.Length > 0)
                return pc.playerColors.Length;
        return 4;
    }

    public static void RefreshOverlayLabel()
    {
        if (overlayLabel != null)
            overlayLabel.text = $"BWF Players: {Bwf.ConfiguredMaxPlayers}";
    }

    static Text MakeLabel(RectTransform parent, Vector2 anchorMin, Vector2 anchorMax, TextAnchor align, int size, Color color, string text, string suffix)
        {
        GameObject go = new GameObject($"BWF_Label_{suffix}", typeof(RectTransform), typeof(Text));
        RectTransform rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, worldPositionStays: false);
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        Text t = go.GetComponent<Text>();
        t.alignment = align;
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")
                 ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
        t.fontSize = size;
        t.color = color;
        t.text = text;
        return t;
        }

    static void MakeLabelChild(RectTransform parent, string suffix, int fontSize)
    {
        MakeLabel(parent, Vector2.zero, Vector2.one, TextAnchor.MiddleCenter, fontSize, Color.white, suffix, suffix);
    }

    // ----------------------------------------------------------------- char-select test button

    static GameObject testButtonRoot;

    [HarmonyPatch(typeof(CharacterSelectHandler_online), "Awake")]
    static class CharSelect_TestButton_Patch
    {
        static void Postfix(CharacterSelectHandler_online __instance)
        {
            if (Bwf.MaxPlayers <= 4)
                return;

            // Unity null-check: the previous scene's button is destroyed on scene change
            if (testButtonRoot != null)
                return;

            try
            {
                Canvas canvas = __instance.transform.root.GetComponentInChildren<Canvas>();
                Transform parent = canvas != null ? canvas.transform : __instance.transform.parent;

                GameObject go = new GameObject("BWF_TestButton_CharSelect", typeof(RectTransform), typeof(Image), typeof(Button));
                RectTransform rt = go.GetComponent<RectTransform>();
                rt.SetParent(parent, worldPositionStays: false);
                rt.anchorMin = new Vector2(0.43f, 0.01f);
                rt.anchorMax = new Vector2(0.57f, 0.055f);
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                go.GetComponent<Image>().color = new Color(0.6f, 0.3f, 0.35f, 0.9f);
                go.GetComponent<Button>().onClick.AddListener(() => StartFakeGame(Bwf.MaxPlayers));
                MakeLabel(rt, Vector2.zero, Vector2.one, TextAnchor.MiddleCenter, 30,
                    Color.white, $"BWF TEST ({Bwf.MaxPlayers})", "charselect");

                testButtonRoot = go;
                Bwf.Info("char-select test button created");
            }
            catch (Exception e)
            {
                Bwf.Error($"char-select test button failed: {e}");
            }
        }
    }

    // ----------------------------------------------------------------- main menu UI

    [HarmonyPatch(typeof(MainMenu), "Start")]
    static class MainMenu_Start_Overlay_Patch
    {
        static void Postfix(MainMenu __instance)
        {
            // Always show the overlay — the cycle button is how you pick 4/8/16 in the
            // first place (skipping at 4 made the UI impossible to reach from vanilla).
            try
            {
                // Unity null-check: destroyed overlays from the previous scene are == null
                if (overlayRoot != null)
                {
                    RefreshOverlayLabel();
                    return; // a live overlay already exists — never stack duplicates
                }
                BuildOverlay(__instance);
                RefreshOverlayLabel();
            }
            catch (Exception e)
            {
                Bwf.Error($"overlay build failed: {e}");
            }
        }

        static void BuildOverlay(MainMenu menu)
        {
            // Own screen-space canvas: MainMenu's own rect is a small column, which squashed
            // the overlay under the ONLINE button. Lives in the scene (rebuilt per MainMenu).
            GameObject canvasGo = new GameObject("BWF_OverlayCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            // scene-root object (not nested: a nested Canvas ignores its own render mode/scaler)
            Canvas canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 29000;
            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            GameObject overlay = new GameObject("BWF_Overlay", typeof(RectTransform), typeof(CanvasGroup));
            RectTransform rt = overlay.GetComponent<RectTransform>();
            rt.SetParent(canvasGo.transform, worldPositionStays: false);
            // top-left, under the Steam avatar square
            rt.anchorMin = new Vector2(0.012f, 0.80f);
            rt.anchorMax = new Vector2(0.20f, 0.915f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            overlayLabel = MakeLabel(rt, new Vector2(0f, 0.55f), Vector2.one, TextAnchor.MiddleLeft, 34,
                new Color(0.35f, 0.8f, 1f), $"BWF Players: {Bwf.ConfiguredMaxPlayers}", "label");

            GameObject btnGo = new GameObject("BWF_CycleButton", typeof(RectTransform), typeof(Image), typeof(Button));
            RectTransform btnRect = btnGo.GetComponent<RectTransform>();
            btnRect.SetParent(rt, worldPositionStays: false);
            btnRect.anchorMin = new Vector2(0f, 0.05f);
            btnRect.anchorMax = new Vector2(0.48f, 0.5f);
            btnRect.offsetMin = Vector2.zero;
            btnRect.offsetMax = Vector2.zero;
            btnGo.GetComponent<Image>().color = new Color(0.15f, 0.4f, 0.6f, 0.85f);
            btnGo.GetComponent<Button>().onClick.AddListener(CycleMaxPlayers);
            MakeLabelChild(btnRect, "cycle", 26);

            GameObject testGo = new GameObject("BWF_TestButton", typeof(RectTransform), typeof(Image), typeof(Button));
            RectTransform testRect = testGo.GetComponent<RectTransform>();
            testRect.SetParent(rt, worldPositionStays: false);
            testRect.anchorMin = new Vector2(0.52f, 0.05f);
            testRect.anchorMax = new Vector2(1f, 0.5f);
            testRect.offsetMin = Vector2.zero;
            testRect.offsetMax = Vector2.zero;
            testGo.GetComponent<Image>().color = new Color(0.6f, 0.3f, 0.35f, 0.85f);
            testGo.GetComponent<Button>().onClick.AddListener(() =>
            {
                if (GameSession.inMenus)
                    StartFakeGame(Bwf.MaxPlayers);
            });
            MakeLabelChild(testRect, "test", 26);

            overlayRoot = canvasGo;
            Bwf.Info("MainMenu overlay built (cycle MaxPlayers / test fake lobby)");
        }
    }
}
