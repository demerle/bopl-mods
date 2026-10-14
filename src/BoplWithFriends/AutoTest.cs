#if BWF_AUTOTEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BoplWithFriends;

/// <summary>
/// Multi-instance autotest driver. Compiled only with -p:DefineConstants=BWF_AUTOTEST; the
/// release DLL contains none of this. Configured by environment variables per instance:
///   BWF_AT_ROLE   host | client
///   BWF_AT_N      expected player count (host starts once N-1 remotes are ready)
///   BWF_AT_DIR    shared directory (lobby.txt, checksum csvs, status files)
///   BWF_AT_SEED   input PRNG seed
///   BWF_AT_TEAMS  0 = free-for-all (team = rank), T = rank % T
///   BWF_AT_CHURN  1 = losers pick a new random first ability between rounds
///   BWF_AT_LEAVE  round number at which this instance quits mid-match (0 = never)
///   BWF_AT_NOINPUT 1 = don't inject random input (drive this instance with real keys)
/// </summary>
public static class AutoTest
{
    static string Role => Env("BWF_AT_ROLE", "");
    public static bool Enabled => Role == "host" || Role == "client";
    static int N => int.Parse(Env("BWF_AT_N", "2"));
    static string Dir => Env("BWF_AT_DIR", "");
    static uint Seed => uint.Parse(Env("BWF_AT_SEED", "1"));
    static int Teams => int.Parse(Env("BWF_AT_TEAMS", "0"));
    static bool Churn => Env("BWF_AT_CHURN", "1") == "1";
    static int LeaveRound => int.Parse(Env("BWF_AT_LEAVE", "0"));
    /// <summary>Host: at this round go back to ability select (char-select lobby) instead of next level, once.</summary>
    static int AbilitySelectRound => int.Parse(Env("BWF_AT_ABSEL", "0"));
    static bool abilitySelectDone;
    static bool NoInput => Env("BWF_AT_NOINPUT", "0") == "1";
    static bool Shots => Env("BWF_AT_SHOTS", "0") == "1";
    /// <summary>Manual: only auto-join the lobby; box/ready/abilities/next-level and input are driven by real keys/mouse.</summary>
    static bool Manual => Env("BWF_AT_MANUAL", "0") == "1";
    static int Index => int.Parse(Env("BWF_AT_INDEX", "1")); // 1 = host

    static string Env(string k, string d) => Environment.GetEnvironmentVariable(k) is string v && v != "" ? v : d;

    static bool initialized;
    static float nextAction;
    static ulong writtenLobby;
    static int levelsLoaded;
    static float levelLoadedAt;
    static string lastScene = "";
    static int churnPhase;
    static float statsSeenAt = -1f;
    static float allReadySince = -1f;

    static void Log(string s) => Bwf.Info("[autotest] " + s);

    static readonly HashSet<string> shotsTaken = new();

    /// <summary>Screenshot (once per label) into DIR/shots — windows may sit on a hidden workspace.</summary>
    static void Shot(string label)
    {
        if (!Shots || Dir == "" || !shotsTaken.Add(label))
            return;
        Directory.CreateDirectory(Path.Combine(Dir, "shots"));
        string path = Path.Combine(Dir, "shots", $"{N}p_{Role}_{label}.png");
        ScreenCapture.CaptureScreenshot(path);
        Log("screenshot " + path);
    }

    public static void OnFrame()
    {
        if (!Enabled)
            return;
        try
        {
            Tick();
        }
        catch (Exception e)
        {
            Bwf.Error("[autotest] tick failed: " + e);
            nextAction = Time.realtimeSinceStartup + 2f;
        }
    }

