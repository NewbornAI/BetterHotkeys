#!/usr/bin/env bash
# Run Better Hotkeys in-game test specs (mod/BetterHotkeys.Tests/specs/*.json) in Dawn of War IV.
#
#   tools/run_tests.sh [--quit] [--all] [spec-name-or-path ...]   run the specs (none given: specs/*.json)
#   tools/run_tests.sh --stop                                     quit the harness game and restore everything
#
# The game is launched once and left running (harness idle) after a call: the next call reuses it, and so does a
# rebuild (the test host swaps the new BetterHotkeys.dll / test plugin into the running game; only a changed test
# host itself means quitting and relaunching). --quit closes it at the end of this call; --stop closes it now. An
# idle harness game quits by itself after IDLE_QUIT seconds (default 1800); the next call then restores the session.
# --keep is accepted and does nothing (it is the default).
#
# Missions: the specs are split into missions, run one after another in the same game. Specs with the same arena
# settings (scenario, factions, heroes, slots, AI, fog, difficulty, seed) share one mission (each spawns its own
# units at its own spot); a spec in specs/isolated/, or with "ownMission": true, always gets a mission of its own. So a call can mix factions
# and isolated specs; each new mission is a fresh skirmish, never a relaunch: the harness starts it from inside the
# running one (about 3 s of loading). MISSION_SWITCH=menu goes through the main menu instead (about 60 s), as
# before. --all adds specs/isolated/*.json to the default set.
#
# --headless: no window and no graphics, in a private copy of the game (tools/headless.sh); the installed game and the
# player's files aren't used. The game is closed at the end (--keep leaves it running for the next headless call).
# Specs with "needsGraphics": true are skipped and listed; there are no screenshots.
# --part 1/2, --part 2/2: only that half of the specs, in a copy of its own, so both can run at the same time:
#   tools/run_tests.sh --headless --all --part 1/2 & tools/run_tests.sh --headless --all --part 2/2 & wait
#
# FAIL_PATCHES="Patch_X,Patch_Y" tools/run_tests.sh specs/patch_failure/... : the installation of these Harmony patch
# classes fails, as after a game update. Always a launch of its own, and the game is closed at the end of the call.
#
# The player's Better Hotkeys folder (profile.json, cards.json) is never written by tests: while a batch runs, the
# mod uses BetterHotkeys.Tests/profile; when the harness is idle, the left-running game is the player's again (their
# profile, and editor changes saved to it). A session (first launch .. game closed) keeps a dated copy of that
# folder in ~/.cache/bh_tests_backups (the last 10) and never restores it over the player's later edits. It backs
# up the cfg and LogOutput.log and restores them when it ends; config.dat is checksummed. For a launch, only the
# test host is in BepInEx/plugins (BetterHotkeys.dll is taken out so BepInEx doesn't load the mod itself); the
# builds go to BepInEx/config/BetterHotkeys.Tests/host/. Once the game has loaded the host, the host leaves
# BepInEx/plugins and the latest BetterHotkeys.dll goes back there.
# Results: mod/BetterHotkeys.Tests/results/<time>/ (summary.txt, results.json, LogOutput.log); with several
# missions, summary.txt totals them and each mission has its own folder <nn>-<label>/.
# The game sometimes crashes while loading the arena, before any test runs: when it exits by itself in a phase
# before Tests, the same mission is relaunched (LOAD_RETRIES per mission, default 2; the crashed log is kept as
# LogOutput-crash<n>.log). A crash during the tests is reported, never retried; the next mission relaunches.
#
# Safety: a DawnOfWar4.exe without a live harness heartbeat is the player's game: the script refuses to run,
# touches nothing, kills nothing. It only kills game processes it launched itself (recorded in the session).
set -uo pipefail

