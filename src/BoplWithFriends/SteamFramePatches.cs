using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace BoplWithFriends;

/// <summary>
/// The top-left Steam avatar frame has 3 remote squares (+ self). With more remotes, players
/// 5+ got no avatar/kick button, and HideAllAvatars/ShowAllAvatars (Settings "Hide") indexed
/// squares[i] past the end. Grow squares, lookingForPlayersCircles and currentSquareColors to
/// MaxPlayers-1 before every SteamFrame.Update.
/// </summary>
public static class SteamFramePatches
{
    [HarmonyPatch(typeof(SteamFrame), "Update")]
    static class SteamFrame_Update_Grow_Patch
    {
        static void Prefix(SteamFrame __instance)
        {
            try
            {
                EnsureSquares(__instance, Bwf.MaxPlayers - 1);
            }
            catch (Exception e)
            {
                Bwf.Error($"SteamFrame grow failed: {e}");
                grownFailed = true;
            }
        }
    }

    static bool grownFailed;

    static void EnsureSquares(SteamFrame frame, int count)
    {
        if (grownFailed || frame.squares.Count >= count || frame.squares.Count < 2)
            return;

        SteamFrameButton s0 = frame.squares[0];
        SteamFrameButton s1 = frame.squares[1];
        Vector2 step = Rect(s1).anchoredPosition - Rect(s0).anchoredPosition;
        Image circle0 = frame.lookingForPlayersCircles[0];
        Vector2 circleStep = frame.lookingForPlayersCircles.Length > 1
            ? frame.lookingForPlayersCircles[1].rectTransform.anchoredPosition - circle0.rectTransform.anchoredPosition
            : step;

        int oldCount = frame.squares.Count;
        var circles = new Image[count];
        Array.Copy(frame.lookingForPlayersCircles, circles, Math.Min(frame.lookingForPlayersCircles.Length, count));
        SteamFrameButton last = frame.squares[oldCount - 1];
        Image lastCircle = frame.lookingForPlayersCircles[Math.Min(oldCount, frame.lookingForPlayersCircles.Length) - 1];

        for (int i = oldCount; i < count; i++)
        {
            GameObject go = UnityEngine.Object.Instantiate(last.gameObject, last.transform.parent, worldPositionStays: false);
            go.name = $"{last.gameObject.name} (bwf {i})";
            Rect(go.GetComponent<SteamFrameButton>()).anchoredPosition = Rect(last).anchoredPosition + step * (i - oldCount + 1);
            SteamFrameButton btn = go.GetComponent<SteamFrameButton>();
            // own material: avatars are set per square via image.material
            if (btn.image.material != null)
                btn.image.material = new Material(btn.image.material);
            btn.image.material.SetTexture("_ProfileTexture", Texture2D.blackTexture);
            btn.image.materialForRendering.SetColor("_Blue", Color.white);
            // the serialized onClick carries the source square's kick index: replace it
            int kickIndex = i;
            btn.button.onClick = new Button.ButtonClickedEvent();
            btn.button.onClick.AddListener(() => frame.ClickKickPlayer(kickIndex));
            go.SetActive(false);
            frame.squares.Add(btn);

            GameObject cgo = UnityEngine.Object.Instantiate(lastCircle.gameObject, lastCircle.transform.parent, worldPositionStays: false);
            Image c = cgo.GetComponent<Image>();
            c.rectTransform.anchoredPosition = lastCircle.rectTransform.anchoredPosition + circleStep * (i - oldCount + 1);
            c.enabled = false;
            circles[i] = c;
        }
        frame.lookingForPlayersCircles = circles;

        // keep the strip about as wide as 8 squares so it never runs under the lobby buttons
        int total = count + 1; // + self
        if (total > 8)
        {
            float k = 8f / total;
            Vector2 origin = Rect(frame.SelfSquare).anchoredPosition;
            Vector2 fullStep = step;
            frame.SelfSquare.transform.localScale = frame.SelfSquare.transform.localScale * k;
            for (int i = 0; i < frame.squares.Count; i++)
            {
                RectTransform r = Rect(frame.squares[i]);
                r.localScale = r.localScale * k;
                r.anchoredPosition = origin + fullStep * k * (i + 1);
                RectTransform c = circles[i].rectTransform;
                c.localScale = c.localScale * k;
                c.anchoredPosition = r.anchoredPosition;
            }
        }

        int[] colors = new int[count];
        int[] old = (int[])Bwf.Get(frame, typeof(SteamFrame), "currentSquareColors");
        for (int i = 0; i < count; i++)
            colors[i] = i < old.Length ? old[i] : -1;
        Bwf.Set(frame, typeof(SteamFrame), "currentSquareColors", colors);
        // force Update to re-evaluate which squares are visible
        Bwf.Set(frame, typeof(SteamFrame), "nrOfSquares", -1);
        Bwf.Info($"SteamFrame: avatar squares {oldCount} -> {count}");
    }

    static RectTransform Rect(Component c) => c.GetComponent<RectTransform>();
}