    static void Tick()
    {
        SteamManager sm = SteamManager.instance;
        if (sm == null)
            return;
        if (!initialized)
        {
            initialized = true;
            Application.runInBackground = true;
            sm.checkForDesyncs = false; // vanilla dev checker is off-by-one between peers; we diff our own CSVs
            Log($"enabled role={Role} N={N} dir={Dir} seed={Seed} teams={Teams} churn={Churn} leave={LeaveRound} me={SteamClient.SteamId.Value}");
        }

        string scene = SceneManager.GetActiveScene().name;
        if (scene != lastScene)
        {
            lastScene = scene;
            if (!GameSession.inMenus)
            {
                levelsLoaded++;
                levelLoadedAt = Time.realtimeSinceStartup;
                churnPhase = 0;
                statsSeenAt = -1f;
                Log($"level loaded #{levelsLoaded}: {scene}");
            }
            WriteStatus(scene);
        }

        if (LeaveRound > 0 && levelsLoaded >= LeaveRound && !GameSession.inMenus
            && Time.realtimeSinceStartup - levelLoadedAt > 4f)
        {
            Log($"LEAVING mid-match at round {levelsLoaded}");
            WriteStatus("left");
            Application.Quit();
            return;
        }

        PollSnapRequest();

        if (Time.realtimeSinceStartup < nextAction)
            return;
        nextAction = Time.realtimeSinceStartup + 0.25f;

        if (scene == "MainMenu")
        {
            if (Time.realtimeSinceStartup > 8f)
                Shot("mainmenu");
            MainMenu(sm);
        }
        else if (scene == "ChSelect_online")
        {
            if (!Manual)
                CharSelect(sm);
        }
        else if (!GameSession.inMenus)
        {
            SyncDiag();
            if (!Manual)
                BetweenRounds(sm);
        }
    }

    // ------------------------------------------------------------------ lobby

    static void MainMenu(SteamManager sm)
    {
        if (Role == "host")
        {
            if (sm.currentLobby.Id.Value == 0 || (Shots && Time.realtimeSinceStartup < 10f))
                return;
            WriteLobby(sm.currentLobby.Id.Value);
            MarkJoined();
            Log("host: entering ChSelect_online");
            SceneManager.LoadScene("ChSelect_online");
            nextAction = Time.realtimeSinceStartup + 2f;
            return;
        }

        string path = Path.Combine(Dir, "lobby.txt");
        if (!File.Exists(path) || !ulong.TryParse(File.ReadAllText(path).Trim(), out ulong id) || id == 0)
            return;
        if (sm.currentLobby.Id.Value == id && sm.connectedPlayers.Count >= Index - 1)
        {
            MarkJoined();
            Log($"client: in lobby {id} with {sm.connectedPlayers.Count} peers; entering ChSelect_online");
            SceneManager.LoadScene("ChSelect_online");
            nextAction = Time.realtimeSinceStartup + 2f;
            return;
        }
        if ((bool)Bwf.Get(typeof(SteamManager), "isJoiningAlobbyAtm"))
            return;
        // join one at a time (the emulator drops member-join events under simultaneous joins)
        if (!File.Exists(Path.Combine(Dir, $"joined_{Index - 1}")) || sm.currentLobby.Id.Value == id)
            return;
        Log($"client: joining lobby {id}");
        Bwf.M(typeof(SteamManager), "TryJoinLobby").Invoke(sm, new object[] { id });
        nextAction = Time.realtimeSinceStartup + 3f;
    }

    static void WriteLobby(ulong id)
    {
        if (writtenLobby == id || Dir == "")
            return;
        string tmp = Path.Combine(Dir, "lobby.txt.tmp");
        File.WriteAllText(tmp, id.ToString());
        File.Copy(tmp, Path.Combine(Dir, "lobby.txt"), overwrite: true);
        File.Delete(tmp);
        writtenLobby = id;
        Log($"host: wrote lobby id {id}");
    }

    static int MyRank(SteamManager sm) => Index - 1;

    static void MarkJoined()
    {
        if (Dir != "")
            File.WriteAllText(Path.Combine(Dir, $"joined_{Index}"), "1");
    }

    static void CharSelect(SteamManager sm)
    {
        if (Role == "host")
            WriteLobby(sm.currentLobby.Id.Value);
        var selfRef = (CharacterSelectHandler_online)Bwf.Get(typeof(CharacterSelectHandler_online), "selfRef");
        CharacterSelectBox box = selfRef?.characterSelectBox;
        if (box == null)
            return;

        switch (box.menuState)
        {
        case CharSelectMenu.join:
            Log("joining local box");
            box.joinColor.GetComponent<CharSelectClickToJoin>().OnPointerClick(null);
            nextAction = Time.realtimeSinceStartup + 1.5f;
            return;
        case CharSelectMenu.select:
            Choose(sm, box);
            box.OnEnterReady();
            Log($"ready: color={box.playerInit.color} team={box.playerInit.team} abilities={box.playerInit.ability0},{box.playerInit.ability1},{box.playerInit.ability2}");
            nextAction = Time.realtimeSinceStartup + 1f;
            return;
        case CharSelectMenu.trueReady:
            if (sm.connectedPlayers.Count >= N - 1 && sm.connectedPlayers.All(c => c.lobby_isReady))
            {
                if (allReadySince < 0f)
                    allReadySince = Time.realtimeSinceStartup;
                if (Time.realtimeSinceStartup - allReadySince > 1.5f)
                    Shot("charselect_full");
                else
                    return; // give the READY animations time before the host starts
            }
            else
                allReadySince = -1f;
            if (Role == "host")
                TryStart(sm);
            return;
        }
    }

