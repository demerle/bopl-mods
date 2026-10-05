using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BoplWithFriends;

[BepInPlugin(ModInfo.PLUGIN_GUID, ModInfo.PLUGIN_NAME, ModInfo.PLUGIN_VERSION)]
public class Plugin : BaseUnityPlugin
{
    private static ManualLogSource _log;

    private void Awake()
    {
        _log = Logger;
        Bwf.Log = Logger;

        Bwf.MaxPlayersConfig = Config.Bind(
            "General",
            "MaxPlayers",
            8,
            new ConfigDescription("Maximum number of players in an online lobby (2-16). " +
                                  "All players need this mod; the host's setting is used for the match.",
                new AcceptableValueRange<int>(2, ModInfo.HARD_MAX_PLAYERS)));

        PatchEverythingIndividually();
        RaiseCaps();
        SceneManager.sceneLoaded += OnSceneLoaded;

        Bwf.Info($"{ModInfo.PLUGIN_GUID} {ModInfo.PLUGIN_VERSION} loaded (MaxPlayers={Bwf.MaxPlayers})");
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    /// <summary>
    /// Patch every [HarmonyPatch] class one at a time so a single failure can't disable
    /// the rest of the mod (this exact failure mode masked the lobby-capacity fix).
    /// </summary>
    private static void PatchEverythingIndividually()
    {
        // order matters only for our own sanity; Harmony resolves cross-class patches fine
        var harmony = new Harmony(ModInfo.PLUGIN_GUID);
        var failures = new List<string>();
        Type[] types = typeof(Plugin).Assembly.GetTypes();
        Array.Sort(types, (a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
        foreach (Type type in types)
        {
            if (type.GetCustomAttributes(typeof(HarmonyPatch), inherit: false).Length == 0)
                continue;
            try
            {
                new PatchClassProcessor(harmony, type).Patch();
                Bwf.Info($"patched class {type.Name}");
            }
            catch (Exception e)
            {
                failures.Add($"{type.Name}: {e.Message}");
                Bwf.Error($"patch class {type.Name} FAILED: {e}");
            }
        }
        if (failures.Count > 0)
            Bwf.Warn($"{failures.Count} patch class(es) failed: [{string.Join("; ", failures)}]");
    }

    /// <summary>Swap the hardcoded 4-player constants. Idempotent.</summary>
    internal static void RaiseCaps()
    {
        typeof(Constants).GetField("MAX_PLAYERS")!.SetValue(null, Bwf.MaxPlayers);
        // AchievementHandler indexes killsThisFrame[playerId - 1]
        var killField = AccessTools.Field(typeof(AchievementHandler), "killsThisFrame");
        if (killField.GetValue(null) is int[] a && a.Length < Bwf.MaxPlayers)
            killField.SetValue(null, new int[Bwf.MaxPlayers]);
    }

    private void Update()
    {
        // heartbeat: proves the plugin's MonoBehaviour callbacks actually run
        heartbeatFrames++;
        if (Time.realtimeSinceStartup >= nextHeartbeat && heartbeatsLogged < 3)
        {
            nextHeartbeat = Time.realtimeSinceStartup + 5f;
            heartbeatsLogged++;
            Bwf.Info($"heartbeat: Update running (frames={heartbeatFrames}, inMenus={GameSession.inMenus})");
        }
        TestMode.OnUpdate();
    }

    private int heartbeatFrames;
    private float nextHeartbeat;
    private int heartbeatsLogged;

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        Bwf.Info($"scene loaded: {scene.name} (build index {scene.buildIndex})");

        RaiseCaps();
        EnsurePalettes();
        LogPalettes();
    }

    private static bool palettesLogged;

    private static void LogPalettes()
    {
        if (palettesLogged)
            return;
        palettesLogged = true;

        foreach (TeamColors tc in Resources.FindObjectsOfTypeAll(typeof(TeamColors)).Cast<TeamColors>())
            Bwf.Info($"TeamColors '{tc.name}': {tc.teamColors?.Length ?? 0} entries");

        foreach (PlayerColors pc in Resources.FindObjectsOfTypeAll(typeof(PlayerColors)).Cast<PlayerColors>())
            Bwf.Info($"PlayerColors '{pc.name}': {pc.playerColors?.Length ?? 0} entries");

        foreach (ColorPool cp in Resources.FindObjectsOfTypeAll(typeof(ColorPool)).Cast<ColorPool>())
            Bwf.Info($"ColorPool '{cp.name}': {cp.colors?.Count ?? 0} colors");
    }

    /// <summary>
    /// Make every palette long enough for MaxPlayers entries. Team ids are chosen by cycling
    /// `teamColors.Length` in TeamSelector; CSBox_online/AbilitySelect circles/ready indicators
    /// all index teamColors[team] directly; player slimes use playerColors PlayerColor index;
    /// the offline/PoC path uses ColorPool. Clones the last entry and hue-shifts it.
    /// </summary>
    private static void EnsurePalettes()
    {
        foreach (TeamColors tc in Resources.FindObjectsOfTypeAll(typeof(TeamColors)).Cast<TeamColors>())
        {
            if (tc.teamColors == null || tc.teamColors.Length >= Bwf.MaxPlayers)
                continue;
            int oldLen = tc.teamColors.Length;
            var expanded = new TeamColor[Bwf.MaxPlayers];
            for (int i = 0; i < Bwf.MaxPlayers; i++)
            {
                expanded[i] = tc.teamColors[i % oldLen];
                if (i >= oldLen)
                {
                    TeamColor c = expanded[i];
                    c.fill = ShiftHue(c.fill, i - oldLen);
                    c.border = ShiftHue(c.border, i - oldLen);
                    c.saturated = ShiftHue(c.saturated, i - oldLen);
                    c.team = i;
                    expanded[i] = c;
                }
            }
            tc.teamColors = expanded;
            Bwf.Info($"TeamColors '{tc.name}' expanded {oldLen} -> {expanded.Length}");
        }

        foreach (PlayerColors pc in Resources.FindObjectsOfTypeAll(typeof(PlayerColors)).Cast<PlayerColors>())
        {
            if (pc.playerColors == null || pc.playerColors.Length >= Bwf.MaxPlayers)
                continue;
            int oldLen = pc.playerColors.Length;
            var expanded = new PlayerColor[Bwf.MaxPlayers];
            for (int i = 0; i < Bwf.MaxPlayers; i++)
            {
                PlayerColor c = pc.playerColors[i % oldLen];
                if (i >= oldLen)
                {
                    c.colorIndex = i;
                    if (c.uiMaterial != null)
                        c.uiMaterial = ShiftMaterialHue(c.uiMaterial, i - oldLen);
                    if (c.playerMaterial != null)
                        c.playerMaterial = ShiftMaterialHue(c.playerMaterial, i - oldLen);
                }
                expanded[i] = c;
            }
            pc.playerColors = expanded;
            Bwf.Info($"PlayerColors '{pc.name}' expanded {oldLen} -> {expanded.Length}");
        }

        foreach (ColorPool cp in Resources.FindObjectsOfTypeAll(typeof(ColorPool)).Cast<ColorPool>())
        {
            if (cp.colors == null || cp.colors.Count >= Bwf.MaxPlayers)
                continue;
            int oldLen = cp.colors.Count;
            var expanded = new List<Material>(cp.colors);
            for (int i = oldLen; i < Bwf.MaxPlayers; i++)
            {
                Material m = cp.colors[i % oldLen];
                expanded.Add(m != null ? ShiftMaterialHue(m, i - oldLen) : null);
            }
            cp.colors = expanded;
            Bwf.Info($"ColorPool '{cp.name}' expanded {oldLen} -> {expanded.Count}");
        }
    }

    private static Color ShiftHue(Color c, int step)
    {
        Color.RGBToHSV(c, out float h, out float s, out float v);
        h = (h + 0.618f * step) % 1f;
        return s <= 0.01f ? c : Color.HSVToRGB(h, Mathf.Clamp01(s), v);
    }

    private static Material ShiftMaterialHue(Material m, int step)
    {
        var clone = new Material(m);
        if (clone.HasProperty("_Color"))
            clone.color = ShiftHue(clone.color, step);
        if (clone.HasProperty("_BaseColor"))
            clone.SetColor("_BaseColor", ShiftHue(clone.GetColor("_BaseColor"), step));
        if (clone.HasProperty("_ShadowColor"))
            clone.SetColor("_ShadowColor", ShiftHue(clone.GetColor("_ShadowColor"), step));
        clone.name = m.name + $"_bwf{step}";
        return clone;
    }
}
