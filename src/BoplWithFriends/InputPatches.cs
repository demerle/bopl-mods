using System;
using System.Collections.Generic;
using HarmonyLib;

namespace BoplWithFriends;

/// <summary>
/// Lockstep input pipeline for extension slots (5..N).
/// Vanilla aggregates inputs into a 4-slot InputPacketQuad per tick and pushes it onto
/// Host.InputBuffer; every Dequeue is followed by exactly one Updater.TickSimulation.
/// We keep a parallel FIFO (ExtraBuf) with exactly one entry per quad, so every peer applies
/// identical extra-slot inputs on identical ticks with the same delay as p1..p4.
/// </summary>
public static class InputPatches
{
    // one entry per InputBuffer quad; index = player id; null = everyone default
    static readonly Queue<InputPacket[]> ExtraBuf = new();
    static int bufMismatchLogs;

    public static void ResetExtraInputs()
    {
        ExtraBuf.Clear();
    }

    static int MaxExtraSlot()
    {
        int max = 4;
        foreach (int slot in Bwf.Extras.Keys)
            if (slot > max)
                max = slot;
        return max;
    }

    [HarmonyPatch(typeof(Host), nameof(Host.Init))]
    static class Host_Init_Patch
    {
        static void Postfix()
        {
            ExtraBuf.Clear();
        }
    }

