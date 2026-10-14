#!/usr/bin/env bash
# mkinst.sh N  -> creates ~/bopl_test/inst1..N (hardlinked game + gbe dll + own BepInEx)
set -euo pipefail
N=${1:?N}
GAME="$HOME/.local/share/Steam/steamapps/common/Bopl Battle"
PROF="$HOME/.config/r2modmanPlus-local/BoplBattle/profiles/Default"
GBE="$HOME/bopl_test/gbe/release/regular/x64/steam_api64.dll"
for i in $(seq 1 "$N"); do
  D="$HOME/bopl_test/inst$i"
  if [ ! -d "$D" ]; then
    cp -al "$GAME" "$D"
    rm "$D/BoplBattle_Data/Plugins/x86_64/steam_api64.dll"
    cp "$GBE" "$D/BoplBattle_Data/Plugins/x86_64/steam_api64.dll"
    rm -f "$D/doorstop_config.ini" "$D/winhttp.dll"
    cp "$PROF/doorstop_config.ini" "$PROF/winhttp.dll" "$D/"
    cp -r "$PROF/BepInEx" "$D/BepInEx"
    rm -f "$D/BepInEx/LogOutput.log"
  fi
  S="$D/BoplBattle_Data/Plugins/x86_64/steam_settings"
  mkdir -p "$S"
  echo 1686940 > "$S/steam_appid.txt"
  cat > "$S/configs.user.ini" <<INI
[user::general]
account_name=BoplTest$i
account_steamid=$((76561197960287930 + i))
language=english
[user::saves]
local_save_path=./gse_saves
INI
  cat > "$S/configs.main.ini" <<INI
[main::general]
is_under_proton=1
[main::connectivity]
disable_lan_only=0
disable_networking=0
INI
done
echo ok
