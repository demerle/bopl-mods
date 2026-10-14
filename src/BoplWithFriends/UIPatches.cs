using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace BoplWithFriends;

/// <summary>
/// Makes the UI show more than 4 players:
/// 1. CSBox_online.Init team auto-assign is hardcoded to teams 1..3 — generalize to palette length.
/// 2. CharacterSelectHandler_online's remote-player boxes (networkPlayerBoxes) and loading
///    circles are scene arrays of 4 — clone enough to hold MaxPlayers-1 remotes, rewire the
///    box's private refs (Instantiate drops non-serialized references), and lay them out evenly.
/// 3. HandleAbilitySelectUI lays one ability circle per player with a fixed Separation —
///    shrink spacing/scale so >=4 circles fit the screen.
/// </summary>
public static class UIPatches
{
    // -------------------------------------------------------------- helpers

    /// <summary>
    /// GameObject.Instantiate drops non-serialized private references (components in the
    /// original hierarchy). Deep-clone the hierarchy and rewire every reference field that
    /// points into the original's own subtree to the cloned equivalent.
    /// </summary>
    static GameObject CloneWithRefs(GameObject orig, Transform parent)
    {
        GameObject clone = UnityEngine.Object.Instantiate(orig, parent, worldPositionStays: false);
        clone.name = orig.name;

        // vanilla duplicates can carry their own EventSystem — kill strays
        UnityEngine.EventSystems.EventSystem es = clone.GetComponentInChildren<UnityEngine.EventSystems.EventSystem>(includeInactive: true);
        if (es != null)
            UnityEngine.Object.DestroyImmediate(es);

        // component pairs indexed by hierarchy path
        var map = new Dictionary<Component, Component>();
        BuildComponentMap(orig.transform, clone.transform, map);

        foreach (KeyValuePair<Component, Component> kv in map)
        {
            FieldInfo[] fields = kv.Key.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            foreach (FieldInfo f in fields)
            {
                if (f.Name.StartsWith("m_") || f.IsInitOnly || f.IsLiteral)
                    continue;
                try
                {
                    object value = f.GetValue(kv.Key);
                    if (value is not Component origRef)
                        continue;
                    if (!map.TryGetValue(origRef, out Component cloneRef))
                        continue;
                    f.SetValue(kv.Value, cloneRef);
                }
                catch
                {
                    // skip inaccessible members
                }
            }
        }
        return clone;
    }

    static void BuildComponentMap(Transform orig, Transform clone, Dictionary<Component, Component> map)
    {
        Component[] origComps = orig.GetComponents<Component>();
        Component[] cloneComps = clone.GetComponents<Component>();
        for (int i = 0; i < origComps.Length && i < cloneComps.Length; i++)
        {
            if (origComps[i] != null && cloneComps[i] != null && origComps[i].GetType() == cloneComps[i].GetType())
                map[origComps[i]] = cloneComps[i];
        }
        // recurse by shared children order
        int n = Math.Min(orig.childCount, clone.childCount);
        for (int i = 0; i < n; i++)
            BuildComponentMap(orig.GetChild(i), clone.GetChild(i), map);
    }

    static RectTransform Rect(GameObject go) => go.GetComponent<RectTransform>();

    // -------------------------------------------------------- 1. remote box team auto-assign

    [HarmonyPatch(typeof(CSBox_online), nameof(CSBox_online.Init))]
    static class CSBox_Init_TeamAssign_Patch
    {
        static bool Prefix(CSBox_online __instance, SteamConnection targetPlayer)
        {
            TeamColors teams = (TeamColors)Bwf.Get(__instance, typeof(CSBox_online), "teamColors");
            if (teams == null)
                return true;

            __instance.connectedPlayer = targetPlayer;
            try { Bwf.Set(__instance, typeof(CSBox_online), "choosingTextIsVisible", true); } catch { }

            if (SteamManager.instance.currentLobby.IsOwnedBy(targetPlayer.id))
            {
                targetPlayer.lobby_team = 0;
            }
            else
            {
                int maxTeam = teams.teamColors.Length - 1;
                for (byte b = 1; b <= maxTeam; b++)
                {
                    bool taken = false;
                    foreach (SteamConnection conn in SteamManager.instance.connectedPlayers)
                        taken |= conn.lobby_team == b;
                    if (!taken)
                    {
                        targetPlayer.lobby_team = b;
                        break;
                    }
                }
            }

            if (Settings.Get().Hide == 0)
                __instance.playerNameText.text = targetPlayer.steamName;
            else
                __instance.playerNameText.text = string.Empty;

            Bwf.Set(__instance, typeof(CSBox_online), "isVisible", true);
            var choosingText = (AnimateInOutUI)Bwf.Get(__instance, typeof(CSBox_online), "choosingText");
            var animateInOut = (AnimateInOutUI)Bwf.Get(__instance, typeof(CSBox_online), "animateInOut");
            choosingText?.AnimateIn();
            animateInOut?.AnimateIn();
            return false;
        }
    }