    static void Choose(SteamManager sm, CharacterSelectBox box)
    {
        int rank = MyRank(sm);
        int abilityCount = sm.abilityIcons.sprites.Count;
        var rng = new System.Random((int)(Seed * 7919 + (uint)rank));
        int abSlot = 0;
        foreach (SelectableMonoBehaviour s in box.selectables)
        {
            switch (s)
            {
            case SelectColor c:
                c.Select(rank % c.playerColors.playerColors.Length);
                break;
            case TeamSelector t:
                int teams = t.teams.teamColors.Length;
                t.Select(Teams > 0 ? rank % Teams : rank % teams);
                break;
            case SelectAbility a:
                a.Select(1 + rng.Next(abilityCount - 1));
                abSlot++;
                break;
            }
        }
        box.UpdatePlayerInit();
    }

    static void TryStart(SteamManager sm)
    {
        List<SteamConnection> cps = sm.connectedPlayers;
        if (cps.Count < N - 1)
            return;
        if (cps.Any(c => !c.Connected || !c.lobby_isReady))
            return;
        var selfRef = (CharacterSelectHandler_online)Bwf.Get(typeof(CharacterSelectHandler_online), "selfRef");
        Log($"host: all {N} ready, TryStartGame (startAvail={Bwf.Get(typeof(CharacterSelectHandler_online), "startButtonAvailable")} allReady1f={Bwf.Get(typeof(CharacterSelectHandler_online), "allReadyForMoreThanOneFrame")} starting={(selfRef == null ? null : Bwf.Get(selfRef, typeof(CharacterSelectHandler_online), "isStartingAGame"))} myTeam={selfRef?.characterSelectBox.playerInit.team} remotes=[{string.Join(";", cps.Select(c => $"{c.id.Value % 1000}:t{c.lobby_team}c{c.lobby_color}r{c.lobby_isReady}"))}])");
        CharacterSelectHandler_online.TryStartGame(false);
        nextAction = Time.realtimeSinceStartup + 0.5f;
    }

    // ------------------------------------------------------------------ rounds

