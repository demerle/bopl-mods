#!/usr/bin/env bash
# killinst.sh i... : kill specific instances (pids by exact exe path, never matches this script)
for i in "$@"; do
  for pid in $(pgrep -f "bopl_test/inst$i/BoplBattle.exe"); do
    [ "$pid" != "$$" ] && grep -qa "inst$i/BoplBattle.exe" /proc/$pid/cmdline 2>/dev/null && ! grep -qa killinst /proc/$pid/cmdline && kill -9 "$pid" 2>/dev/null
  done
  WINEPREFIX=$HOME/bopl_test/pfx$i/pfx "$HOME/.local/share/Steam/steamapps/common/Proton - Experimental/files/bin/wineserver" -k 2>/dev/null
done
true
