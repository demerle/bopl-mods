# BoplWithFriends

Raises Bopl Battle's 4-player online limit: **up to 16 players in one online lobby.**
Same idea as the ROUNDS mod `RoundsWithFriends`.

## IMPORTANT

- **Every player in the lobby must install this mod, same version.** The vanilla wire
  protocol only has 4 player slots; this mod extends it.
- The **host** picks the lobby size (main menu overlay, "cycle": 4 → 8 → 16) *before*
  friends join — changing it recreates the lobby. Friends' games adapt to the host's
  lobby size automatically.

## Install

- **r2modman / Thunderstore**: install `BoplWithFriends` (pulls in BepInExPack).
- **Manual (no mod manager)**: unzip `BoplWithFriends-FullInstall.zip` into the game
  folder (next to `BoplBattle.exe`). It contains BepInEx 5 + this mod. On Linux/Steam
  Deck also set the launch option `WINEDLLOVERRIDES="winhttp=n,b" %command%`.

Config: `<BepInEx>/config/com.deeroot.boplwithfriends.cfg`, key `MaxPlayers` (2–16,
default 8). With r2modman the BepInEx folder lives in the r2modman profile, not the
game folder.

## What's tested

Automated multi-instance runs (real lobbies, real P2P sockets, every peer's simulation
checksummed and compared) at 2, 4, 6, 8 and 16 players: lobby join, ready-up, start,
many rounds with ability changes between rounds, free-for-all and team modes, a player
quitting mid-match. No desyncs, no simulation exceptions.

## Known limits

- Replays only keep 4 players.
- Local (couch) play stays at 4.
- The big "WINNERS!!" art on a team win shows at most 3 faces (the score row below
  shows every winner).
- The "test" / "BWF TEST" buttons start a solo fake match for debugging; they hide
  themselves once real players are in your lobby.

## Build

```
./build.sh BoplWithFriends
```

Requires .NET SDK 8+ and a local Bopl Battle install.
