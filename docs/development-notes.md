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

## BoplWithFriends (uncapped player count) — verified architecture

Cap enforcement points (all verified in `decompiled/BoplBattle`):
1. `Constants.MAX_PLAYERS = 4` (mutable static; used by ColorPool array sizing).
2. `SteamManager.CreateLobbyAsync(4)` — Steam lobby capacity (Facepunch static; patched via
   `ref int __0` prefix).
3. Wire protocol: `StartRequestPacket` struct has hardcoded slots p1..p4 (id/color/team/ab1-3);
   `NetworkTools.EncodeStartRequest/ReadStartRequest` byte-encode exactly 105 bytes.
4. Host builds the packet in `SteamManager.HostGame`/`HostNextLevel` (only fills p1..p4).
5. Consumers of the 4 fixed slots: `SteamManager.InitNetworkClient`,
   `CharacterSelectHandler_online.ForceStartGame`/`InitPlayer`, `Host.cs` replay load paths.
6. Input pipeline: per-player input packets (67/83 bytes) are fine, but the host-side
   aggregation loop (`Host.ProcessNetworkPackets`) stores remote inputs into a 4-slot
   `InputPacketQuad` (p1..p4) and `Host.Update` applies only p1..p4 right before
   `Updater.TickSimulation`. Inputs for slots >=5 are dequeued and dropped by vanilla.
7. Spawn positions: `GameSessionHandler.teamSpawns` is `Vec2[4]`; `SpawnPlayers` uses
   `int[4]` counters and `array[list[i].Team]` → breaks for >4 teams.
8. `AchievementHandler.killsThisFrame = new int[4]` (indexed playerId-1).

Our approach (no vanilla size/shape changes):
- Keep vanilla 105-byte packet; **append extension chunk** `[0xAA marker][count]` +
  13 bytes per extra slot (steamId LE, color, team, ab1-3). Host derives extras from
  `connectedPlayers[3..]`; clients decode in a `SteamSocket.OnMessage` prefix patch
  (sizes >105 fall through to Host.ReadPacket otherwise — wrong parser).
