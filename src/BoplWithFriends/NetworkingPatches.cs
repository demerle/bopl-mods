using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Steamworks;
using Steamworks.Data;

namespace BoplWithFriends;

/// <summary>
/// Lobby capacity + wire-format extensions (start request packet with >4 players).
/// The vanilla StartRequestPacket has fixed slots p1..p4. We keep the vanilla 105 bytes
/// as-is and append an extension chunk (marker + extra players) after it — all peers
/// running this mod decode it; vanilla dispatch (SteamSocket switch on size) never sees it.
/// </summary>
public static class NetworkingPatches
{
    static int ExtendedPacketSizeLimit => 105 + 2 + (ModInfo.HARD_MAX_PLAYERS - 4) * Bwf.BytesPerExtra;

    // ------------------------------------------------------------------ lobby size

    [HarmonyPatch(typeof(SteamMatchmaking), nameof(SteamMatchmaking.CreateLobbyAsync))]
    static class CreateLobbyAsync_RaiseCap_Patch
    {
        // vanilla calls CreateLobbyAsync(4) to create the game lobby.
        static void Prefix(ref int __0)
        {
            if (__0 == 4)
            {
                Bwf.Info($"lobby capacity 4 -> {Bwf.ConfiguredMaxPlayers}");
                __0 = Bwf.ConfiguredMaxPlayers;
            }
        }
    }

    // ------------------------------------------------------------ start request wire format

    /// <summary>
    /// SteamSocket.OnMessage dispatches on message size; sizes >105 fall into Host.ReadPacket
    /// (wrong parser). Our prefix intercepts start-request packets that carry our extension chunk.
    /// </summary>
    [HarmonyPatch(typeof(SteamSocket), "OnMessage")]
    static class OnMessage_StartRequestExtension_Patch
    {
        static readonly List<byte[]> helperBuffers = new();
        // ref-able helpers for NetworkTools.ReadStartRequest
        static readonly byte[] buf = new byte[2048];
        static byte[] ushortHelper = new byte[2];
        static byte[] uintHelper = new byte[4];
        static byte[] ulongHelper = new byte[8];

        static bool Prefix(IntPtr data, int size, NetIdentity identity)
        {
            if (size == 6)
                return RouteExtraSlotAck(data, identity);
            if (size == Bwf.VanillaPacketSize)
            {
                // vanilla (<=4 player) start request: forget any previous extended match
                Bwf.ResetMatchState();
                return true;
            }
            if (size < Bwf.VanillaPacketSize || size > ExtendedPacketSizeLimit)
                return true;

            Marshal.Copy(data, buf, 0, size);
            if (buf[Bwf.VanillaPacketSize] != Bwf.Marker)
                return true;

            // Vanilla case-105 body (owner-only), plus extension decode.
            SteamManager sm = SteamManager.instance;
            if (!sm.currentLobby.IsOwnedBy(identity.SteamId))
                return false;
            StartRequestPacket packet = NetworkTools.ReadStartRequest(
                buf, ref uintHelper, ref ulongHelper, ref ushortHelper);
            SteamManager.startParameters = packet;

            Bwf.ResetExtras();
            Bwf.FakeTestMode = false;
            byte[] chunk = new byte[size - Bwf.VanillaPacketSize];
            Array.Copy(buf, Bwf.VanillaPacketSize, chunk, 0, chunk.Length);
            foreach (Bwf.ExtraPlayer e in Bwf.DecodeExtras(chunk))
                Bwf.Extras[e.Slot] = e;
            Bwf.Info($"received start request: {packet.nrOfPlayers} players ({Bwf.Extras.Count} extra slots: {string.Join(",", Bwf.Extras.Keys)})");

            sm.EncodeCurrentStartParameters_forReplay(ref sm.networkClient.EncodedStartRequest, packet);
            if (GameSession.inMenus)
                CharacterSelectHandler_online.ForceStartGame();
            else
                SteamManager.ForceLoadNextLevel();
            return false; // skip vanilla
        }

        static readonly byte[] ackBuf = new byte[6];