    [HarmonyPatch(typeof(Host), "ProcessNetworkPackets")]
    static class Host_ProcessNetworkPackets_Patch
    {
        static bool Prefix(Host __instance)
        {
            List<Client> clients = (List<Client>)Bwf.Get(__instance, typeof(Host), "clients");
            TimedInputPacket[] inputHistory = (TimedInputPacket[])Bwf.Get(__instance, typeof(Host), "inputHistory");
            bool adaptive = __instance.AdaptiveInputDelayBuffer;
            uint localPacketsSent = __instance.inputPacketsSent;
            int localPlayerId = (int)Bwf.Get(__instance, typeof(Host), "localPlayerId");
            var InputBuffer = (Queue<InputPacketQuad>)Bwf.Get(__instance, typeof(Host), "InputBuffer");
            var sentPacketHistory = (Queue<InputPacket>)Bwf.Get(__instance, typeof(Host), "sentPacketHistory");
            int UpdatesPlacedInDelayBuffer = (int)Bwf.Get(__instance, typeof(Host), "UpdatesPlacedInDelayBuffer");
            int delayBufferSize = (int)Bwf.Get(typeof(Host), "delayBufferSize");
            bool allClientsSynced = (bool)Bwf.Get(__instance, typeof(Host), "allClientsSynced");

            if (clients.Count == 0)
            {
                UnityEngine.MonoBehaviour.print("There are no clients");
            }
            for (int i = 0; i < clients.Count; i++)
            {
                if (!clients[i].steamConnection.Connected && !clients[i].steamConnection.Connecting)
                {
                    UnityEngine.MonoBehaviour.print(" a client is not connected nor connecting");
                }
            }
            bool flag = true;
            for (int j = 0; j < clients.Count; j++)
            {
                clients[j].ProcessNetworkPackets(UnityEngine.Time.unscaledTime, inputHistory, adaptive, (byte)localPlayerId);
                flag &= clients[j].HasReceivedSyncAck;
                flag &= clients[j].HasSentSyncAck;
            }
            if (flag && !allClientsSynced)
            {
                allClientsSynced = true;
                for (int k = 0; k < delayBufferSize; k++)
                {
                    InputBuffer.Enqueue(default(InputPacketQuad));
                    ExtraBuf.Enqueue(null);
                }
            }
            if (!allClientsSynced)
            {
                PersistState(__instance, allClientsSynced);
                return false;
            }

            uint num = uint.MaxValue;
            for (int l = 0; l < clients.Count; l++)
            {
                if (clients[l].InputPacketsReceived < num)
                    num = clients[l].InputPacketsReceived;
            }
            if (localPacketsSent < num)
                num = localPacketsSent;
            int num2 = (int)num - UpdatesPlacedInDelayBuffer;
            int maxSlot = MaxExtraSlot();
            for (int m = 0; m < num2; m++)
            {
                var item = default(InputPacketQuad);
                InputPacket[] extras = maxSlot > 4 ? new InputPacket[maxSlot + 1] : null;
                byte extraTargetDelay = 0;
                for (int n = 0; n < clients.Count; n++)
                {
                    InputPacket inputPacket = clients[n].inputHistory.Dequeue();
                    int pid = clients[n].PlayerId;
                    switch (pid)
                    {
                    case 1: item.p1 = inputPacket; break;
                    case 2: item.p2 = inputPacket; break;
                    case 3: item.p3 = inputPacket; break;
                    case 4: item.p4 = inputPacket; break;
                    default:
                        if (extras != null && pid < extras.Length)
                        {
                            extras[pid] = inputPacket;
                            if (inputPacket.targetDelayBufferSize > extraTargetDelay)
                                extraTargetDelay = inputPacket.targetDelayBufferSize;
                        }
                        break;
                    }
                }
                InputPacket inputPacket2 = sentPacketHistory.Dequeue();
                switch (localPlayerId)
                {
                case 1: item.p1 = inputPacket2; break;
                case 2: item.p2 = inputPacket2; break;
                case 3: item.p3 = inputPacket2; break;
                case 4: item.p4 = inputPacket2; break;
                default:
                    if (extras != null && localPlayerId < extras.Length)
                    {
                        extras[localPlayerId] = inputPacket2;
                        if (inputPacket2.targetDelayBufferSize > extraTargetDelay)
                            extraTargetDelay = inputPacket2.targetDelayBufferSize;
                    }
                    break;
                }
                // adaptive delay: fold extra slots' wishes into p1 (identical on every peer;
                // targetDelayBufferSize is only read for the buffer-size vote, never simulated)
                if (extraTargetDelay > item.p1.targetDelayBufferSize)
                    item.p1.targetDelayBufferSize = extraTargetDelay;
                InputBuffer.Enqueue(item);
                ExtraBuf.Enqueue(extras);
                UpdatesPlacedInDelayBuffer++;
            }
            Bwf.Set(__instance, typeof(Host), "UpdatesPlacedInDelayBuffer", UpdatesPlacedInDelayBuffer);
            if (ExtraBuf.Count != InputBuffer.Count && bufMismatchLogs++ < 10)
                Bwf.Error($"lockstep side buffer out of step: extras {ExtraBuf.Count} vs quads {InputBuffer.Count}");
            try
            {
                if (localPlayerId == 1)
                {
                    for (int num3 = 0; num3 < clients.Count; num3++)
                    {
                        clients[num3].CheckForDesyncs();
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("Desync occured, ending game " + ex);
                GameSessionHandler.EndGameImmediately();
            }

            PersistState(__instance, allClientsSynced);
            return false;
        }

        static void PersistState(Host __instance, bool allClientsSynced)
        {
            Bwf.Set(__instance, typeof(Host), "allClientsSynced", allClientsSynced);
        }
    }

    /// <summary>Applies the extra-slot inputs belonging to the quad that is about to be simulated.</summary>
    [HarmonyPatch(typeof(Updater), nameof(Updater.TickSimulation))]
    static class Updater_TickSimulation_Extras_Patch
    {
        static void Prefix()
        {
            if (!GameLobby.isOnlineGame || GameLobby.isPlayingAReplay)
                return;
            Host host = SteamManager.networkClientHandle;
            if (host == null || !host.hasBeenInitialized)
                return;
            if (Bwf.Extras.Count == 0 && ExtraBuf.Count == 0)
                return;

            InputPacket[] current = ExtraBuf.Count > 0 ? ExtraBuf.Dequeue() : null;
            List<Player> players = PlayerHandler.Get().PlayerList();
            for (int i = 0; i < players.Count; i++)
            {
                Player p = players[i];
                if (p.Id <= 4)
                    continue;
                InputPacket input = current != null && p.Id < current.Length ? current[p.Id] : default(InputPacket);
                p.OverrideInputWithNetworkInput(input);
            }
        }
    }
}