    static void BetweenRounds(SteamManager sm)
    {
        CharacterStatsList stats = UnityEngine.Object.FindObjectOfType<CharacterStatsList>();
        // the stats canvas lingers through the next level's intro; only count it once the level has run
        if (Time.realtimeSinceStartup - levelLoadedAt < 5f)
            stats = null;
        if (stats == null || !stats.isActiveAndEnabled)
            statsSeenAt = -1f;
        if (levelsLoaded > 0 && Time.realtimeSinceStartup - levelLoadedAt > 6f && (stats == null || !stats.isActiveAndEnabled))
            Shot($"ingame_r{Math.Min(levelsLoaded, 3)}");
        if (stats == null || !stats.isActiveAndEnabled)
            return;
        if (statsSeenAt < 0f)
        {
            statsSeenAt = Time.realtimeSinceStartup;
            Log($"round {levelsLoaded} over (stats screen)");
            WriteStatus("stats");
        }
        if (Time.realtimeSinceStartup - statsSeenAt > 1.5f)
            Shot($"stats_r{Math.Min(levelsLoaded, 3)}");
        if (Time.realtimeSinceStartup - statsSeenAt < 1f)
            return;

        Player me = PlayerHandler.Get().PlayerList().FirstOrDefault(p => p.IsLocalPlayer);
        // mimic a loser opening the ability menu (vanilla AbilitySelectController): not-ready while open
        if (Churn && churnPhase == 0 && me != null && !me.WonThisRound && me.Abilities.Count > 0)
        {
            churnPhase = 1;
            me.HasAbilitySelectOpenend = true;
            sm.BroadcastNoLongerReady();
            nextAction = Time.realtimeSinceStartup + 1f;
            return;
        }
        if (churnPhase == 1)
        {
            churnPhase = 2;
            var icons = sm.abilityIcons;
            var rng = new System.Random((int)(Seed * 31 + (uint)me.Id * 131 + (uint)levelsLoaded));
            int idx = 1 + rng.Next(icons.sprites.Count - 1);
            me.Abilities[0] = icons.sprites[idx].associatedGameObject;
            me.AbilityIcons[0] = icons.sprites[idx].sprite;
            me.HasAbilitySelectOpenend = false;
            sm.BroadcastLocalPlayerIsLobbyReady();
            Log($"churn: player {me.Id} first ability -> {idx} ({icons.sprites[idx].associatedGameObject?.name})");
            nextAction = Time.realtimeSinceStartup + 1f;
            return;
        }
        // host goes back to ability select before clients' next-level suggestions arrive
        if (Role == "host" && !abilitySelectDone && AbilitySelectRound > 0 && levelsLoaded >= AbilitySelectRound
            && Time.realtimeSinceStartup - statsSeenAt >= 2f)
        {
            Log($"host: back to ability select at round {levelsLoaded}");
            stats.OnClick_AbilitySelect();
            if ((bool)Bwf.Get(stats, typeof(CharacterStatsList), "isLoading"))
                abilitySelectDone = true;
            nextAction = Time.realtimeSinceStartup + 0.75f;
            return;
        }
        // like a human closing the ability menu: give the choice time to reach everyone
        if (Time.realtimeSinceStartup - statsSeenAt < 4f)
            return;
        stats.OnClick_NextLevel();
        nextAction = Time.realtimeSinceStartup + 0.75f;
    }

    static float nextSnapPoll;
    static string lastSnap = "";

    /// <summary>Harness writes DIR/snap.txt = label; every instance dumps state (+ screenshot if Shots or ALLSHOTS).</summary>
    static void PollSnapRequest()
    {
        if (Dir == "" || Time.realtimeSinceStartup < nextSnapPoll)
            return;
        nextSnapPoll = Time.realtimeSinceStartup + 1f;
        string path = Path.Combine(Dir, "snap.txt");
        if (!File.Exists(path))
            return;
        string label = File.ReadAllText(path).Trim();
        if (label == "" || label == lastSnap)
            return;
        lastSnap = label;
        Host host = SteamManager.networkClientHandle;
        string synced = host == null ? "nohost" : Bwf.Get(host, typeof(Host), "allClientsSynced").ToString();
        Log($"SNAP {label}: scene={SceneManager.GetActiveScene().name} inMenus={GameSession.inMenus} paused={GameSessionHandler.GameIsPaused} hostInit={host?.hasBeenInitialized} synced={synced} ticks={Updater.SimulationTicks} players={PlayerHandler.Get()?.PlayerList()?.Count} extras=[{string.Join(",", Bwf.Extras.Keys)}] local={(host == null ? "-" : Bwf.Get(host, typeof(Host), "localPlayerId"))} clients=[{(host == null ? "" : string.Join("; ", ((List<Client>)Bwf.Get(host, typeof(Host), "clients")).Select(c => $"p{c.PlayerId}:{c.Id.Value % 100} rx={c.HasReceivedSyncAck} tx={c.HasSentSyncAck} in={c.InputPacketsReceived}")))}]");
        if (Shots || Env("BWF_AT_ALLSHOTS", "0") == "1")
        {
            Directory.CreateDirectory(Path.Combine(Dir, "shots"));
            ScreenCapture.CaptureScreenshot(Path.Combine(Dir, "shots", $"snap_{label}_{SteamClient.SteamId.Value % 100}.png"));
        }
    }

    static float nextSyncDiag;

    static void SyncDiag()
    {
        Host host = SteamManager.networkClientHandle;
        if (host == null || !host.hasBeenInitialized || Time.realtimeSinceStartup < nextSyncDiag)
            return;
        if ((bool)Bwf.Get(host, typeof(Host), "allClientsSynced"))
            return;
        nextSyncDiag = Time.realtimeSinceStartup + 3f;
        var clients = (List<Client>)Bwf.Get(host, typeof(Host), "clients");
        Log($"NOT SYNCED: local={Bwf.Get(host, typeof(Host), "localPlayerId")} clients=[{string.Join("; ", clients.Select(c => $"p{c.PlayerId}:{c.Id.Value % 100} rx={c.HasReceivedSyncAck} tx={c.HasSentSyncAck} in={c.InputPacketsReceived}"))}]");
    }

