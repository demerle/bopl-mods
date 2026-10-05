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
/// </summary>
public static class TestMode
{
    static Text overlayLabel;

    // ----------------------------------------------------------------- keybinds

    public static void OnUpdate()
    {
        if (!GameSession.inMenus)
            return;
        var kb = Keyboard.current;
        if (kb == null)
            return;
        if (kb.f7Key.wasPressedThisFrame)
            CycleMaxPlayers();
        if (kb.f8Key.wasPressedThisFrame)
            StartFakeGame(Bwf.MaxPlayers);
    }

    public static void CycleMaxPlayers()
    {
        int[] options = { 4, 8, 16 };
        int idx = Array.IndexOf(options, Bwf.MaxPlayers);
        if (idx < 0)
            idx = 0;
        SetMaxPlayers(options[(idx + 1) % options.Length]);
    }

    public static void SetMaxPlayers(int players)
    {
        players = Math.Clamp(players, 2, ModInfo.HARD_MAX_PLAYERS);
        Bwf.MaxPlayersConfig.Value = players;
        Bwf.Info($"MaxPlayers set to {players}");
        if (Bwf.MaxPlayers > 4)
            Plugin.RaiseCaps();

        // Steam lobby capacity is fixed at creation: recreate the lobby if one is open.
        SteamManager sm = SteamManager.instance;
        if (sm != null && sm.currentLobby.Id != 0)
        {
            sm.LeaveLobby();
            Bwf.Info("recreated lobby with new capacity");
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
            if (!GameSession.inMenus)
            {
                Bwf.Warn("fake lobby: must be in menus");
                return;
            }
            var selfRef = (CharacterSelectHandler_online)Bwf.Get(typeof(CharacterSelectHandler_online), "selfRef");
            if (selfRef == null)
            {
                Bwf.Warn("fake lobby: open the ONLINE character select screen first");
                return;
            }

            SteamManager sm = SteamManager.instance;
            NamedSpriteList icons = sm.abilityIcons;
            int icon = -1;
            for (int i = 0; i < icons.sprites.Count && icon < 0; i++)
            {
                if (icons.sprites[i].sprite != null && icons.sprites[i].associatedGameObject != null)
                    icon = i;
            }
            if (icon < 0)
                icon = 0;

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
            SteamManager.startParameters = sp;
            Bwf.Info($"FAKE LOBBY: {players} players (icon {icon}, teamPalette {teamPalette}, colorPalette {colorPalette})");

            CharacterSelectHandler_online.ForceStartGame();
        }
        catch (Exception e)
        {
            Bwf.Error($"fake lobby failed: {e}");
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
            overlayLabel.text = $"BWF Players: {Bwf.MaxPlayers}";
    }

    // ----------------------------------------------------------------- main menu UI

    [HarmonyPatch(typeof(MainMenu), "Start")]
    static class MainMenu_Start_Overlay_Patch
    {
        static void Postfix(MainMenu __instance)
        {
            if (Bwf.MaxPlayers <= 4)
                return; // vanilla mode: nothing to show

            try
            {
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
            GameObject canvas = menu.gameObject;
            Transform parent = canvas.transform;
            Canvas rc = canvas.GetComponentInChildren<Canvas>();
            if (rc != null)
                parent = rc.transform;

            GameObject overlay = new GameObject("BWF_Overlay", typeof(RectTransform), typeof(CanvasGroup));
            RectTransform rt = overlay.GetComponent<RectTransform>();
            rt.SetParent(parent, worldPositionStays: false);
            rt.anchorMin = new Vector2(0.01f, 0.78f);
            rt.anchorMax = new Vector2(0.3f, 0.92f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            overlayLabel = MakeLabel(rt, Vector2.zero, Vector2.one, TextAnchor.MiddleLeft, 40,
                new Color(0.35f, 0.8f, 1f), $"BWF Players: {Bwf.MaxPlayers}", "label");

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

            Bwf.Info("MainMenu overlay built (cycle MaxPlayers / test fake lobby)");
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
    }
}
