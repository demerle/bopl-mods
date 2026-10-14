using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Steamworks;

namespace BoplWithFriends;

/// <summary>
/// SteamManager.ForceLoadNextLevel drops every player whose steamId isn't in the real
/// connectedPlayers list ("dropping player because they were disconnected"). In the fake-lobby
/// test mode all extra players have dummy steamIds, so vanilla would delete them all right
/// before spawning, leaving a 1-player match. Reimplemented: fake players survive.
/// </summary>
public static class FakeSafeLoadPatches
{
    [HarmonyPatch(typeof(SteamManager), "ForceLoadNextLevel")]
    static class ForceLoadNextLevel_FakeSafe_Patch
    {
        static bool Prefix()
        {
            // Vanilla re-applies abilities for ids 1..4 only. Extension slots (and every slot in
            // fake mode) get theirs from Bwf.Extras, which the host refreshes in HostNextLevel.
            ApplyExtraAbilities();
            if (!Bwf.FakeTestMode)
                return true;

            SteamManager sm = SteamManager.instance;
            SteamManager.networkClientHandle?.DeInit();
            StartRequestPacket sp = SteamManager.startParameters;
            List<Player> list = PlayerHandler.Get().PlayerList();
            if (sp.nrOfPlayers <= 1)
            {
                GameSessionHandler.LeaveGame(abandonLobbyEntirely: true);
                return false;
            }

            // vanilla drop loop, but fake players (slots in Bwf.Extras) are exempt
            for (int num = list.Count - 1; num >= 0; num--)
            {
                if (list[num].IsLocalPlayer || Bwf.Extras.ContainsKey(list[num].Id))
                    continue;
                bool connected = false;
                foreach (SteamConnection conn in sm.connectedPlayers)
                    connected |= conn.id.Value == list[num].steamId;
                if (!connected)
                {
                    list.RemoveAt(num);
                    UnityEngine.Debug.Log("dropping player because they were disconnected");
                }
            }

            MethodInfo changeAbilities = Bwf.M(typeof(SteamManager), "ChangePlayerAbilites");
            for (int j = 0; j < list.Count; j++)
            {
                switch (list[j].Id)
                {
                case 1:
                    changeAbilities.Invoke(null, new object[] { list[j], sp.p1_ability1, sp.p1_ability2, sp.p1_ability3, sp.nrOfAbilites, sm.abilityIcons });
                    break;
                case 2:
                    changeAbilities.Invoke(null, new object[] { list[j], sp.p2_ability1, sp.p2_ability2, sp.p2_ability3, sp.nrOfAbilites, sm.abilityIcons });
                    break;
                case 3:
                    changeAbilities.Invoke(null, new object[] { list[j], sp.p3_ability1, sp.p3_ability2, sp.p3_ability3, sp.nrOfAbilites, sm.abilityIcons });
                    break;
                case 4:
                    changeAbilities.Invoke(null, new object[] { list[j], sp.p4_ability1, sp.p4_ability2, sp.p4_ability3, sp.nrOfAbilites, sm.abilityIcons });
                    break;
                }
            }
            GameSession.SetCurrentLevel(sp.currentLevel);
            if (!GameSessionHandler.GameIsPaused)
                CharacterStatsList.ForceNextLevelImmediately();
            else
                CharacterStatsList.ForceNextLevelLoad();
            Bwf.Info($"ForceLoadNextLevel (fake-safe): {list.Count} players kept");
            return false;
        }
    }

    internal static void ApplyExtraAbilities()
    {
        if (Bwf.Extras.Count == 0)
            return;
        SteamManager sm = SteamManager.instance;
        StartRequestPacket sp = SteamManager.startParameters;
        MethodInfo changeAbilities = Bwf.M(typeof(SteamManager), "ChangePlayerAbilites");
        foreach (Player p in PlayerHandler.Get().PlayerList())
        {
            if (p.Id <= 4 && !Bwf.FakeTestMode)
                continue;
            if (!Bwf.Extras.TryGetValue(p.Id, out Bwf.ExtraPlayer e) || e.Ab1 == 0)
                continue;
            changeAbilities.Invoke(null, new object[] { p, (byte)e.Ab1, (byte)e.Ab2, (byte)e.Ab3, (int)sp.nrOfAbilites, sm.abilityIcons });
        }
    }

    /// <summary>
    /// Host.Update sends everyone back to ability select when no client is on another team.
    /// A fake lobby has zero clients, so vanilla would bounce every frame and no round could
    /// ever be played. Fake mode only.
    /// </summary>
    [HarmonyPatch(typeof(SteamManager), nameof(SteamManager.ForceBacktoAbilitySelect))]
    static class ForceBacktoAbilitySelect_FakeSafe_Patch
    {
        static bool Prefix()
        {
            return !(Bwf.FakeTestMode && SteamManager.networkClientHandle != null
                     && ((List<Client>)Bwf.Get(SteamManager.networkClientHandle, typeof(Host), "clients")).Count == 0);
        }
    }
}
