# BoplWithFriends

Raises Bopl Battle's 4-player online limit — same idea as the ROUNDS mod
`RoundsWithFriends`, brought to Bopl: **up to 16 players in one online lobby.**

## IMPORTANT

- **Every player in the lobby must install this mod.** The vanilla wire protocol
  only has 4 player slots; this mod extends it, so unmodded clients can't join
  extended lobbies.
- The **host's** `MaxPlayers` setting is used for the match.
- Replays of matches with more than 4 players won't restore all players.

## Config

Use the "BWF Players" overlay on the main menu (cycle button) — it edits
`Bopl Battle/BepInEx/config/com.deeroot.boplwithfriends.cfg` (key `MaxPlayers`, 2–16, host value wins).

Note: on the online character-select screen, the cloned remote boxes stay blank until
a real remote joins or the fake-lobby test runs (the on-screen "BWF TEST" button on that
screen, or F8). "No visible change" there is expected, not a failure.

## Install

r2modman/Gale or manually drop `BoplWithFriends.dll` into `Bopl Battle/BepInEx/plugins/`.

## Build

```
./build.sh BoplWithFriends
```

Requires .NET SDK 8+ and a local Bopl Battle install.