    // -------------------------------------------------------- 2. clone remote boxes

    [HarmonyPatch(typeof(CharacterSelectHandler_online), "Awake")]
    static class CharSelect_Awake_CloneBoxes_Patch
    {
        static float VanillaBoxScale = 1f, VanillaBox0X, VanillaBox2X;

        static void Postfix(CharacterSelectHandler_online __instance)
        {
            int targetCount = Bwf.MaxPlayers - 1; // remotes
            CSBox_online[] boxes = __instance.networkPlayerBoxes;
            if (boxes == null || boxes.Length == 0 || __instance.loadingCircles == null || boxes.Length >= targetCount)
                return;

            CSBox_online orig = boxes[0];
            Transform parent = orig.transform.parent;
            if (parent == null)
                return;

            // telemetry: exact geometry so layout constants can be tuned from logs
            foreach (CSBox_online b in boxes)
            {
                RectTransform rt = Rect(b.gameObject);
                if (rt != null)
                    Bwf.Info($"box '{b.name}' size={rt.rect.width}x{rt.rect.height} pos={rt.anchoredPosition} anchorMin={rt.anchorMin} anchorMax={rt.anchorMax} scale={rt.localScale}");
            }

            VanillaBoxScale = orig.transform.localScale.x;
            VanillaBox0X = Rect(boxes[0].gameObject).anchoredPosition.x;
            VanillaBox2X = Rect(boxes[Math.Min(2, boxes.Length - 1)].gameObject).anchoredPosition.x;
            float scale = VanillaBoxScale;
            var newBoxes = new List<CSBox_online>(boxes);
            var newCircles = new List<Image>(__instance.loadingCircles);

            for (int i = boxes.Length; i < targetCount; i++)
            {
                GameObject clone = CloneWithRefs(orig.gameObject, parent);
                clone.transform.localScale = Vector3.one * scale;
                var box = clone.GetComponent<CSBox_online>();
                Bwf.Set(box, typeof(CSBox_online), "isVisible", false);
                newBoxes.Add(box);
                Bwf.Info($"cloned remote box #{i + 1} from '{orig.name}'");

                // keep loadingCircles parallel to networkPlayerBoxes
                if (i < __instance.loadingCircles.Length)
                {
                    newCircles.Add(__instance.loadingCircles[i % __instance.loadingCircles.Length]);
                }
                else
                {
                    Image circle = __instance.loadingCircles[0];
                    GameObject circleClone = UnityEngine.Object.Instantiate(circle.gameObject, circle.transform.parent, worldPositionStays: false);
                    circleClone.GetComponent<Image>().enabled = false;
                    newCircles.Add(circleClone.GetComponent<Image>());
                }
            }

            __instance.networkPlayerBoxes = newBoxes.ToArray();
            __instance.loadingCircles = newCircles.ToArray();
            LayoutBoxes(__instance);
        }

