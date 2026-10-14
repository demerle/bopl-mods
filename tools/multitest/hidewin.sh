#!/usr/bin/env bash
# keeps every test-game window on the hidden special workspace
while true; do
  hyprctl clients -j | python3 -c "
import sys,json
for c in json.load(sys.stdin):
    if (c['class'].startswith('steam_app_1686940') or c['title'].startswith('Xwayland on :7')) and c['workspace']['name']!='special:bopltest':
        print(c['address'])" | while read -r a; do hyprctl dispatch movetoworkspacesilent "special:bopltest,address:$a" >/dev/null; done
  sleep 0.5
done