        /// <summary>
        /// In-game 6-byte acks carry the sender's player id in byte 0. Vanilla's size-6 branch
        /// treats byte0 == 5/6 as lobby ping/pong (UIPingType), so sync acks from players 5 and 6
        /// never reach Host.ReadPacket and the match never syncs. Route them when in-game and the
        /// sender really owns that slot.
        /// </summary>
        static bool RouteExtraSlotAck(IntPtr data, NetIdentity identity)
        {
            Marshal.Copy(data, ackBuf, 0, 6);
            byte pid = ackBuf[0];
            if (pid != 5 && pid != 6)
                return true;
            Host host = SteamManager.networkClientHandle;
            // GameSession.inMenus stays true until sync completes, so gate on the level scene instead
            // (lobby pings only come from char select, build index < 6)
            if (host == null || !host.hasBeenInitialized
                || UnityEngine.SceneManagement.SceneManager.GetActiveScene().buildIndex < 6)
                return true;
            var clients = (List<Client>)Bwf.Get(host, typeof(Host), "clients");
            ulong sender = identity.SteamId.Value;
            foreach (Client c in clients)
            {
                if (c.PlayerId == pid && c.Id.Value == sender)
                {
                    host.ReadPacket(ackBuf, 6);
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>
    /// Vanilla Host.ReadPacket defaults to clients[0] when byte0 names no known client, which
    /// credits stray packets (e.g. from a slot without a Client) to player 2. Drop them instead.
    /// </summary>
    [HarmonyPatch(typeof(Host), nameof(Host.ReadPacket))]
    static class Host_ReadPacket_Guard_Patch
    {
        static bool Prefix(Host __instance, byte[] bytes, int size)
        {
            if (bytes == null || size < 1)
                return true;
            var clients = (List<Client>)Bwf.Get(__instance, typeof(Host), "clients");
            if (clients == null || clients.Count == 0)
                return true;
            for (int i = 0; i < clients.Count; i++)
            {
                if ((byte)clients[i].PlayerId == bytes[0])
                    return true;
            }
            return false;
        }
    }

    // ------------------------------------------------------------ host start packets

    static List<Bwf.ExtraPlayer> ExtrasFromConnectedPlayers()
    {
        var list = new List<Bwf.ExtraPlayer>();
        List<SteamConnection> connected = SteamManager.instance.connectedPlayers;
        // p1 = host, p2..p4 = connectedPlayers[0..2], extras = connectedPlayers[3..]
        for (int i = 3; i < connected.Count; i++)
        {
            list.Add(new Bwf.ExtraPlayer
            {
                Slot = 5 + list.Count,
                SteamId = connected[i].id.Value,
                Color = connected[i].lobby_color,
                Team = connected[i].lobby_team,
                Ab1 = connected[i].lobby_ability1,
                Ab2 = connected[i].lobby_ability2,
                Ab3 = connected[i].lobby_ability3,
            });
        }
        return list;
    }

    /// <summary>Vanilla-encode 105 bytes + append extension chunk; stores the full buffer on SteamManager.</summary>
    static byte[] BuildStartPacket(SteamManager sm)
    {
        var extras = new List<Bwf.ExtraPlayer>(Bwf.Extras.Values);
        byte[] ext = Bwf.EncodeExtrasPacket(extras);

        byte[] buffer = new byte[Bwf.VanillaPacketSize + (ext?.Length ?? 0)];
        NetworkTools.EncodeStartRequest(ref buffer, SteamManager.startParameters);
        ext?.CopyTo(buffer, Bwf.VanillaPacketSize);
        Bwf.F(typeof(SteamManager), "startRequestBuffer").SetValue(sm, buffer);
        return buffer;
    }

    [HarmonyPatch(typeof(SteamManager), nameof(SteamManager.HostGame))]
    static class HostGame_Patch
    {
        static bool Prefix(SteamManager __instance, PlayerInit hostPlayer)
        {
            SteamManager sm = __instance;
            // a real match: leave any fake-lobby state behind, assign fixed extension slots
            Bwf.ResetMatchState();
            foreach (Bwf.ExtraPlayer e in ExtrasFromConnectedPlayers())
                Bwf.Extras[e.Slot] = e;
            __instance.currentLobby.SetData("LFM", "0");
            __instance.currentLobby.SetFriendsOnly();
            __instance.currentLobby.SetJoinable(b: false);

            var sp = default(StartRequestPacket);
            ushort seq = (ushort)Bwf.F(typeof(SteamManager), "nextStartGameSeq").GetValue(sm);
            sp.seqNum = seq;
            Bwf.F(typeof(SteamManager), "nextStartGameSeq").SetValue(sm, (ushort)(seq + 1));
            sp.nrOfAbilites = (byte)Settings.Get().NumberOfAbilities;
            sp.currentLevel = GameSession.CurrentLevel();
            sp.seed = (uint)Environment.TickCount;
            sp.nrOfPlayers = (byte)(__instance.connectedPlayers.Count + 1);
            sp.p1_id = SteamClient.SteamId.Value;
            sp.p1_team = (byte)hostPlayer.team;
            sp.p1_color = (byte)hostPlayer.color;
            sp.p1_ability1 = (byte)hostPlayer.ability0;
            sp.p1_ability2 = (byte)hostPlayer.ability1;
            sp.p1_ability3 = (byte)hostPlayer.ability2;
            for (int i = 0; i < __instance.connectedPlayers.Count; i++)
            {
                SetConnectionSlots(ref sp, i, __instance.connectedPlayers[i]);
            }

            SteamManager.startParameters = sp;

            bool hasDlc = sm.dlc.HasDLC();
            byte b = (byte)(hasDlc ? 1 : 0);
            for (int j = 0; j < __instance.connectedPlayers.Count && j < 7; j++)
            {
                if (__instance.connectedPlayers[j].ownsFullGame)
                    b = (byte)(b | (1 << j + 1));
            }
            sp.isDemoMask = b;
            SteamManager.startParameters = sp;

            byte[] data = BuildStartPacket(sm);

            sm.EncodeCurrentStartParameters_forReplay(ref sm.networkClient.EncodedStartRequest, SteamManager.startParameters);

            foreach (SteamConnection conn in __instance.connectedPlayers)
                conn.Connection.SendMessage(data);

            Bwf.IsHost = true;
            Bwf.Info($"HostGame: serving {sp.nrOfPlayers} players ({Bwf.Extras.Count} extra slots: {string.Join(",", Bwf.Extras.Keys)})");
            return false; // skip vanilla
        }
    }

    static void SetConnectionSlots(ref StartRequestPacket sp, int index, SteamConnection conn)
    {
        switch (index + 2)
        {
        case 2:
            sp.p2_id = conn.id.Value;
            sp.p2_team = conn.lobby_team;
            sp.p2_color = (byte)conn.lobby_color;
            sp.p2_ability1 = conn.lobby_ability1;
            sp.p2_ability2 = conn.lobby_ability2;
            sp.p2_ability3 = conn.lobby_ability3;
            break;
        case 3:
            sp.p3_id = conn.id.Value;
            sp.p3_team = conn.lobby_team;
            sp.p3_color = (byte)conn.lobby_color;
            sp.p3_ability1 = conn.lobby_ability1;
            sp.p3_ability2 = conn.lobby_ability2;
            sp.p3_ability3 = conn.lobby_ability3;
            break;
        case 4:
            sp.p4_id = conn.id.Value;
            sp.p4_team = conn.lobby_team;
            sp.p4_color = (byte)conn.lobby_color;
            sp.p4_ability1 = conn.lobby_ability1;
            sp.p4_ability2 = conn.lobby_ability2;
            sp.p4_ability3 = conn.lobby_ability3;
            break;
        }
    }

    [HarmonyPatch(typeof(SteamManager), nameof(SteamManager.HostNextLevel))]
    static class HostNextLevel_Patch
    {
        static bool Prefix(SteamManager __instance, Player hostPlayer, NamedSpriteList abilityIcons)
        {
            SteamManager sm = __instance;
            StartRequestPacket sp = SteamManager.startParameters;
            sp.frameBufferSize = (byte)Host.CurrentDelayBufferSize;
            sp.seed = (uint)Environment.TickCount;
            sp.nrOfPlayers = Bwf.FakeTestMode
                ? (byte)(Bwf.Extras.Count + 1)
                : (byte)(__instance.connectedPlayers.Count + 1);
            sp.currentLevel = GameSession.CurrentLevel();

            List<Player> list = PlayerHandler.Get().PlayerList();
            for (int i = 0; i < list.Count; i++)
            {
                if (hostPlayer.Id == list[i].Id)
                {
                    SetLocalAbilities(ref sp, list[i].Id, hostPlayer, abilityIcons);
                }
                else
                {
                    for (int j = 0; j < __instance.connectedPlayers.Count; j++)
                    {
                        if ((ulong)list[i].steamId == (ulong)__instance.connectedPlayers[j].id)
                        {
                            SetRemoteAbilities(ref sp, list[i].Id, __instance.connectedPlayers[j]);
                            break;
                        }
                    }
                }
            }
            // extension slots keep their slot number for the whole match; only abilities change
            if (!Bwf.FakeTestMode)
            {
                foreach (Bwf.ExtraPlayer e in Bwf.Extras.Values)
                {
                    foreach (SteamConnection conn in __instance.connectedPlayers)
                    {
                        if (conn.id.Value == e.SteamId)
                        {
                            e.Ab1 = conn.lobby_ability1;
                            e.Ab2 = conn.lobby_ability2;
                            e.Ab3 = conn.lobby_ability3;
                            break;
                        }
                    }
                }
            }
            SteamManager.startParameters = sp;
            // Apply every remote player's new abilities to the host's own Player objects now.
            // Vanilla relies on the host's ForceLoadNextLevel for that, but the
            // OnNextLevelWasSuggested path (unpaused) goes straight to ForceNextLevelImmediately,
            // leaving the host simulating stale abilities while every client has the new ones.
            ApplyRemoteAbilitiesOnHost(sp, hostPlayer);
            FakeSafeLoadPatches.ApplyExtraAbilities();

            byte[] data = BuildStartPacket(sm);

            sm.EncodeCurrentStartParameters_forReplay(ref sm.networkClient.EncodedStartRequest, SteamManager.startParameters);

            for (int k = 0; k < __instance.connectedPlayers.Count; k++)
                __instance.connectedPlayers[k].Connection.SendMessage(data);

            Bwf.Info($"HostNextLevel: serving {sp.nrOfPlayers} players");
            return false; // skip vanilla
        }

        static void ApplyRemoteAbilitiesOnHost(StartRequestPacket sp, Player hostPlayer)
        {
            MethodInfo change = Bwf.M(typeof(SteamManager), "ChangePlayerAbilites");
            NamedSpriteList icons = SteamManager.instance.abilityIcons;
            foreach (Player p in PlayerHandler.Get().PlayerList())
            {
                if (p.Id == hostPlayer.Id)
                    continue;
                byte a1, a2, a3;
                switch (p.Id)
                {
                case 1: a1 = sp.p1_ability1; a2 = sp.p1_ability2; a3 = sp.p1_ability3; break;
                case 2: a1 = sp.p2_ability1; a2 = sp.p2_ability2; a3 = sp.p2_ability3; break;
                case 3: a1 = sp.p3_ability1; a2 = sp.p3_ability2; a3 = sp.p3_ability3; break;
                case 4: a1 = sp.p4_ability1; a2 = sp.p4_ability2; a3 = sp.p4_ability3; break;
                default: continue; // extension slots: FakeSafeLoadPatches.ApplyExtraAbilities
                }
                if (a1 == 0)
                    continue;
                change.Invoke(null, new object[] { p, a1, a2, a3, (int)sp.nrOfAbilites, icons });
            }
        }

        static void SetLocalAbilities(ref StartRequestPacket sp, int playerId, Player p, NamedSpriteList icons)
        {
            byte a1 = (byte)icons.IndexOf(p.Abilities[0].name);
            byte a2 = 0, a3 = 0;
            if (Settings.Get().NumberOfAbilities > 1)
                a2 = (byte)icons.IndexOf(p.Abilities[1].name);
            if (Settings.Get().NumberOfAbilities > 2)
                a3 = (byte)icons.IndexOf(p.Abilities[2].name);
            switch (playerId)
            {
            case 1:
                sp.p1_ability1 = a1; sp.p1_ability2 = a2; sp.p1_ability3 = a3; break;
            case 2:
                sp.p2_ability1 = a1; sp.p2_ability2 = a2; sp.p2_ability3 = a3; break;
            case 3:
                sp.p3_ability1 = a1; sp.p3_ability2 = a2; sp.p3_ability3 = a3; break;
            case 4:
                sp.p4_ability1 = a1; sp.p4_ability2 = a2; sp.p4_ability3 = a3; break;
            }
        }

        static void SetRemoteAbilities(ref StartRequestPacket sp, int playerId, SteamConnection conn)
        {
            switch (playerId)
            {
            case 2:
                sp.p2_ability1 = conn.lobby_ability1; sp.p2_ability2 = conn.lobby_ability2; sp.p2_ability3 = conn.lobby_ability3; break;
            case 3:
                sp.p3_ability1 = conn.lobby_ability1; sp.p3_ability2 = conn.lobby_ability2; sp.p3_ability3 = conn.lobby_ability3; break;
            case 4:
                sp.p4_ability1 = conn.lobby_ability1; sp.p4_ability2 = conn.lobby_ability2; sp.p4_ability3 = conn.lobby_ability3; break;
            }
        }
    }

    // ---------------------------------------------------------------- network client init

    [HarmonyPatch(typeof(SteamManager), "InitNetworkClient")]
    static class InitNetworkClient_Patch
    {
        static bool Prefix(SteamManager __instance)
        {
            SteamManager sm = __instance;
            if (sm.networkClient == null)
                sm.networkClient = UnityEngine.Object.FindObjectOfType<Host>();
            StartRequestPacket sp = SteamManager.startParameters;
            int localPlayerId = 0;
            if (sp.p1_id == SteamClient.SteamId.Value) localPlayerId = 1;
            else if (sp.p2_id == SteamClient.SteamId.Value) localPlayerId = 2;
            else if (sp.p3_id == SteamClient.SteamId.Value) localPlayerId = 3;
            else if (sp.p4_id == SteamClient.SteamId.Value) localPlayerId = 4;
            else
            {
                foreach (Bwf.ExtraPlayer e in Bwf.Extras.Values)
                {
                    if (e.SteamId == SteamClient.SteamId.Value)
                        localPlayerId = e.Slot;
                }
            }

            var list = new List<Client>();
            for (int i = 0; i < __instance.connectedPlayers.Count; i++)
            {
                if (__instance.connectedPlayers[i].id.Value == sp.p1_id && sp.nrOfPlayers >= 1)
                    list.Add(new Client(1, __instance.connectedPlayers[i]));
                else if (__instance.connectedPlayers[i].id.Value == sp.p2_id && sp.nrOfPlayers >= 2)
                    list.Add(new Client(2, __instance.connectedPlayers[i]));
                else if (__instance.connectedPlayers[i].id.Value == sp.p3_id && sp.nrOfPlayers >= 3)
                    list.Add(new Client(3, __instance.connectedPlayers[i]));
                else if (__instance.connectedPlayers[i].id.Value == sp.p4_id && sp.nrOfPlayers >= 4)
                    list.Add(new Client(4, __instance.connectedPlayers[i]));
                else
                {
                    Bwf.ExtraPlayer extra = Bwf.Extras.Values
                        .FirstOrDefault(x => sp.nrOfPlayers >= x.Slot && x.SteamId == __instance.connectedPlayers[i].id.Value);
                    if (extra != null)
                        list.Add(new Client(extra.Slot, __instance.connectedPlayers[i]));
                }
            }

            __instance.networkClient.Init(list, localPlayerId, sp.currentLevel, __instance.startFrameBuffer, __instance.checkForDesyncs);
            SteamManager.networkClientHandle = __instance.networkClient;
            if (localPlayerId > 4)
                Bwf.Info($"this client sits in extension slot {localPlayerId}");
            return false; // skip vanilla
        }
    }
}