        /// <summary>
        /// Lay the N remote boxes out inside the horizontal band the 3 vanilla remote boxes
        /// occupied (left edge of box0 .. right edge of box2), so they never overlap the local
        /// player's box on the left. More than 8 remotes wrap into a second row above.
        /// </summary>
        static void LayoutBoxes(CharacterSelectHandler_online __instance)
        {
            CSBox_online[] boxes = __instance.networkPlayerBoxes;
            int n = boxes.Length;
            if (n < 4)
                return;

            RectTransform first = Rect(boxes[0].gameObject);
            RectTransform third = Rect(boxes[2].gameObject);
            if (first == null || third == null)
                return;

            float baseScale = VanillaBoxScale;
            float boxW = first.rect.width * baseScale;
            float boxH = first.rect.height * baseScale;
            float bandLeft = VanillaBox0X - boxW / 2f;
            float bandRight = VanillaBox2X + boxW / 2f;
            float band = bandRight - bandLeft;

            int rows = n > 8 ? 2 : 1;
            int perRow = (n + rows - 1) / rows;
            float slot = band / perRow;
            float scale = baseScale * Mathf.Min(1f, 0.94f * slot / boxW);
            float rowStep = first.rect.height * scale * 1.22f; // room for the name + ping text under each box
            float y0 = first.anchoredPosition.y;

            for (int i = 0; i < n; i++)
            {
                RectTransform rt = Rect(boxes[i].gameObject);
                if (rt == null)
                    continue;
                int row = i / perRow;
                int col = i % perRow;
                rt.localScale = Vector3.one * scale;
                // bottom row first (closest to the vanilla row), second row above it
                float dy = row * rowStep;
                rt.anchoredPosition = new Vector2(bandLeft + (col + 0.5f) * slot, rt.anchoredPosition.y + dy);
                if (dy != 0f)
                    ShiftAnimatedRestHeight(boxes[i].gameObject, rt, dy);
            }
            Bwf.Info($"layout: {n} remote boxes in {rows} row(s), slot {slot:F1}, scale {scale:F2}");
        }

        /// <summary>
        /// AnimateInOutUI snapshots each animated transform's resting y in Awake and snaps back to
        /// it on every animate-in, so a second-row offset must go into that snapshot too.
        /// </summary>
        static void ShiftAnimatedRestHeight(GameObject box, RectTransform rt, float dy)
        {
            FieldInfo heights = AccessTools.Field(typeof(AnimateInOutUI), "originalHeights");
            foreach (AnimateInOutUI anim in box.GetComponentsInChildren<AnimateInOutUI>(includeInactive: true))
            {
                if (anim.horizontalInstead || anim.animatedTransforms == null)
                    continue;
                var h = (float[])heights.GetValue(anim);
                if (h == null)
                    continue;
                for (int k = 0; k < anim.animatedTransforms.Length && k < h.Length; k++)
                {
                    if (anim.animatedTransforms[k] == rt)
                        h[k] += dy;
                }
            }
        }
    }

    // -------------------------------------------------------- 3. ability select row

    static float baseSeparation = -1f;

    [HarmonyPatch(typeof(HandleAbilitySelectUI), "Awake")]
    static class HandleAbilitySelect_Awake_SeparationCache_Patch
    {
        static void Postfix(HandleAbilitySelectUI __instance)
        {
            baseSeparation = (float)Bwf.Get(__instance, typeof(HandleAbilitySelectUI), "Separation");
        }
    }

    [HarmonyPatch(typeof(HandleAbilitySelectUI), "Init")]
    static class HandleAbilitySelect_Init_FitRow_Patch
    {
        static void Prefix(HandleAbilitySelectUI __instance)
        {
            int n = PlayerHandler.Get().NumberOfPlayers();
            if (n <= 1)
                return;
            if (baseSeparation <= 0)
                baseSeparation = (float)Bwf.Get(__instance, typeof(HandleAbilitySelectUI), "Separation");
            if (n <= 4)
                return; // vanilla behavior

            float shrink = 3f / (n - 1);              // keep total row width == vanilla 4-player width
            Bwf.Set(__instance, typeof(HandleAbilitySelectUI), "Separation", baseSeparation * shrink);
            Bwf.Info($"ability select: {n} players, separation {baseSeparation * shrink:F2} (base {baseSeparation:F2})");
        }
    }

