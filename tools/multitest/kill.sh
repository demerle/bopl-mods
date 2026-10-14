#!/usr/bin/env bash
pkill -f 'bopl_test/inst[0-9]*/BoplBattle.exe' ; sleep 2
pkill -9 -f 'bopl_test/inst[0-9]*/BoplBattle.exe'
for p in $HOME/bopl_test/pfx*/pfx; do WINEPREFIX="$p" "$HOME/.local/share/Steam/steamapps/common/Proton - Experimental/files/bin/wineserver" -k 2>/dev/null; done
true