# --headless and --part decide which game everything below is about.
HEADLESS=0; PART=1; PARTS=1; KEEP=0
args=()
while [ $# -gt 0 ]; do
    case "$1" in
        --headless) HEADLESS=1 ;;
        --keep) KEEP=1 ;;
        --part) [[ "${2:-}" =~ ^([1-9])/([1-9])$ ]] && [ "${BASH_REMATCH[1]}" -le "${BASH_REMATCH[2]}" ] || { echo "run_tests: --part needs something like 1/2" >&2; exit 2; }
                PART="${BASH_REMATCH[1]}"; PARTS="${BASH_REMATCH[2]}"; shift ;;
        *) args+=("$1") ;;
    esac
    shift
done
set -- ${args[@]+"${args[@]}"}
[ "$PARTS" -eq 1 ] || [ "$HEADLESS" -eq 1 ] || { echo "run_tests: --part only works with --headless" >&2; exit 2; }

REPO="$(cd "$(dirname "$0")/.." && pwd)"
GAME="${GAME_DIR:-$HOME/.local/share/Steam/steamapps/common/DawnOfWar4/DawnOfWar4}"
APPID=2272360
die() { echo "run_tests: $*" >&2; exit 2; }
if [ $HEADLESS -eq 1 ]; then
    COPY_NAME="$PART"
    . "$REPO/tools/headless.sh"
    GAME="$COPY/game/$(basename "$PLAYER_GAME")"
fi
BEP="$GAME/BepInEx"
PLUGINS="$BEP/plugins"
TESTDIR="$BEP/config/BetterHotkeys.Tests"
MODCFG_DIR="$BEP/config/BetterHotkeys"
MODCFG="$BEP/config/dow4.betterhotkeys.cfg"
CONFIG_DAT="$GAME/../Config/config.dat"
DOTNET="${DOTNET:-$HOME/.dotnet/dotnet}"
TIMEOUT="${RUN_TIMEOUT:-1500}"   # per mission, seconds, launch included
IDLE_QUIT="${IDLE_QUIT:-1800}"   # an idle harness game quits after this many seconds (0: never)
FAIL_PATCHES="${FAIL_PATCHES:-}"  # test host: patch classes whose installation must fail
MISSION_SWITCH="${MISSION_SWITCH:-direct}" # direct | menu: how the harness goes from one mission to the next
LOAD_RETRIES="${LOAD_RETRIES:-2}" # relaunches when the game dies before the tests start (it sometimes crashes loading the arena)
SPECS_DIR="$REPO/mod/BetterHotkeys.Tests/specs"
OUT_ROOT="$REPO/mod/BetterHotkeys.Tests/results"
SESSION="${XDG_CACHE_HOME:-$HOME/.cache}/bh_tests_session"
BUILD_LOCK="$SESSION.build.lock"
[ $HEADLESS -eq 1 ] && SESSION="$SESSION-headless-$PART"
MOD_DLL="$REPO/mod/BetterHotkeys/bin/Release/net6.0/BetterHotkeys.dll"
TEST_DLL="$REPO/mod/BetterHotkeys.Tests/bin/Release/net6.0/BetterHotkeys.Tests.dll"
HOST_DLL="$REPO/mod/BetterHotkeys.TestHost/bin/Release/net6.0/BetterHotkeys.TestHost.dll"
HOSTDIR="$TESTDIR/host"

sum() { [ -e "$1" ] && sha256sum "$1" | cut -d' ' -f1 || echo absent; }

# Game processes (the exe under Proton and its Steam/Proton wrappers), not shells whose command line mentions it.
game_pids() {
    local p
    if [ $HEADLESS -eq 1 ]; then copy_pids; return; fi
    for p in $(pgrep -f 'DawnOfWar4\.exe'); do
        case "$(cat /proc/$p/comm 2>/dev/null)" in bash|sh|dash|zsh|grep|pgrep|timeout|tail|sed|"") continue ;; esac
        # A headless game is neither the player's nor this session's.
        grep -qszE "^(STEAM_COMPAT_DATA_PATH|WINEPREFIX)=${HEADLESS_HOME:-${XDG_CACHE_HOME:-$HOME/.cache}/bh_headless}/" "/proc/$p/environ" && continue
        echo "$p"
    done
}