- Reimplemented via Harmony prefix-skip: `HostGame`, `HostNextLevel`, `InitNetworkClient`
  (generalized loops over connectedPlayers + extension table), `ForceStartGame`
  (builds Player list incl. slots 5..N via the game's own private `InitPlayer`),
  `SpawnPlayers` (generalized spawn placement: spawn cross x4 + offset waves),
  `ProcessNetworkPackets` (feeds extras into per-slot queues; `Updater.TickSimulation`
  prefix dequeues one input per extra slot per tick — same pacing as vanilla quads).
- `Constants.MAX_PLAYERS` + `killsThisFrame` swapped via reflection at plugin Awake.
- TeamColors ScriptableObject palettes expanded (clone + golden-ratio hue shift) when
  shorter than MaxPlayers, so TeamSelector (cycles modulo palette length) can give every
  player a unique team.

Known limitations / declared breakage:
- All players must run the mod (vanilla can't parse extended packets — by design).
- Replays don't record/restore slots >=5 (vanilla replay path untouched).
- Local/offline couch play beyond 4 is out of scope (InputSystem has 4 bindings; wire
  format has 4 slots). Online is 1 player per client.
- Online char-select screen shows boxes for max 4 remote players (`networkPlayerBoxes`
  inspector array); slots >=5 play fine but have no box UI (cosmetic, patch later).
- Matchmaking "LFM" flow inherits Steam lobby capacity → naturally supports the bigger cap.

Runtime-verification TODO (needs in-game test with >=5 players):
- TeamColors/PlayerColors/ColorPalette actual lengths (logged on menu load by the mod:
  `TeamColors 'X': N entries` lines in LogOutput.log).
- Lobby join past 4, start, spawn positions for 5+, ability select for slots >=5 desync
  behavior, kicks, next-level flow (`HostNextLevel` reimpl), adaptive delay w/o extras in
  `previousInputQuad` (vanilla only reads p1..p4 there — extra delay target ignored).

UI additions (v0.1.1):
- `CSBox_online.Init` reimplemented: team auto-assign was hardcoded `b < 4`; now cycles the
  full (expanded) TeamColors palette so slots 5..N get distinct teams.
- `CharacterSelectHandler_online.Awake` postfix clones `networkPlayerBoxes[0]` (deep hierarchy
  clone + reflection rewiring of non-serialized refs — `Instantiate` drops private refs like
  `animateInOut`/`choosingText`/`readyText`) until the array holds MaxPlayers-1 boxes; clones
  `loadingCircles` in parallel (Update zips the two arrays by index) and lays all boxes out
  evenly with scale `4/N`. Generic helper `CloneWithRefs` in UIPatches.cs is reusable.
- `HandleAbilitySelectUI.Init`: separation = base * 3/(N-1), circles scaled by sqrt(3/(N-1)) —
  keeps the row at vanilla 4-player width for any N.
- Runtime-tunable: box geometry is scene data (invisible to decompile); the mod logs each
  box's rect size/anchors/scale to the BepInEx log on entering the char-select scene — tune
  LayoutBoxes() constants from those numbers after a live test.

v0.2.0 — join fix + in-game UI + solo test harness:
- **Critical fix**: Harmony prefixes must use `__instance` (or the original method's arg names)
  for instance injection. A parameter literally named `host`/`self`/`sm`/`gsh` crashes IL emit
  (`Parameter "X" not found`) and `Harmony.PatchAll` ABORTS at the first failing class — the
  lobby-capacity patch never applied, so Steam stayed at 4 players. Verify green-light by grepping
  the host log for `patched class <Name>` (one per patch class) and `lobby capacity 4 -> N`.
- Per-class patching (Plugin.PatchEverythingIndividually): try/catch each `[HarmonyPatch]` class,
  log applied/failed, so one bad class can't disable the rest.
- Teams/colors >4: confirmed handled — TeamColors SO expansion + TeamSelector cycling +
  CSBox auto-assign fix + SpawnPlayers waves. v0.2.0 adds PlayerColors/ColorPool expansion
  (material clones, hue-shift on _Color/_BaseColor/_ShadowColor).
- SteamFrame HUD (lobby avatar squares + spinner circles) cloned to MaxPlayers-1 — vanilla sized
  3 squares / Image[3] circles and would crash for 4+ remotes.
- In-game UI: MainMenu overlay (label + cycle button + test button); F7 cycles 4/8/16,
  F8 launches the fake lobby. Toggling while a lobby is open calls LeaveLobby (recreates with
  the new capacity — Steam capacity is fixed per lobby).
- Solo test mode (`TestMode.StartFakeGame`, FakeTestMode flag): builds a fake N-player
  StartRequestPacket + Extras table on ONE client, runs the REAL pipeline (InitNetworkClient with
  no peers -> syncs immediately, ticks on forwarded quads; extras get default/idle inputs).
  BuildStartPacket reads extras from Bwf.Extras while FakeTestMode; HostNextLevel handles it too.
  Real online resets FakeTestMode (HostGame patch sets it false).
  Requirements: be in the ONLINE char-select screen (selfRef exists).

UI tuning notes (v0.2.1 runtime findings):
- 4+ MainMenu components exist per scene → overlays must dedupe (overlayRoot static + Unity
  destroyed-object null-check handles scene reloads).
- Log-only messages are useless for UX: TestMode now has an on-screen toast (ScreenSpaceOverlay
  canvas, DontDestroyOnLoad, auto-hide).
- Fake-lobby precondition: user must be ON the online char-select screen (selfRef non-null);
  toast explains it.
- build.sh deploys to ALL r2modman profiles (yargen was silently missed in 0.2.0).

README note (user expectation):
- On the online char-select screen, cloned remote boxes stay EMPTY/INVISIBLE until a real remote
  joins or a fake-lobby test runs. "No visible change" there is expected — the fake-lobby test
  (on-screen BWF TEST button on that screen, or F8) is the way to SEE >4 players without friends.
- Keyboard probe: TestMode logs `keyboard probe: ...` once/sec while in menus when the state
  changes (Keyboard.current, enabled, anyKey activity, device count) — data for diagnosing dead
  F8. Buttons are the reliable input path.

## DO / DON'T (verified)

- TBD — add each verified in-game behavior here.
