#!/usr/bin/env bash
# launch.sh i [extra unity args]  -> launches instance i in background
i=${1:?i}; shift
D="$HOME/bopl_test/inst$i"
PROTON="$HOME/.local/share/Steam/steamapps/common/Proton - Experimental/proton"
P="$HOME/bopl_test/pfx$i"
[ -d "$P" ] || cp -a --reflink=auto "$HOME/bopl_test/pfx" "$P"
export STEAM_COMPAT_DATA_PATH="$P"
export STEAM_COMPAT_CLIENT_INSTALL_PATH="$HOME/.local/share/Steam"
export SteamAppId=1686940 SteamGameId=1686940
export WINEDLLOVERRIDES="winhttp=n,b;winepulse.drv=d;winealsa.drv=d;wineoss.drv=d"
export PROTON_LOG=0
[ -n "${BWF_DISPLAY:-}" ] && export DISPLAY="$BWF_DISPLAY"
if [ "${BWF_NODISPLAY:-0}" = 1 ]; then
  unset DISPLAY WAYLAND_DISPLAY
  export WINEDLLOVERRIDES="$WINEDLLOVERRIDES;winex11.drv=d;winewayland.drv=d"
fi
cd "$D"
nohup "$PROTON" ${PROTON_VERB:-run} "$D/BoplBattle.exe" -screen-fullscreen 0 -logFile "Z:${D//\//\\}\\unity.log" "$@" > "$D/proton.out" 2>&1 &
echo $! > "$D/pid"