    [HarmonyPatch(typeof(HandleAbilitySelectUI), "Init")]
    static class HandleAbilitySelect_Init_ScaleCircles_Patch
    {
        static void Postfix(HandleAbilitySelectUI __instance)
        {
            int n = PlayerHandler.Get().NumberOfPlayers();
            if (n <= 4)
                return;
            // scale each circle proportionally so they don't overlap once spacing shrinks
            float scale = Mathf.Sqrt(3f / (n - 1));
            var selectors = (AbilitySelectCircle[])Bwf.Get(__instance, typeof(HandleAbilitySelectUI), "Selectors");
            if (selectors == null)
                return;
            foreach (AbilitySelectCircle sel in selectors)
            {
                if (sel != null)
                    sel.trans.localScale = Vector3.one * scale;
            }
            Bwf.Info($"ability select: scaled circles x{scale:F2} for {n} players");
        }
    }
}

/// <summary>
/// CharacterStatsList.OnEnable writes one winnersOfDraw image per draw winner; the inspector
/// array holds only the vanilla maximum, so a draw with more winners threw IndexOutOfRange.
/// Grow the array (clones spread over the original span, shrunk to fit).
/// </summary>
public static class DrawScreenPatches
{
    [HarmonyPatch(typeof(CharacterStatsList), "OnEnable")]
    static class CharacterStatsList_OnEnable_DrawWinners_Patch
    {
        static void Prefix(CharacterStatsList __instance)
        {
            try
            {
                Image[] imgs = __instance.winnersOfDraw;
                int need = PlayerHandler.Get().PlayerList().Count;
                if (imgs == null || imgs.Length < 2 || imgs.Length >= need)
                    return;
                RectTransform r0 = imgs[0].rectTransform;
                RectTransform rN = imgs[imgs.Length - 1].rectTransform;
                Vector2 start = r0.anchoredPosition;
                Vector2 end = rN.anchoredPosition;
                float scale = (float)imgs.Length / need;
                var grown = new Image[need];
                for (int i = 0; i < need; i++)
                {
                    Image img = i < imgs.Length
                        ? imgs[i]
                        : UnityEngine.Object.Instantiate(imgs[imgs.Length - 1].gameObject, rN.parent, worldPositionStays: false).GetComponent<Image>();
                    float t = need == 1 ? 0f : (float)i / (need - 1);
                    img.rectTransform.anchoredPosition = Vector2.Lerp(start, end, t);
                    img.rectTransform.localScale = imgs[0].rectTransform.localScale * Mathf.Max(scale, 0.45f);
                    grown[i] = img;
                }
                __instance.winnersOfDraw = grown;
                Bwf.Info($"draw screen: winner slots {imgs.Length} -> {need}");
            }
            catch (System.Exception e)
            {
                Bwf.Error($"draw screen grow failed: {e}");
            }
        }
    }
}

/// <summary>
/// Joiners get a default team in CharacterSelectHandler_online.Start: the first of teams 1..3
/// nobody uses. From the 5th player on all of 1..3 are taken, so vanilla leaves them on team 0
/// - the host's team - and big lobbies silently start as "everyone vs host's team". Continue
/// the search over the whole (expanded) team palette.
/// </summary>
public static class JoinerTeamPatches
{
    [HarmonyPatch(typeof(CharacterSelectHandler_online), "Start")]
    static class CharSelect_Start_DefaultTeam_Patch
    {
        static void Postfix(CharacterSelectHandler_online __instance)
        {
            try
            {
                SteamManager sm = SteamManager.instance;
                if (sm == null || sm.currentLobby.IsOwnedBy(Steamworks.SteamClient.SteamId))
                    return;
                TeamSelector selector = __instance.characterSelectBox.selectables[1].GetComponent<TeamSelector>();
                if (selector == null || selector.selectedIndex != 0)
                    return; // vanilla found a free team (or restored a previous choice)
                var taken = new HashSet<int> { 0 }; // host's default team
                foreach (SteamConnection c in sm.connectedPlayers)
                    taken.Add(c.lobby_team);
                int teams = selector.teams.teamColors.Length;
                for (int t = 1; t < teams; t++)
                {
                    if (!taken.Contains(t))
                    {
                        selector.Select(t);
                        Bwf.Info($"joiner default team -> {t} (teams 1..3 were taken)");
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                Bwf.Error($"default team patch failed: {e}");
            }
        }
    }
}