    static void WriteStatus(string what)
    {
        if (Dir == "")
            return;
        try
        {
            File.AppendAllText(Path.Combine(Dir, $"status_{SteamClient.SteamId.Value}.txt"),
                $"{DateTime.Now:HH:mm:ss} levels={levelsLoaded} scene={what} players={PlayerHandler.Get()?.PlayerList()?.Count}\n");
        }
        catch { }
    }

    // ------------------------------------------------------------------ emulator shim

    /// <summary>
    /// SteamSocket.OnMessage drops packets unless Friend(sender).IsIn(currentLobby) — on real
    /// Steam that reads the friend's rich game info. The gbe emulator doesn't report lobby ids
    /// there, so answer from the lobby member list instead (same intent). Autotest build only.
    /// </summary>
    [HarmonyPatch(typeof(Friend), nameof(Friend.IsIn))]
    static class FriendIsIn_EmuShim_Patch
    {
        static bool Prefix(Friend __instance, SteamId group_or_room, ref bool __result)
        {
            if (!Enabled)
                return true;
            SteamManager sm = SteamManager.instance;
            if (sm == null || sm.currentLobby.Id.Value != group_or_room.Value)
                return true;
            ulong id = __instance.Id.Value;
            __result = sm.currentLobby.Members.Any(m => m.Id.Value == id);
            return false;
        }
    }

    // ------------------------------------------------------------------ input + checksums

    [HarmonyPatch(typeof(Host), nameof(Host.CurrentInputAsPacket))]
    static class RandomInput_Patch
    {
        static void Postfix(int hostPlayerId, uint inputPacketsSent, TimedInputPacket[] inputHistory, ref InputPacket __result)
        {
            if (!Enabled || NoInput || Manual || inputHistory == null || !GameLobby.isOnlineGame || GameSession.inMenus)
                return;
            // hold each random choice for 12 packets (~0.2s) so movement is meaningful
            uint chunk = inputPacketsSent / 12;
            uint h = Hash(Seed, (uint)hostPlayerId, chunk);
            __result.joystickAngle = (byte)(h & 0xFF);
            __result.jump = ((h >> 8) & 3) == 0;
            __result.ab1 = ((h >> 10) & 7) == 0;
            __result.ab2 = ((h >> 13) & 7) == 0;
            __result.ab3 = ((h >> 16) & 7) == 0;
            __result.w = ((h >> 19) & 3) == 0;
            __result.a = ((h >> 21) & 1) == 0;
            __result.d = !__result.a;
            __result.s = ((h >> 22) & 7) == 0;
            __result.start = false;
            __result.select = false;
        }

        static uint Hash(uint a, uint b, uint c)
        {
            uint h = 2166136261u;
            foreach (uint v in new[] { a, b, c })
            {
                h ^= v;
                h *= 16777619u;
                h ^= h >> 13;
            }
            return h;
        }
    }

    [HarmonyPatch(typeof(Updater), nameof(Updater.TickSimulation))]
    static class Checksum_Patch
    {
        static void Postfix()
        {
            if (!Enabled || Dir == "" || !GameLobby.isOnlineGame || GameSession.inMenus)
                return;
            // after the round is decided losers edit abilities locally (vanilla behaviour); the
            // next level re-inits from the host packet, so only compare in-round state
            if (statsSeenAt >= 0f)
                return;
            if (Updater.SimulationTicks % 60 != 0)
                return;
            try
            {
                ulong cs = Updater.ComputeChecksum();
                List<Player> players = PlayerHandler.Get().PlayerList();
                string abil = string.Join("|", players.OrderBy(p => p.Id).Select(p => p.Id + ":" + string.Join("/", p.Abilities.Select(a => a?.name))));
                File.AppendAllText(Path.Combine(Dir, $"cs_{SteamClient.SteamId.Value}.csv"),
                    $"{SteamManager.startParameters.seed},{SteamManager.startParameters.currentLevel},{Updater.SimulationTicks},{cs},{players.Count},{abil}\n");
            }
            catch (Exception e)
            {
                Bwf.Error("[autotest] checksum failed: " + e.Message);
            }
        }
    }
}
#endif
