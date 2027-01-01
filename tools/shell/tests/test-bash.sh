#!/usr/bin/env bash
# Tests clapper.bash in a real interactive bash. Pass another bash to test it: test-bash.sh /bin/bash
shell=${1:-bash}
source "${BASH_SOURCE[0]%/*}/lib.sh"
export HOOK_FILE=clapper.bash
echo "clapper.bash on $("$shell" --version | head -1)"

start_shell() { HISTFILE='' PS1='$ ' "${@:-env}" "$shell" --noprofile --norc --noediting -i; }

run_common_tests '
HISTCONTROL=ignoreboth
unset PROMPT_COMMAND PS0
state() { echo "$PROMPT_COMMAND|${PS0-}|$HISTCONTROL"; }
PROMPT_COMMAND='\''echo "$?" >> "$WORK/statuses"'\''
trap '\''debug_calls=$((debug_calls + 1))'\'' DEBUG
state > "$WORK/before"
'
# The user's own PROMPT_COMMAND sees the exit code of every command, also with a broken staging dir.
check "PROMPT_COMMAND still sees \$?" "1 1 42 0 127" "$(sed -n '/^1$/,$p' "$work/statuses" | head -5 | tr '\n' ' ' | sed 's/ $//')"

rm -f "$work/statuses"
start_shell >"$work/output" 2>&1 <<'IN'
HISTCONTROL=ignoreboth
unset PROMPT_COMMAND PS0
PROMPT_COMMAND='last=$?'
trap 'debug_calls=$((debug_calls + 1))' DEBUG
state() { echo "$PROMPT_COMMAND|${PS0-}|$HISTCONTROL"; }
state > "$WORK/before"
source "$HOOK_DIR/clapper.bash"
make() { return 3; }
make
echo "$last" > "$WORK/last"
make
make
history > "$WORK/history"
before=$debug_calls; :; echo $((debug_calls > before)) > "$WORK/debug"
clapper_hook_off
state > "$WORK/after"
trap -p DEBUG > "$WORK/trap"
IN
check "\$? in PROMPT_COMMAND" 3 "$(cat "$work/last")"
check "the user's DEBUG trap still runs" 1 "$(cat "$work/debug")"
check "ignoredups still applies to the history" 2 "$(grep -c ' make$' "$work/history")"
check "uninstall restores PROMPT_COMMAND, PS0 and HISTCONTROL" "$(cat "$work/before")" "$(cat "$work/after")"
check "uninstall restores the DEBUG trap" "trap -- 'debug_calls=\$((debug_calls + 1))' DEBUG" "$(cat "$work/trap")"

run_concurrency_test
finish