# The harness heartbeat (status.json, rewritten every 2 s by the test plugin):
# "<age seconds> <testDll> <modDll> <phase> <hostDll or ->".
heartbeat() {
    python3 -I - "$TESTDIR/status.json" <<'EOF'
import json, sys, time
try:
    s = json.load(open(sys.argv[1]))
    print(int(time.time() - s["time"]), s.get("testDll"), s.get("modDll"), s.get("phase"), s.get("hostDll") or "-")
except Exception:
    print("9999 - - - -")
EOF
}
harness_alive() { [ "$(heartbeat | cut -d' ' -f1)" -lt 15 ] 2>/dev/null; }

session_start() {
    mkdir -p "$SESSION"
    if [ $HEADLESS -eq 0 ] && [ -d "$MODCFG_DIR" ]; then # a copy has no profile of the player's
        local keep="${XDG_CACHE_HOME:-$HOME/.cache}/bh_tests_backups"
        mkdir -p "$keep" && tar -C "$BEP/config" -cf "$keep/$(date +%Y%m%d-%H%M%S).tar" BetterHotkeys
        ls -1t "$keep"/*.tar 2>/dev/null | tail -n +11 | xargs -r rm -f
    fi
    [ -f "$MODCFG" ] && cp -p "$MODCFG" "$SESSION/cfg"
    [ -f "$BEP/LogOutput.log" ] && cp -p "$BEP/LogOutput.log" "$SESSION/LogOutput.log"
    {
        echo "CONFIG_DAT_SUM=$(sum "$CONFIG_DAT")"
        echo "PROFILE_SUM=$(sum "$MODCFG_DIR/profile.json")"
        echo "CFG_SUM=$(sum "$MODCFG")"
    } > "$SESSION/sums"
    : > "$SESSION/pids"
}

# End of a session: our game must be gone. Restores the player's files and checks them.
session_end() {
    [ -d "$SESSION" ] || return 0
    rm -f "$PLUGINS/BetterHotkeys.Tests.dll" "$PLUGINS/BetterHotkeys.TestHost.dll"
    [ -f "$PLUGINS/BetterHotkeys.dll" ] || cp "$MOD_DLL" "$PLUGINS/BetterHotkeys.dll"
    rm -rf "$TESTDIR"
    [ -f "$SESSION/cfg" ] && cp -p "$SESSION/cfg" "$MODCFG"
    [ -f "$SESSION/LogOutput.log" ] && cp -p "$SESSION/LogOutput.log" "$BEP/LogOutput.log"
    # shellcheck disable=SC1091
    . "$SESSION/sums"
    local bad=0
    [ "$(sum "$CONFIG_DAT")" = "$CONFIG_DAT_SUM" ] || { echo "run_tests: ERROR config.dat changed!" >&2; bad=1; }
    # Tests never write the player's profile: a change is theirs (edited in the left-running game), kept.
    [ $HEADLESS -eq 1 ] || [ "$(sum "$MODCFG_DIR/profile.json")" = "$PROFILE_SUM" ] || echo "== profile.json changed during the session (editor changes): kept. Copy from the session start in ~/.cache/bh_tests_backups."
    [ "$(sum "$MODCFG")" = "$CFG_SUM" ] || { echo "run_tests: ERROR cfg differs after restore" >&2; bad=1; }
    rm -rf "$SESSION"
    if [ $bad -ne 0 ]; then :
    elif [ $HEADLESS -eq 1 ]; then echo "== Session ended: headless game closed."
    else echo "== Session ended: game closed, test plugin removed, cfg and log restored, profile kept, config.dat unchanged."; fi
    return $bad
}

# Stop our harness game: a quit request, then (only our recorded pids) kill.
stop_our_game() {
    if [ $HEADLESS -eq 1 ]; then stop_headless; return; fi
    if harness_alive; then
        printf '{"Id":"quit-%s","Quit":true}\n' "$(date +%s%N)" > "$TESTDIR/run.json.tmp" && mv "$TESTDIR/run.json.tmp" "$TESTDIR/run.json"
        for _ in $(seq 1 30); do [ -z "$(game_pids)" ] && break; sleep 2; done
    fi
    local p
    for p in $(cat "$SESSION/pids" 2>/dev/null); do kill -0 "$p" 2>/dev/null && { echo "run_tests: stopping our game process $p"; kill "$p"; }; done
    for _ in $(seq 1 15); do [ -z "$(game_pids)" ] && break; sleep 2; done
    for p in $(cat "$SESSION/pids" 2>/dev/null); do kill -0 "$p" 2>/dev/null && kill -9 "$p"; done
    sleep 2
}

# The builds the test host loads; a new generation id makes a running host swap them in.
stage_builds() {
    mkdir -p "$HOSTDIR"
    local f
    for f in "$MOD_DLL" "$TEST_DLL" "${MOD_DLL%.dll}.pdb" "${TEST_DLL%.dll}.pdb"; do
        [ -f "$f" ] && cp "$f" "$HOSTDIR/$(basename "$f").tmp" && mv "$HOSTDIR/$(basename "$f").tmp" "$HOSTDIR/$(basename "$f")"
    done
    rm -f "$HOSTDIR/fail_patches"
    [ -n "$FAIL_PATCHES" ] && printf '%s' "$FAIL_PATCHES" > "$HOSTDIR/fail_patches"
    date +%s%N > "$HOSTDIR/generation.tmp" && mv "$HOSTDIR/generation.tmp" "$HOSTDIR/generation"
}

# A launch: only the test host in BepInEx/plugins.
install_host() {
    rm -f "$PLUGINS/BetterHotkeys.dll" "$PLUGINS/BetterHotkeys.Tests.dll"
    cp "$HOST_DLL" "$PLUGINS/BetterHotkeys.TestHost.dll"
}

# The game has loaded the host: plugins back to the player's set (with the latest mod build).
uninstall_host() {
    rm -f "$PLUGINS/BetterHotkeys.TestHost.dll"
    cp "$MOD_DLL" "$PLUGINS/BetterHotkeys.dll"
}

# One caller at a time: the harness game, its run.json and the session are shared (several agents may call this).
# The build closes 9: its compiler server stays up for minutes and would keep the lock.
exec 9>"$SESSION.lock"
if ! flock -n 9; then
    echo "== Another tools/run_tests.sh is using the harness game: waiting for it to finish"
    flock 9
fi

if [ $HEADLESS -eq 1 ] && [ "${1:-}" != "--stop" ] && ! copy_is_current; then
    [ -n "$(game_pids)" ] && stop_our_game
    # Its files are replaced as a whole: nothing of an older session is left to restore.
    rm -rf "$SESSION"
    make_copy || die "couldn't make the game copy"
fi
[ -d "$BEP" ] || die "BepInEx not found in $GAME"
[ -f "$CONFIG_DAT" ] || die "config.dat not found at $CONFIG_DAT"

# --- what is running? ---
running="$(game_pids)"
ours=0
if [ -n "$running" ]; then
    if [ -d "$SESSION" ] && harness_alive; then ours=1
    elif [ $HEADLESS -eq 1 ]; then echo "== Stopping a headless game that no longer answers"; stop_our_game; [ -d "$SESSION" ] && session_end
    else die "Dawn of War IV is running (pid $(echo $running)) without the test harness: that is the player's game. Not touching anything."; fi
elif [ -d "$SESSION" ]; then
    echo "run_tests: a previous session wasn't closed (game gone): restoring it first."
    session_end || exit 2
fi

if [ "${1:-}" = "--stop" ]; then
    [ $ours -eq 1 ] && stop_our_game
    [ -n "$(game_pids)" ] && die "game still running; session left open"
    session_end; exit $?
fi
QUIT=0
[ $HEADLESS -eq 1 ] && [ $KEEP -eq 0 ] && QUIT=1
ALL=0
while [ $# -gt 0 ]; do
    case "$1" in
        --quit) QUIT=1; shift ;;
        --all) ALL=1; shift ;;
        *) break ;;
    esac
done

# --- specs ---
specs=()
if [ $# -eq 0 ]; then
    for f in "$SPECS_DIR"/*.json; do specs+=("$f"); done
    [ $ALL -eq 1 ] && for f in "$SPECS_DIR"/isolated/*.json; do specs+=("$f"); done
else
    for a in "$@"; do
        if [ -f "$a" ]; then specs+=("$(cd "$(dirname "$a")" && pwd)/$(basename "$a")")
        elif [ -f "$SPECS_DIR/$a.json" ]; then specs+=("$SPECS_DIR/$a.json")
        else die "no spec '$a'"; fi
    done
fi
[ ${#specs[@]} -gt 0 ] || die "no specs"
if [ $HEADLESS -eq 1 ]; then
    mine=(); skipped=(); n=0
    for f in "${specs[@]}"; do
        if grep -qE '^  "needsGraphics": *true' "$f"; then skipped+=("$(basename "$f" .json)"); continue; fi
        [ $(( n % PARTS )) -eq $(( PART - 1 )) ] && mine+=("$f")
        n=$((n + 1))
    done
    [ ${#skipped[@]} -gt 0 ] && echo "== SKIPPED, they need graphics (run them without --headless): ${skipped[*]}"
    [ ${#mine[@]} -gt 0 ] || die "no spec left for a headless run"
    specs=("${mine[@]}")
    headless_check
fi

echo "== Building"
exec 8>"$BUILD_LOCK"; flock 8 # two parts build the same files
log="$(mktemp)"
for proj in BetterHotkeys.Tests/BetterHotkeys.Tests.csproj BetterHotkeys.TestHost/BetterHotkeys.TestHost.csproj; do
    "$DOTNET" build -c Release "$REPO/mod/$proj" -v q -nologo >"$log" 2>&1 8>&- 9>&- \
        || { cat "$log"; rm -f "$log"; die "build failed ($proj)"; }
done
rm -f "$log"
[ -f "$MOD_DLL" ] && [ -f "$TEST_DLL" ] && [ -f "$HOST_DLL" ] || die "build outputs missing"
if [ $HEADLESS -eq 1 ]; then # this run's own builds: the other part may build again
    builds="$SESSION.builds"; rm -rf "$builds"; mkdir -p "$builds"
    for f in "$MOD_DLL" "$TEST_DLL" "$HOST_DLL"; do cp "$f" "$builds/"; [ -f "${f%.dll}.pdb" ] && cp "${f%.dll}.pdb" "$builds/"; done
    MOD_DLL="$builds/$(basename "$MOD_DLL")"; TEST_DLL="$builds/$(basename "$TEST_DLL")"; HOST_DLL="$builds/$(basename "$HOST_DLL")"
fi
exec 8>&-

# --- reuse our game, or (re)launch ---
if [ -n "$FAIL_PATCHES" ]; then
    QUIT=1 # never leave a game with missing patches to the next call
    if [ $ours -eq 1 ]; then
        stop_our_game
        [ -n "$(game_pids)" ] && die "couldn't stop our game"
        ours=0
    fi
fi
if [ $ours -eq 1 ]; then
    read -r _ hb_test hb_mod hb_phase hb_host <<<"$(heartbeat)"
    if [ "$hb_test" = "$(sum "$TEST_DLL")" ] && [ "$hb_mod" = "$(sum "$MOD_DLL")" ]; then
        echo "== Reusing the running harness game (same dlls)"
    elif [ "$hb_host" = "$(sum "$HOST_DLL")" ] && [ "$hb_phase" = Idle ]; then
        echo "== New builds: the test host swaps them into the running game"
        stage_builds
        t0=$(date +%s)
        until read -r _ hb_test hb_mod _ _ <<<"$(heartbeat)"; [ "$hb_test" = "$(sum "$TEST_DLL")" ] && [ "$hb_mod" = "$(sum "$MOD_DLL")" ]; do
            [ $(( $(date +%s) - t0 )) -lt 60 ] || break
            [ -z "$(game_pids)" ] && break
            sleep 1
        done
        if [ "$hb_test" = "$(sum "$TEST_DLL")" ] && [ "$hb_mod" = "$(sum "$MOD_DLL")" ]; then
            echo "   reloaded in $(( $(date +%s) - t0 )) s"
            cp "$MOD_DLL" "$PLUGINS/BetterHotkeys.dll"
        else
            echo "== The host didn't load the new builds within 60 s: quitting the game to relaunch"
            stop_our_game
            [ -n "$(game_pids)" ] && die "couldn't stop our game"
            ours=0
        fi
    else
        echo "== Can't reload into the running game (phase $hb_phase, its host ${hb_host:0:12}, built host $(sum "$HOST_DLL" | cut -c1-12)): quitting it to relaunch"
        stop_our_game
        [ -n "$(game_pids)" ] && die "couldn't stop our game"
        ours=0
    fi
fi
launched=0
if [ $ours -eq 0 ]; then
    [ -d "$SESSION" ] || session_start
    rm -rf "$TESTDIR"; mkdir -p "$TESTDIR"
    stage_builds
    install_host
    launched=1
fi

id="$(date +%Y%m%d-%H%M%S)"
[ $HEADLESS -eq 1 ] && id="$id-headless"
[ $PARTS -gt 1 ] && id="$id-$PART"
out="$OUT_ROOT/$id"
mkdir -p "$out"
MDIR="$(mktemp -d)"
trap 'rm -rf "$MDIR"' EXIT

# Missions: specs grouped by the settings the first spec of a request decides; isolated specs alone.
# Writes $MDIR/<nn>.json (a run request without its id) and prints "<nn> <label> <spec names>" per mission.
plan="$(python3 -I - "$MDIR" "$IDLE_QUIT" "$MISSION_SWITCH" "${specs[@]}" <<'EOF'
import json, sys, os
mdir, idle, switch, paths = sys.argv[1], int(sys.argv[2]), sys.argv[3], sys.argv[4:]
def get(d, k, default=None):
    for kk, v in (d or {}).items():
        if kk.lower() == k.lower(): return v
    return default
tests = []
for p in paths:
    t = json.load(open(p))
    tests.append((p, t))
# "order" (default 50) then name: tests that change slot-wide state (e.g. the Noosphere level) go last.
tests.sort(key=lambda pt: (get(pt[1], "order", 50), get(pt[1], "name", "")))
A = {"playerSlot": 1, "playerFaction": "AdeptusMechanicus", "playerHero": None, "enemySlot": 2,
     "enemyFaction": "Necron", "enemyHero": None, "aiOff": True, "fogOff": True, "removeEnemyArmy": True}
T = {"scenario": "HiveCity_HighStratum_mp_2p_01", "difficulty": "Normal", "seed": 12345}
def key(p, t):
    if os.sep + "isolated" + os.sep in p: return ("isolated", p)
    if get(t, "ownMission"): return ("own", p)
    a = get(t, "arena", {})
    k = tuple(str(get(t, f, d)).lower() for f, d in T.items()) + tuple(str(get(a, f, d)).lower() for f, d in A.items())
    return ("shared",) + k
groups = {}
for p, t in tests:
    groups.setdefault(key(p, t), []).append(t)
order = sorted(groups, key=lambda k: k[0] == "isolated")  # stable: shared missions first, then isolated ones
for n, k in enumerate(order, 1):
    ts = groups[k]
    if len(ts) == 1: label = get(ts[0], "name", "test")
    else:
        a = get(ts[0], "arena", {})
        label = f'{get(a, "playerFaction", A["playerFaction"])}-vs-{get(a, "enemyFaction", A["enemyFaction"])}'
    nn = f"{n:02d}"
    with open(os.path.join(mdir, nn + ".json"), "w") as f:
        json.dump({"KeepAlive": True, "IdleQuitSeconds": idle, "MissionSwitch": switch, "Tests": ts}, f, indent=1)
    print(nn, label, " ".join(get(t, "name", "?") for t in ts))
EOF
)" || die "couldn't plan the missions"
mapfile -t missions <<<"$plan"
nmis=${#missions[@]}
echo "== Run $id: ${#specs[@]} spec(s) in $nmis mission(s)"
printf '%s\n' "${missions[@]}" | while read -r nn label names; do echo "   mission $nn ($label): $names"; done
PLAYER_PROFILE_BEFORE="$(sum "$MODCFG_DIR/profile.json")"

launch_game() {
    if [ $HEADLESS -eq 1 ]; then
        echo "   launching a private copy of Dawn of War IV without a window..."
        start_headless
    else
        echo "   launching Dawn of War IV through Steam (it takes over the screen)..."
        steam -applaunch "$APPID" >/dev/null 2>&1 &
    fi
    local t0; t0=$(date +%s)
    while [ -z "$(game_pids)" ] && [ $(( $(date +%s) - t0 )) -lt 180 ]; do sleep 2; done
    pids="$(game_pids | tr '\n' ' ')"
    [ -n "$pids" ] || { session_end; die "the game didn't start within 180 s"; }
    echo "$pids" > "$SESSION/pids"
    echo "   game running (pid $pids)"
}

# One mission's request: $1 = mission number, $2 = request id.
write_request() {
python3 -I - "$MDIR/$1.json" "$TESTDIR/run.json" "$2" <<'EOF'
import json, sys, os
src, out, rid = sys.argv[1:]
r = json.load(open(src)); r["Id"] = rid
tmp = out + ".tmp"
with open(tmp, "w") as f:
    json.dump(r, f, indent=1)
os.replace(tmp, out)
EOF
}

start=$(date +%s)
launches=0
crashes_total=0
passed_total=0
tests_total=0
rc=0
lines=()
for m in "${missions[@]}"; do
    read -r nn label _ <<<"$m"
    mid="$id-$nn"
    if [ "$nmis" -eq 1 ]; then mout="$out"; else mout="$out/$nn-$label"; mkdir -p "$mout"; fi
    mstart=$(date +%s)
    echo "== Mission $nn/$(printf '%02d' "$nmis") ($label)"
    write_request "$nn" "$mid"
    if [ $launched -eq 1 ] || [ -z "$(game_pids)" ]; then
        # First launch, or the game died during an earlier mission's tests.
        [ $launched -eq 1 ] || { install_host; rm -f "$TESTDIR/status.json"; }
        launched=0
        launch_game
        launches=$((launches + 1))
    fi
    crashes=0
    while :; do
        status=timeout
        removed=0
        while [ $(( $(date +%s) - mstart )) -lt "$TIMEOUT" ]; do
            # Once the harness runs, the host is loaded: plugins back to the player's set at once.
            if [ $removed -eq 0 ] && harness_alive; then [ -f "$PLUGINS/BetterHotkeys.TestHost.dll" ] && uninstall_host; removed=1; fi
            if [ -f "$TESTDIR/summary-$mid.txt" ]; then status=done; break; fi
            if [ -f "$TESTDIR/fatal.txt" ]; then
                echo "run_tests: the test host refuses to run tests:" >&2; head -5 "$TESTDIR/fatal.txt" >&2
                stop_our_game; [ -z "$(game_pids)" ] && session_end; exit 2
            fi
            [ -z "$(game_pids)" ] && { status=exited; break; }
            sleep 2
        done
        [ "$status" = exited ] || break
        # The game closed by itself. Before the Tests phase that's the arena-load crash: relaunch the same mission.
        phase="$(heartbeat | cut -d' ' -f4)"
        case "$phase" in Idle|Menu|ToMenu|Starting|Loading|Settle|-) ;; *) break ;; esac
        [ $crashes -lt "$LOAD_RETRIES" ] || break
        crashes=$((crashes + 1)); crashes_total=$((crashes_total + 1))
        cp "$BEP/LogOutput.log" "$mout/LogOutput-crash$crashes.log" 2>/dev/null
        echo "   the game closed during $phase, before any test ran (crash $crashes of at most $LOAD_RETRIES): relaunching"
        install_host
        rm -f "$TESTDIR/status.json"
        write_request "$nn" "$mid"
        launch_game
        launches=$((launches + 1))
    done
    cp "$TESTDIR/results-$mid.json" "$mout/results.json" 2>/dev/null
    cp "$TESTDIR/summary-$mid.txt" "$mout/summary.txt" 2>/dev/null
    if [ $HEADLESS -eq 1 ]; then rm -f "$TESTDIR"/shot-*.png # nothing is drawn: blank pictures
    else for f in "$TESTDIR"/shot-*.png; do [ -f "$f" ] && mv "$f" "$mout/"; done; fi
    if [ -f "$mout/summary.txt" ]; then
        first="$(head -1 "$mout/summary.txt")"
        head -1 "$mout/summary.txt" | grep -q '^PASSED' || rc=1
        if [[ "$first" =~ ([0-9]+)/([0-9]+)\ test ]]; then
            passed_total=$((passed_total + BASH_REMATCH[1])); tests_total=$((tests_total + BASH_REMATCH[2]))
        fi
        [ "$nmis" -gt 1 ] && echo "   $first ($(( $(date +%s) - mstart )) s)"
        lines+=("mission $nn ($label, $(( $(date +%s) - mstart )) s): $first")
    else
        rc=1
        n_here=$(python3 -I -c 'import json,sys; print(len(json.load(open(sys.argv[1]))["Tests"]))' "$MDIR/$nn.json")
        tests_total=$((tests_total + n_here))
        echo "   no results ($status). Log tail:"; tail -25 "$BEP/LogOutput.log" 2>/dev/null | sed 's/^/   /'
        lines+=("mission $nn ($label): FAILED: no results ($status)")
        cp "$BEP/LogOutput.log" "$mout/LogOutput.log" 2>/dev/null
        # A harness that is still running but never answered (timeout) gets the next mission anyway.
    fi
    if [ $HEADLESS -eq 1 ] && [ "$m" != "${missions[-1]}" ]; then
        mb="$(memory_mb $(pgrep '^DawnOfWar4' | grep -xF "$(copy_pids)"))"
        if [ "$mb" -gt $(( RESTART_GB * 1024 )) ]; then
            echo "   the game has grown to $mb MB: starting it again for the next mission"
            cp "$BEP/LogOutput.log" "$out/LogOutput-launch$launches.log" 2>/dev/null
            stop_our_game
        fi
    fi
done
cp "$BEP/LogOutput.log" "$out/LogOutput.log" 2>/dev/null

if [ "$nmis" -gt 1 ]; then
    {
        echo "$([ $rc -eq 0 ] && echo PASSED || echo FAILED): run $id: $passed_total/$tests_total test(s) passed in $nmis mission(s)"
        printf '  %s\n' "${lines[@]}"
        for m in "${missions[@]}"; do
            read -r nn label _ <<<"$m"
            echo; echo "== mission $nn ($label)"
            cat "$out/$nn-$label/summary.txt" 2>/dev/null || echo "(no summary)"
        done
    } > "$out/summary.txt"
fi
if [ "$nmis" -gt 1 ]; then head -$(( nmis + 1 )) "$out/summary.txt"; else cat "$out/summary.txt" 2>/dev/null; fi
grep -q "Patches applied more than once" "$out/LogOutput.log" 2>/dev/null && echo "   WARNING: an old build's Harmony patches survived a reload (see the log)"
[ $HEADLESS -eq 1 ] || [ "$(sum "$MODCFG_DIR/profile.json")" = "$PLAYER_PROFILE_BEFORE" ] ||
    echo "== WARNING: the player's profile.json changed during this run (tests must use BetterHotkeys.Tests/profile)."
echo "   results: $out ($(( $(date +%s) - start )) s, $([ $launches -gt 0 ] && echo "$launches launch(es)$([ $crashes_total -gt 0 ] && echo ", $crashes_total load crash(es) retried")" || echo "no launch: reused the game"))"

if [ $QUIT -eq 0 ] && [ -n "$(game_pids)" ] && harness_alive; then
    echo "== Game left running (harness idle; it quits by itself after ${IDLE_QUIT} s idle). Close it with tools/run_tests.sh $([ $HEADLESS -eq 1 ] && echo "--headless --part $PART/$PARTS ")--stop"
    exit $rc
fi
stop_our_game
[ -n "$(game_pids)" ] && { echo "run_tests: game still running; session left open" >&2; exit 2; }
session_end || rc=2
exit $rc
