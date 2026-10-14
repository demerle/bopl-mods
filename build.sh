#! /usr/bin/env bash
# Build a Bopl mod and prepare artifacts.
# Usage: ./build.sh [ModName]     (default: HelloBopl)
set -euo pipefail

MOD=${1:-HelloBopl}
DIR="$(cd "$(dirname "$0")" && pwd)"
PROJ="$DIR/src/$MOD/$MOD.csproj"
BIN="$DIR/src/$MOD/bin/Release/netstandard2.1"
OUT="$DIR/dist/$MOD"
GAME_PLUGINS="$HOME/.local/share/Steam/steamapps/common/Bopl Battle/BepInEx/plugins"

LOGDIR="${TMPDIR:-/tmp}/bopl_build"; mkdir -p "$LOGDIR"
dotnet build "$PROJ" -c Release 2>&1 | tee "$LOGDIR/$MOD.build.log" | grep -E ' error ' && echo "^ investigate" || true
[[ -f "$BIN/$MOD.dll" ]] || { echo "BUILD FAILED"; exit 1; }

# Thunderstore package: manifest.json + README + icon + plugins/<Mod>.dll — ship ONLY our dll
rm -rf "$OUT"; mkdir -p "$OUT/plugins"
cp "$BIN/$MOD.dll" "$OUT/plugins/"
cp "$DIR/src/$MOD/manifest.json" "$OUT/"
cp "$DIR/src/$MOD/README.md" "$OUT/"
cp "$DIR/src/$MOD/icon.png" "$OUT/"
MOD="$MOD" python3 - <<'EOF'
import os, zipfile
mod = os.environ["MOD"]
out = f"dist/{mod}/{mod}.zip"
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for f in ("manifest.json", "README.md", "icon.png"):
        z.write(f"dist/{mod}/{f}", f)
    z.write(f"dist/{mod}/plugins/{mod}.dll", f"plugins/{mod}.dll")
EOF
echo "== dist: $OUT ($MOD/$MOD.zip ready for Thunderstore upload / r2modman local import)"

# Friends package: BepInEx 5 + this mod, unzip straight into the game folder (no mod manager)
BEPINEX_PROFILE="$HOME/.config/r2modmanPlus-local/BoplBattle/profiles/Default"
if [[ "$MOD" == "BoplWithFriends" && -d "$BEPINEX_PROFILE/BepInEx/core" ]]; then
  FULL="$DIR/dist/$MOD-FullInstall"
  rm -rf "$FULL"; mkdir -p "$FULL/BepInEx/plugins" "$FULL/BepInEx/config"
  cp -r "$BEPINEX_PROFILE/BepInEx/core" "$FULL/BepInEx/"
  cp "$BEPINEX_PROFILE/winhttp.dll" "$BEPINEX_PROFILE/doorstop_config.ini" "$FULL/"
  [[ -f "$BEPINEX_PROFILE/.doorstop_version" ]] && cp "$BEPINEX_PROFILE/.doorstop_version" "$FULL/"
  cp "$OUT/plugins/$MOD.dll" "$FULL/BepInEx/plugins/"
  cp "$DIR/src/$MOD/INSTALL.txt" "$FULL/"
  (cd "$FULL" && python3 -c "
import os, zipfile
with zipfile.ZipFile('../$MOD-FullInstall.zip', 'w', zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk('.'):
        for f in files:
            p = os.path.join(root, f)
            z.write(p, os.path.relpath(p, '.'))
")
  echo "== friends package: $DIR/dist/$MOD-FullInstall.zip"
fi

# Local quick-test install (optional)
if [[ -d "$GAME_PLUGINS" ]]; then
  cp "$OUT/plugins/$MOD.dll" "$GAME_PLUGINS/"
  echo "== copied to $GAME_PLUGINS (restart the game; watch BepInEx/LogOutput.log)"
fi

# r2modman profile deploy (primary test path on this machine) — ALL profiles
PROFILES_ROOT="$HOME/.config/r2modmanPlus-local/BoplBattle/profiles"
shopt -s nullglob
for PROFILE_DIR in "$PROFILES_ROOT"/*/BepInEx/plugins; do
  cp "$OUT/plugins/$MOD.dll" "$PROFILE_DIR/Unknown-$MOD.dll"
  echo "== deployed to r2modman profile: $PROFILE_DIR/Unknown-$MOD.dll (restart the game)"
done
shopt -u nullglob
