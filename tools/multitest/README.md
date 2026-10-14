# Multi-instance lobby test harness (BoplWithFriends)

Runs N Bopl Battle instances on one Linux machine against the gbe_fork Steam emulator,
each with its own SteamID, Proton prefix and BepInEx, driven by the autotest build of the
mod (`AutoTest.cs`, compiled with `-p:DefineConstants=BWF_AUTOTEST`). Everything lives in
`~/bopl_test/` (instances `inst<i>`, prefixes `pfx<i>`, runs `runs/<name>`); the real
Steam install is never modified. See docs/development-notes.md for the gotchas.

Setup (once): extract gbe_fork's Windows release to `~/bopl_test/gbe/`, copy the game's
Proton prefix to `~/bopl_test/pfx`, copy these scripts to `~/bopl_test/scripts/`.

```
dotnet build src/BoplWithFriends -c Release -p:DefineConstants=BWF_AUTOTEST -o ~/bopl_test/build_at
~/bopl_test/scripts/run.sh <name> <N> [MaxPlayers]     # env: TEAMS, LEAVE_I/LEAVE_ROUND, ABSEL,
                                                       #      HEADLESS=1, MANUAL_I (real input on :7)
python3 ~/bopl_test/scripts/diffcs.py ~/bopl_test/runs/<name>   # per-tick checksum comparison
~/bopl_test/scripts/kill.sh
```
Windows go to the hidden Hyprland workspace `special:bopltest`; screenshots land in
`runs/<name>/shots/`; write a label into `runs/<name>/snap.txt` for an on-demand state dump.
