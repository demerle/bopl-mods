# Development Notes (Bopl Battle)

Verified working patterns. Keep entries short; add only what has been built and confirmed working.

## Project Layout

- Mod source: plugin project(s) in `src/` (BepInEx 5 / Unity Mono, `netstandard2.1`)
- Decompiled game code: `decompiled/` (per-class .cs files) — read these to verify any game API before guessing
- Game install (local): `~/.local/share/Steam/steamapps/common/Bopl Battle/`
  - Managed DLLs: `.../BoplBattle_Data/Managed/`
- Build output: `src/<Mod>/bin/Release/netstandard2.1/<Mod>.dll`
- Packaging: `./build.sh <Mod>` → `dist/<Mod>/<Mod>.zip` (manifest.json + README + icon + plugins/dll) + copies dll into the game's `BepInEx/plugins/` if that dir exists.
- Plugin GUID convention: `com.deeroot.<modname>`, log prefix `[DEER]`
- Starter: `src/HelloBopl/` — BepInEx 5 plugin + Harmony postfix on `Ability.Awake` (compile verified; **runtime verified in-game**: plugin loads and patch fires).

## Environment (verified)

- Game: Unity Mono, Unity **2022.3.60f1** (matched UnityEngine.Modules NuGet version).
- .NET SDK 8.0 installed at `~/.local/opt/dotnet`; **set `DOTNET_ROOT=$HOME/.local/opt/dotnet` for global tools** (ilspycmd failed to resolve libhostfxr.so without it).
- Decompiling: `dotnet tool install --global ilspycmd --version 9.1.0.7988` (11.x targets net9, not installed); then
  `ilspycmd -p --nested-directories -o decompiled <game>/BoplBattle_Data/Managed/Assembly-CSharp.dll` (4.0 MB dll → 375 classes).
- DLL reference pattern in csproj: `<GameDir>` property defaults to the local steam path, `HintPath=$(GameDir)/BoplBattle_Data/Managed/Assembly-CSharp.dll`; override with `-p:GameDir=...` if the game moves.
- BepInEx NuGet feed: `https://nuget.bepinex.dev/v3/index.json` (set in `NuGet.Config`). Docs template targets `netstandard2.1`, BepInEx.Core 5.*, PluginInfoProps, BepInEx.Analyzers.
- DON'T copy dependency dlls into the Thunderstore package — only `plugins/<Mod>.dll` plus manifest/README/icon (`dotnet build -o dist` copies references; copy from `bin/` instead).

## Test loop (verified end-to-end)

- Test via r2modman (`BoplBattle/Default` profile); mod dll shows there as `Unknown-<Mod>.dll` (local import) — build.sh now deploys there directly.
- Verified: plugin loads (`[Info : HelloBopl] Plugin com.deeroot.hellobopl is loaded!`), Harmony postfix on `Ability.Awake` fired 3× during one match (one per ability instance spawned in the match).
- `LogDebug` lines DON'T reach the r2modman profile's `LogOutput.log` by default — use `LogInfo` for dev logging.
- DON'T string-interpolate a `ConfigEntry<T>` directly — use `.Value` (interpolating the entry prints the bare type name).
- Run the game → check `~/.config/r2modmanPlus-local/BoplBattle/profiles/Default/BepInEx/LogOutput.log`.

## BoplWithFriends (uncapped player count) — verified architecture (v0.3.0)

Verified with real multi-instance lobbies (see "Multi-instance test harness") at 2/4/6/8/16
players: lobby join, ready, start, 10+ rounds with ability changes, FFA + teams, mid-match
leave, back-to-ability-select, real keyboard/mouse player in an extension slot. Per-tick
simulation checksums identical on every peer; zero simulation exceptions.

