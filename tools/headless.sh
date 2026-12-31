# Sourced by tools/run_tests.sh for --headless: a private copy of the game, started without a window or graphics.
# The copy has its own BepInEx, config.dat and Proton prefix (saves included), so nothing of the player's is written. The big files
# are links to the installed game: about 1 GB. Made on the first use, and again after a game update.

PLAYER_GAME="$GAME"
STEAM_ROOT="${STEAM_DIR:-$HOME/.local/share/Steam}"
APPS="$STEAM_ROOT/steamapps"
PROTON="${DOW4_PROTON:-$APPS/common/Proton - Experimental/proton}"
RUNTIME="${DOW4_RUNTIME:-$APPS/common/SteamLinuxRuntime_4/_v2-entry-point}"
COPIES="${HEADLESS_HOME:-${XDG_CACHE_HOME:-$HOME/.cache}/bh_headless}"
COPY="$COPIES/$COPY_NAME"
PREFIX="$COPY/compat"
NEED_GB=9       # free memory per game; one takes 7.5 to 8.5 GB
RESTART_GB="${RESTART_GB:-10}"   # a game that has grown past this (swap included) is started again for the next mission

# Every process of this copy (wineserver and wrappers too), told from the player's game by its Proton prefix. The wrappers
# name it in the first variable; the game itself only in the second, its first one says the installed game's prefix.
copy_pids() { grep -lszxF -e "STEAM_COMPAT_DATA_PATH=$PREFIX" -e "WINEPREFIX=$PREFIX/pfx/" /proc/[0-9]*/environ 2>/dev/null | cut -d/ -f3; }

# Game processes: those named in $1 "copies" (of any part) or "others" (the player's game, another bench).
games_of() {
    local p
    for p in $(pgrep '^DawnOfWar4'); do
        if grep -qszF "WINEPREFIX=$COPIES/" "/proc/$p/environ"; then [ "$1" = copies ] && echo "$p"
        else [ "$1" = others ] && echo "$p"; fi
    done
}

# Memory of these processes in MB, swapped parts included.
memory_mb() { local p; for p in "$@"; do cat "/proc/$p/status" 2>/dev/null; done | awk '/^Vm(RSS|Swap):/{s+=$2} END{print int(s/1024)}'; }

copy_is_current() {
    [ -f "$COPY/ready" ] && [ "$(stat -c '%s %Y' "$PLAYER_GAME/GameAssembly.dll")" = "$(cat "$COPY/ready")" ]
}

make_copy() {
    [ -d "$PLAYER_GAME/BepInEx/interop" ] || die "no BepInEx/interop in $PLAYER_GAME: start the game with BepInEx once"
    echo "== Making the private game copy in $COPY (about 1 GB)"
    local root f n
    root="$(cd "$PLAYER_GAME/.." && pwd)"
    rm -rf "$COPY/ready" "$COPY/game"
    mkdir -p "$GAME/BepInEx/config" "$GAME/BepInEx/plugins"
    for f in "$root"/*; do
        n="$(basename "$f")"
        case "$n" in
            "$(basename "$PLAYER_GAME")") ;;
            Config) cp -r "$f" "$COPY/game/" || return 1 ;;   # the game writes its settings there
            *) ln -s "$f" "$COPY/game/$n" || return 1 ;;
        esac
    done
    for f in "$PLAYER_GAME"/* "$PLAYER_GAME"/.[!.]*; do
        n="$(basename "$f")"
        [ -e "$f" ] || continue
        if [ "$n" = BepInEx ]; then
            for n in core interop unity-libs cache patchers; do [ -d "$f/$n" ] && { cp -r "$f/$n" "$GAME/BepInEx/" || return 1; }; done
            cp "$f"/config/*.cfg "$GAME/BepInEx/config/" 2>/dev/null
        elif [ "$n" = doorstop_config.ini ]; then cp "$f" "$GAME/" || return 1
        elif [ -d "$f" ]; then ln -s "$f" "$GAME/$n" || return 1
        else ln "$f" "$GAME/$n" 2>/dev/null || cp "$f" "$GAME/$n" || return 1   # hard links: a program finds its folder from its own path
        fi
    done
    [ -f "$BEP/config/BepInEx.cfg" ] && sed -i '/^\[Logging.Console\]/,/^\[/s/^Enabled = .*/Enabled = false/' "$BEP/config/BepInEx.cfg"
    [ -d "$PREFIX" ] || cp -a "$APPS/compatdata/$APPID" "$PREFIX" || return 1
    stat -c '%s %Y' "$PLAYER_GAME/GameAssembly.dll" > "$COPY/ready"
}

headless_check() {
    [ -x "$RUNTIME" ] && [ -f "$PROTON" ] || die "Proton or the Steam runtime not found (DOW4_PROTON, DOW4_RUNTIME)"
    pgrep -x steam >/dev/null || die "Steam isn't running"
    [ -z "$(games_of others)" ] || die "another Dawn of War IV is running: a headless game beside it could slow it down. Close it first (a harness game: tools/run_tests.sh --stop)."
    # What our other parts already use counts as theirs, so a part can still start beside them.
    local free
    free=$(( $(awk '/^MemAvailable:/{print int($2/1024)}' /proc/meminfo) + $(memory_mb $(games_of copies)) ))
    [ "$free" -ge $(( NEED_GB * 1024 * PARTS )) ] || die "$(( free / 1024 )) GB of memory free: $PARTS headless game(s) need $(( NEED_GB * PARTS )) GB"
}

start_headless() {
    local v clean=()
    while IFS= read -r v; do clean+=(-u "$v"); done < <(compgen -e | grep -E '^(LD_|PYTHON)')
    # 9>&-: the game must not keep this script's lock.
    (cd "$GAME" && exec setsid env "${clean[@]}" SteamAppId="$APPID" SteamGameId="$APPID" WINEDLLOVERRIDES='winhttp=n,b' \
        STEAM_COMPAT_APP_ID="$APPID" STEAM_COMPAT_PROTON=1 STEAM_COMPAT_CLIENT_INSTALL_PATH="$STEAM_ROOT" STEAM_COMPAT_DATA_PATH="$PREFIX" \
        STEAM_COMPAT_INSTALL_PATH="$COPY/game" STEAM_COMPAT_LIBRARY_PATHS="$APPS" STEAM_COMPAT_MOUNTS="$(dirname "$PROTON"):$(dirname "$PLAYER_GAME"):$COPY" \
        STEAM_COMPAT_TOOL_PATHS="$(dirname "$PROTON"):$(dirname "$RUNTIME")" STEAM_COMPAT_SHADER_PATH="$APPS/shadercache/$APPID" \
        "$RUNTIME" --verb=waitforexitandrun -- "$PROTON" waitforexitandrun "$GAME/DawnOfWar4.exe" -batchmode -nographics -logFile "Z:$COPY/game.txt") \
        >/dev/null 2>&1 </dev/null 9>&- &
}

# Nothing in the copy is worth a clean exit, which takes 10 to 19 s.
stop_headless() {
    local p i
    for p in $(copy_pids); do kill "$p" 2>/dev/null; done
    for i in $(seq 1 20); do [ -z "$(copy_pids)" ] && return; sleep 0.5; done
    for p in $(copy_pids); do kill -9 "$p" 2>/dev/null; done
    sleep 1
}
