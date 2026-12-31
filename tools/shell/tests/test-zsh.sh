#!/usr/bin/env bash
# Tests clapper.zsh in a real interactive zsh.
if ! command -v zsh >/dev/null 2>&1; then
    echo "zsh is not installed, skipping"
    exit 0
fi
source "${BASH_SOURCE[0]%/*}/lib.sh"
export HOOK_FILE=clapper.zsh
echo "clapper.zsh on $(zsh --version)"

# With zle on, zsh would read from the terminal instead of stdin.
start_shell() { HISTFILE='' PS1='$ ' "${@:-env}" zsh -d -f -i +o zle; }

run_common_tests '
setopt hist_ignore_space
user_precmd() { echo "$?" >> "$WORK/statuses"; }
user_preexec() { echo "$1" >> "$WORK/preexec"; }
precmd_functions=(user_precmd)
preexec_functions=(user_preexec)
'
check "precmd hooks still see \$?" "1 1 42 0 127" "$(sed -n '/^1$/,$p' "$work/statuses" | head -5 | tr '\n' ' ' | sed 's/ $//')"
check "preexec hooks still run" 1 "$(grep -c "^sh -c 'exit 42'\$" "$work/preexec")"

start_shell >"$work/output" 2>&1 <<'IN'
user_precmd() { last=$?; }
precmd_functions=(user_precmd)
source "$HOOK_DIR/clapper.zsh"
clapper_hook_off
echo "$precmd_functions|$preexec_functions" > "$WORK/after"
IN
check "uninstall restores the hooks" "user_precmd|" "$(cat "$work/after")"

run_concurrency_test
finish
