# shellcheck shell=bash
# Shared by test-bash.sh and test-zsh.sh. Runs one session in a real interactive shell and checks
# the staging file. The caller defines start_shell, which runs the shell under
# test with the commands on stdin and an optional prefix command.

here=$(cd "${BASH_SOURCE[0]%/*}" && pwd)
hook_dir=${here%/*}
work=$here/.work-$$
staging=$work/staging
failures=0
mkdir -p "$staging"
trap 'rm -rf "$work"' EXIT
export CLAPPER_STAGING_DIR=$staging WORK=$work HOOK_DIR=$hook_dir

ok() { echo "  ok    $1"; }
fail() { echo "  FAIL  $1"; failures=$((failures + 1)); }
check() { if [ "$2" = "$3" ]; then ok "$1"; else fail "$1"; printf '        expected: %s\n        actual:   %s\n' "$2" "$3"; fi; }

wait_for_background_writes() { [ -z "${MSYSTEM-}" ] || sleep 2; }   # Git Bash only

# Prints "exitCode|durationMs|start in ms|command" per event. Fails if a line is not valid JSON.
decode() {
    if python3 -c '' 2>/dev/null; then
        python3 - "$1" <<'PY'
import datetime, json, sys
for line in open(sys.argv[1], encoding="utf-8", newline="\n"):
    e = json.loads(line)
    at = datetime.datetime.strptime(e["at"], "%Y-%m-%dT%H:%M:%S.%fZ").replace(tzinfo=datetime.timezone.utc)
    assert e["kind"] == "command" and len(e["at"]) == 24, line
    text = e["command"].replace("\n", "<LF>").replace("\t", "<TAB>").replace("\x1b", "<ESC>")
    sys.stdout.buffer.write(f'{e["exitCode"]}|{e["durationMs"]}|{round(at.timestamp() * 1000)}|{text}\n'.encode())
PY
    else   # Git Bash
        powershell.exe -NoProfile -Command '
            $ErrorActionPreference = "Stop"
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            foreach ($line in [IO.File]::ReadAllLines($args[0])) {
                if ($line -notmatch "^\{`"at`":`"(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z)`"") { throw $line }
                $at = [DateTimeOffset]::Parse($Matches[1]).ToUnixTimeMilliseconds()
                $e = ConvertFrom-Json $line
                $text = $e.command.Replace("`n", "<LF>").Replace("`t", "<TAB>").Replace([string][char]27, "<ESC>")
                [Console]::Out.Write("$($e.exitCode)|$($e.durationMs)|$at|$text`n")
            }' "$(cygpath -w "$1")"
    fi
}

# Fake secrets, assembled from fragments so GitHub push protection does not flag this file.
sk="sk-""abc123def456ghi789jkl012mno345"
ghp="ghp_""abcdefghij1234567890abcdefghij"
akia="AKIA""IOSFODNN7EXAMPLE"
jwt="eyJhbGciOiJIUzI1NiJ9"".abc"
xoxb="xoxb-""123456789012-abcdefghijklmnop"
glpat="glpat-""abcdefgh123456789012"
stripe="sk_live_""hunter2hunter2hunter2"

# Pairs: what is typed, what must be logged.
R='[redacted]'
mask_cases=(
    ": export OPENAI_API_KEY=$sk"                           ": export OPENAI_API_KEY=$R"
    ": git clone https://$ghp@github.com/x/y.git"           ": git clone https://$R@github.com/x/y.git"
    ": aws configure with $akia"                            ": aws configure with $R"
    ": aws configure with ${akia/AKIA/akia}"                ": aws configure with ${akia/AKIA/akia}"
    ": curl -H 'Authorization: Bearer $jwt'"                ": curl -H 'Authorization: Bearer $R'"
    ": curl -H 'authorization: BASIC hunter2hunter2=='"     ": curl -H 'authorization: BASIC $R'"
    ": slack token $xoxb"                                   ": slack token $R"
    ": gitlab $glpat"                                       ": gitlab $R"
    ": stripe --key $stripe"                                ": stripe --key $R"
    ": password=hunter2"                                    ": password=$R"
    ": TOKEN: hunter2"                                      ": TOKEN: $R"
    ": --api-key=hunter2"                                   ": --api-key=$R"
    "GITHUB_TOKEN=hunter2 :"                                "GITHUB_TOKEN=$R :"
    "AZURE_CLIENT_SECRET=hunter2 : apply"                   "AZURE_CLIENT_SECRET=$R : apply"
    ": SECRET_KEY_BASE=hunter2"                             ": SECRET_KEY_BASE=$R"
    ": mysql --password hunter2 -h db"                      ": mysql --password $R -h db"
    ": tool --client-secret \"hunter2 x\" -v"               ": tool --client-secret $R -v"
    ": password=\"my hunter2 phrase\" next"                 ": password=$R next"
    ": password=\"a\\\"b hunter2\" next"                    ": password=$R next"
    ": token=$sk.hunter2"                                   ": token=$R"
    ": curl -u bob:\"hunter2 x\" https://example.com"       ": curl -u bob:$R https://example.com"
    ": curl -u bob:'hunter2 x' https://example.com"         ": curl -u bob:$R https://example.com"
    ": git clone https://bob:p@hunter2@example.com/x.git"   ": git clone https://bob:$R@example.com/x.git"
    ": '{\"password\": \"hunter2 x\"}'"                     ": '{\"password\": $R}'"
    ": curl -u admin:hunter2 https://example.com"           ": curl -u admin:$R https://example.com"
    ": curl --user 'admin:hunter2' https://example.com"     ": curl --user 'admin:$R' https://example.com"
    ": https://deploy:hunter2@example.com/app.zip"          ": https://deploy:$R@example.com/app.zip"
    ": 'https://x.example.net/a?sv=1&sig=hunter2'"          ": 'https://x.example.net/a?sv=1&sig=$R'"
    ": 'Server=db;Password=hunter2;Database=x'"             ": 'Server=db;Password=$R;Database=x'"
    ": -----BEGIN RSA PRIVATE KEY----- hunter2"             ": $R"
    ": use the token the API gave you"                      ": use the token the API gave you"
    ": docker run -u 1000 -p 8080:80 nginx"                 ": docker run -u 1000 -p 8080:80 nginx"
    ": dotnet test --filter Tokenizer"                      ": dotnet test --filter Tokenizer"
)

run_common_tests() {   # setup lines for the shell, before the hook is loaded
    local setup=$1 i began at duration long line
    long=$(printf 'word%.0s ' $(seq 1 1500))

    {
        echo "$setup"
        cat <<'IN'
source "$HOOK_DIR/$HOOK_FILE"
source "$HOOK_DIR/$HOOK_FILE"
date +%s > "$WORK/began"; sleep 1
false
false
sh -c 'exit 42'
 echo hidden
no-such-command-here

echo "quote\" back\\slash ünï €😀" '	tab' '%s $x `y` & <z>'
for i in 1 2; do
  true $i
done
IN
        printf "%s\n" ": '\\033[1m'" ": '"$'\033'"x'" ": '$long'"
        for ((i = 0; i < ${#mask_cases[@]}; i += 2)); do printf '%s\n' "${mask_cases[i]}"; done
        cat <<'IN'
CLAPPER_STAGING_DIR=/dev/null/nope
false
true
CLAPPER_STAGING_DIR=$WORK/new/dir
echo created
CLAPPER_STAGING_DIR=$WORK/staging
clapper_hook_off
echo after uninstall
false
IN
    } >"$work/input"

    start_shell <"$work/input" >"$work/output" 2>&1
    wait_for_background_writes

    if decode "$staging/clapper-events.jsonl" >"$work/events"; then ok "every line is valid JSON"; else fail "every line is valid JSON"; fi
    cut -d'|' -f1,4- "$work/events" >"$work/logged"
    logged() { if grep -Fxq -- "$2" "$work/logged"; then ok "$1"; else fail "$1: no event $2"; fi; }

    IFS='|' read -r _ duration at _ < <(grep -F 'began"; sleep 1' "$work/events")
    began=$(cat "$work/began")
    if ((duration >= 1000 && duration < 6000)); then ok "duration ($duration ms for sleep 1)"; else fail "duration is $duration ms for sleep 1"; fi
    if ((at / 1000 >= began - 1 && at / 1000 <= began)); then ok "at is the start time"; else fail "at is $at, command began at ${began}s"; fi

    check "repeated commands are logged each time" 2 "$(grep -Fxc '1|false' "$work/logged")"
    logged "exit code" "42|sh -c 'exit 42'"
    logged "unknown command" '127|no-such-command-here'
    check "commands with a leading space stay private" 0 "$(grep -c hidden "$work/logged")"
    logged "special characters" '0|echo "quote\" back\\slash ünï €😀" '"'<TAB>tab' '%s \$x \`y\` & <z>'"
    logged "escape character" "0|: '<ESC>x'"
    logged "backslash sequence" "0|: '\\033[1m'"
    logged "long command" "0|: '$long'"
    if grep -Eq '^0\|for i in 1 2; do(<LF>| ) *true \$i(<LF>|; )done$' "$work/logged"; then ok "multi-line command"; else fail "multi-line command"; fi

    for ((i = 0; i < ${#mask_cases[@]}; i += 2)); do logged "mask: ${mask_cases[i + 1]}" "0|${mask_cases[i + 1]}"; done
    check "no secret reached the disk" 0 "$(grep -c hunter2 "$staging/clapper-events.jsonl")"

    check "a missing staging directory is created" 1 "$(grep -c '"echo created"' "$work/new/dir/clapper-events.jsonl")"
    check "nothing is logged after clapper_hook_off" 0 "$(grep -c 'after uninstall' "$work/logged")"
    if grep -Eq '_clapper|clapper-common|bad math|syntax error' "$work/output"; then fail "the hook prints nothing"; grep -E '_clapper|clapper-common|bad math|syntax error' "$work/output" | head -5; else ok "the hook prints nothing"; fi
}

run_concurrency_test() {
    local n detach=env
    # Interactive shells in the background would fight over the terminal, so take it away.
    if command -v setsid >/dev/null 2>&1; then
        detach=setsid
    elif (: </dev/tty) 2>/dev/null; then
        echo "  skip  parallel shells: needs setsid or no terminal"
        return
    fi
    rm -f "$staging/clapper-events.jsonl"
    {
        echo 'source "$HOOK_DIR/$HOOK_FILE"'
        for n in {1..15}; do echo ": $n short"; echo ": $n $(printf 'long%.0s ' {1..1200})"; done
    } >"$work/input"
    for n in 1 2 3 4 5 6; do start_shell $detach <"$work/input" >/dev/null 2>&1 & done
    wait
    wait_for_background_writes
    if decode "$staging/clapper-events.jsonl" >"$work/events"; then ok "parallel shells: valid JSON"; else fail "parallel shells: valid JSON"; fi
    check "parallel shells: no line lost" 180 "$(wc -l <"$work/events" | tr -d ' ')"
}

finish() {
    if ((failures > 0)); then
        echo "$failures check(s) failed"
        exit 1
    fi
    echo "all checks passed"
}