Cap enforcement points (all in `decompiled/BoplBattle`):
1. `Constants.MAX_PLAYERS = 4`; `AchievementHandler.killsThisFrame = new int[4]` — swapped by reflection.
2. `SteamMatchmaking.CreateLobbyAsync(4)` — `ref int __0` prefix (host's *configured* MaxPlayers).
3. `StartRequestPacket` has fixed p1..p4; 105-byte encoding.
4. `Host.ProcessNetworkPackets` builds a 4-slot `InputPacketQuad` per tick; `Host.Update`
   applies p1..p4 then one `Updater.TickSimulation` per dequeued quad.
5. In-game 6-byte acks carry player id in byte0; `SteamSocket.OnMessage` size-6 branch treats
   byte0 5/6 as lobby ping/pong → **sync never completes with players 5/6** unless routed.
6. `ForceLoadNextLevel` re-applies abilities for ids 1..4 only; the host's
   `OnNextLevelWasSuggested` (unpaused) path skips it entirely (vanilla gap).
7. Per-player-id sound names: `beamCharge1..4`, `slimeJump1..4`, `slimeLand1..4`. A missing
   `beamCharge5` makes Beam throw → every peer's sim throws → round aborted.
8. Joiner default team = first free of 1..3, else 0 (= host's team).
9. Fixed-size UI: 3 remote CSBox_online, SteamFrame 3 squares/circles/`currentSquareColors`,
   `CharacterStatsList.winnersOfDraw`.

Our approach:
- Wire: vanilla 105 bytes + extension `[0xAA][count]` + 14 bytes/extra
  (slot, steamId, color, team, ab1-3). Host fixes `Bwf.Extras` (slot → player) ONCE in
  `HostGame` (from `connectedPlayers[3..]`); `HostNextLevel` only refreshes abilities, never
  renumbers. A plain 105-byte start packet resets all match state.
- Lockstep: `InputPatches` keeps a FIFO (`ExtraBuf`) with exactly one `InputPacket[]` per
  `InputBuffer` quad (incl. the `delayBufferSize` empty pre-roll); `TickSimulation` prefix
  dequeues one per tick and applies it to players with Id > 4. Local player in slot 5+ feeds
  its own `sentPacketHistory`. Extras' `targetDelayBufferSize` folded into p1 for the
  adaptive-delay vote. `Host.Init` postfix clears it.
- Ack routing for slots 5/6 (`RouteExtraSlotAck`): only when `networkClientHandle` is
  initialized, active scene build index >= 6 (levels), and sender's SteamId owns that PlayerId.
  NOTE `GameSession.inMenus` is still TRUE while waiting for sync — don't gate on it.
- `Host.ReadPacket` guard drops packets whose byte0 matches no client (vanilla credits them to clients[0]).
- Host re-applies all remote abilities in `HostNextLevel` (both next-level paths covered);
  `ForceLoadNextLevel` prefix applies extras' abilities on every peer.
- `AudioPatches`: remap per-player sound ids > 4 onto 1..4.
- UI: remote boxes laid out inside the vanilla remote band (2 rows above 8 remotes; row 2 must
  also shift `AnimateInOutUI.originalHeights`, which snaps boxes back on animate-in);
  SteamFrame squares/circles grown (fresh kick listener per clone — the serialized onClick
  carries the source index), strip scaled to ~8 squares wide; draw-screen winner slots grown;
  joiner default team searches the whole expanded palette; test button + F7/F8 disabled when
  others are in the lobby.
- `Bwf.MaxPlayers` = max(config, joined lobby's MaxMembers) so a friend set to 8 adapts to a
  16 lobby. Host publishes `bwf_version` lobby data; clients toast on an explicit mismatch.

Known limitations:
- Everyone needs the same mod version. Replays keep 4 players. Couch play stays at 4.
- Team-win "WINNERS!!" art shows at most 3 faces (score row shows all).

## Multi-instance test harness (outside the repo, `~/bopl_test/`)

- One Steam account can't fill a lobby → gbe_fork (Detanup01/gbe_fork, Windows
  `steam_api64.dll`) in hardlinked game copies `inst<i>` (own `steam_settings/configs.user.ini`
  SteamID, own BepInEx), own Proton prefix `pfx<i>` (a shared prefix causes save-file sharing
  violations INSIDE the simulation). Real install untouched.
- gbe quirks: `Friend.IsIn(lobby)` is false for emulated members (SteamSocket drops every
  packet: "Ignored a msg") → autotest-only shim answers from lobby members; simultaneous joins
  lose member-join events → clients join sequentially.
- Limits on one desktop: XWayland ~256 X clients and each Wine instance holds ~20 → instances
  9+ run on a nested `Xwayland :7`. `-batchmode -nographics` halves RAM (~0.45 GB unique vs
  ~0.8 GB); headless clients spam harmless `CursorUpdater` NREs.
- `AutoTest.cs` (compiled only with `-p:DefineConstants=BWF_AUTOTEST`; release has none of it),
  env-configured: host/client role, auto lobby join, ready, start, seeded random input via
  `Host.CurrentInputAsPacket` postfix, losers change abilities like the real menu
  (BroadcastNoLongerReady → change → BroadcastLocalPlayerIsLobbyReady), next level, optional
  leave / back-to-ability-select / manual (real xdotool input on :7), screenshots, and a
  checksum CSV every 60 ticks (`Updater.ComputeChecksum`). `diffcs.py` compares CSVs.
- DON'T use the vanilla `checkForDesyncs` checker: host vs client `simulationTicksPassed`
  are off by one, so it reports false desyncs and ENDS the round.

## DO / DON'T (verified)

- DO call public game methods directly; `MethodInfo.Invoke` needs every optional parameter
  (`EncodeCurrentStartParameters_forReplay` has 3) — a missing one threw on every online start.
- DO gate in-game network routing on scene build index (>= 6), not `GameSession.inMenus`.
- DO treat `AnimateInOutUI` resting positions as captured in Awake.
- DON'T `pkill -f <pattern>` from a shell whose own command line contains the pattern.
- DON'T compare simulation state after the round is decided: losers' local ability edits run
  while the sim keeps ticking under the stats screen (vanilla; next level re-inits).
