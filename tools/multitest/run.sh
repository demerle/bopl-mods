#!/usr/bin/env bash
# run.sh NAME N [MAXPLAYERS] -- env passthrough: TEAMS CHURN LEAVE_I LEAVE_ROUND NOINPUT_I
set -euo pipefail
NAME=${1:?name}; N=${2:?N}; MAXP=${3:-$N}
S=$HOME/bopl_test/scripts
$S/kill.sh >/dev/null 2>&1 || true
$S/mkinst.sh "$N" >/dev/null
pkill -f "scripts/[h]idewin" || true
nohup $S/hidewin.sh >/dev/null 2>&1 &
# XWayland allows ~256 X clients and each Wine instance holds ~20: instances 9+ go to a nested server
if { [ "$N" -gt 8 ] || [ "${MANUAL_I:-0}" != 0 ]; } && [ ! -S /tmp/.X11-unix/X7 ]; then
  nohup Xwayland :7 -geometry 1280x720 >/dev/null 2>&1 &
  sleep 2
fi
RUN=$HOME/bopl_test/runs/$NAME
rm -rf "$RUN"; mkdir -p "$RUN"
DLL=${DLL:-$HOME/bopl_test/build_at/BoplWithFriends.dll}
for i in $(seq 1 "$N"); do
  D=$HOME/bopl_test/inst$i
  cp "$DLL" "$D/BepInEx/plugins/Unknown-BoplWithFriends.dll"
  sed -i '/\[Logging.Console\]/,/^Enabled/ s/^Enabled = true/Enabled = false/' "$D/BepInEx/config/BepInEx.cfg"
  sed -i "s/^MaxPlayers = .*/MaxPlayers = $MAXP/" "$D/BepInEx/config/com.deeroot.boplwithfriends.cfg"
  rm -f "$D/BepInEx/LogOutput.log" "$D/unity.log"
done
for i in $(seq 1 "$N"); do
  role=client; [ "$i" = 1 ] && role=host
  shots=0; [ "$i" -le 2 ] && shots=1
  leave=0; [ "${LEAVE_I:-0}" = "$i" ] && leave=${LEAVE_ROUND:-3}
  noin=0; [ "${NOINPUT_I:-0}" = "$i" ] && noin=1
  W=480; H=270; [ "$shots" = 1 ] && { W=1280; H=720; }
  DSP=""; [ "$i" -gt 8 ] && DSP=:7
  MAN=0; if [ "${MANUAL_I:-0}" = "$i" ]; then DSP=:7; MAN=1; shots=1; W=1280; H=720; EXTRA=""; fi
  EXTRA=""; ND=0; [ "${HEADLESS:-0}" = 1 ] && [ "$shots" = 0 ] && { EXTRA="-batchmode -nographics"; ND=1; }
  BWF_AT_MANUAL=$MAN BWF_DISPLAY=$DSP BWF_NODISPLAY=0 BWF_AT_INDEX=$i BWF_AT_ROLE=$role BWF_AT_N=$N BWF_AT_DIR="Z:${RUN//\//\\}" BWF_AT_SEED=$((RANDOM)) \
  BWF_AT_TEAMS=${TEAMS:-0} BWF_AT_CHURN=${CHURN:-1} BWF_AT_ABSEL=${ABSEL:-0} BWF_AT_LEAVE=$leave BWF_AT_NOINPUT=$noin BWF_AT_SHOTS=$shots \
    $S/launch.sh "$i" -screen-width $W -screen-height $H $EXTRA
  sleep ${STAGGER:-2}
done
echo "launched $N into $RUN"
