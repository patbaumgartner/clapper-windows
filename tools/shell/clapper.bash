# shellcheck shell=bash disable=SC2016,SC1091
# Clapper hook for bash 3.2 and later. Source it at the end of ~/.bashrc:
#   source /path/to/tools/shell/clapper.bash
# Remove it from the running shell with: clapper_hook_off

if [[ $- == *i* && -z ${_clapper_on-} ]]; then

source "${BASH_SOURCE[0]%/*}/clapper-common.sh"

_clapper_on=1
_clapper_start=''
_clapper_entry_id=''
_clapper_entry_text=''
_clapper_histcontrol_user=''
_clapper_histcontrol_ours=''

# With ignoredups, bash leaves no trace of a repeated command: running `make` twice looks the same
# as a command hidden with a leading space. So let bash record repeats, and delete them again in
# _clapper_after_command.
_clapper_watch_repeats() {
    local IFS=: item kept=''
    [[ ${HISTCONTROL-} != "$_clapper_histcontrol_ours" ]] || return 0
    _clapper_histcontrol_user=''
    _clapper_histcontrol_ours=''
    [[ ${HISTCONTROL-} == *ignoredups* || ${HISTCONTROL-} == *ignoreboth* ]] || return 0
    _clapper_histcontrol_user=$HISTCONTROL
    for item in $HISTCONTROL; do
        case $item in
            ignoreboth) kept+=:ignorespace ;;
            ignoredups) ;;
            *) kept+=:$item ;;
        esac
    done
    HISTCONTROL=${kept#:}
    _clapper_histcontrol_ours=$HISTCONTROL
}

# Sets entry to the newest history entry: "  501  1767211200|make test".
if ((BASH_VERSINFO[0] * 100 + BASH_VERSINFO[1] >= 503)); then
    # Command substitution without a process. In eval, because older versions cannot parse it.
    eval '_clapper_read_entry() { entry=${ HISTTIMEFORMAT="%s|" builtin history 1; }; }'
else
    _clapper_read_entry() { entry=$(HISTTIMEFORMAT='%s|' builtin history 1); }
fi

_clapper_after_command() {   # exit code
    local start=$_clapper_start entry id text number
    _clapper_start=''
    [ -z "$start" ] || _clapper_clock

    # The part before the | changes with every recorded command. The number alone does not: it stays
    # the same when erasedups removes an older entry.
    _clapper_read_entry
    id=${entry%%|*}
    text=${entry#*|}
    if [ "$id" != "$_clapper_entry_id" ]; then
        if [[ -n $_clapper_histcontrol_user && $text == "$_clapper_entry_text" ]]; then
            number=${id#"${id%%[0-9]*}"}
            builtin history -d "${number%%[!0-9]*}"
        else
            _clapper_entry_id=$id
            _clapper_entry_text=$text
        fi
        if [ -z "$start" ]; then
            :
        elif [ -n "${MSYSTEM-}" ]; then
            # Starting processes is slow in Git Bash, so the prompt does not wait for the write.
            (_clapper_log "$text" "$start" "$_clapper_now" "$1" >/dev/null &)
        else
            _clapper_log "$text" "$start" "$_clapper_now" "$1"
        fi
    fi
    _clapper_watch_repeats
}

_clapper_prompt() {
    local code=$?
    [ -z "$_clapper_on" ] || _clapper_after_command "$code" 2>/dev/null || :
    return "$code"
}

PROMPT_COMMAND="_clapper_prompt${PROMPT_COMMAND:+;$PROMPT_COMMAND}"

if ((BASH_VERSINFO[0] * 100 + BASH_VERSINFO[1] >= 404)); then
    # PS0 is expanded right before a command runs. The arithmetic stores the start time, and
    # skipping the only character of $_clapper_dot prints nothing. This avoids a DEBUG trap.
    _clapper_dot=.
    if [ -n "${EPOCHREALTIME-}" ]; then
        _clapper_ps0='${_clapper_dot:$((_clapper_start=${EPOCHREALTIME/[.,]/}/1000,1))}'
    else
        _clapper_ps0='${_clapper_dot:$((_clapper_start=$(_clapper_clock; echo "$_clapper_now"),1))}'
    fi
    PS0=$_clapper_ps0${PS0-}
else
    # Older versions need the DEBUG trap. It runs before every simple command, so it is armed only
    # between the prompt and the first command.
    _clapper_debug() {
        local code=$?
        if [ -n "$_clapper_armed" ]; then
            _clapper_armed=''
            if [ "$BASH_COMMAND" != _clapper_prompt ]; then
                _clapper_clock
                _clapper_start=$_clapper_now
            fi
        fi
        return "$code"
    }
    # Runs as part of PROMPT_COMMAND, because `source` hides an existing DEBUG trap from this file
    # and bash 3.2 undoes trap changes made inside a function.
    _clapper_arm='
if [ -n "$_clapper_on" ]; then
    if [ -z "$_clapper_trap" ]; then
        _clapper_trap_user=$(trap -p DEBUG)
        eval "_clapper_trap_words=($_clapper_trap_user)"
        _clapper_trap="_clapper_debug \"\$_\"
${_clapper_trap_words[2]-}"
        trap "$_clapper_trap" DEBUG
    fi
    _clapper_armed=1
else
    if [ -n "$_clapper_trap" ]; then
        trap - DEBUG
        eval "$_clapper_trap_user"
        _clapper_trap=""
    fi
    PROMPT_COMMAND=${PROMPT_COMMAND/"$_clapper_arm"/}
    [ -n "$PROMPT_COMMAND" ] || unset PROMPT_COMMAND
fi'
    _clapper_armed=''
    _clapper_trap=${_clapper_trap-}   # still set when sourced again right after clapper_hook_off
    [[ $PROMPT_COMMAND == *"$_clapper_arm" ]] || PROMPT_COMMAND+=$_clapper_arm
fi

clapper_hook_off() {
    [ -n "$_clapper_on" ] || return 0
    _clapper_on=''
    _clapper_start=''

    PROMPT_COMMAND=${PROMPT_COMMAND/#_clapper_prompt/}
    PROMPT_COMMAND=${PROMPT_COMMAND#;}
    [ -z "${_clapper_ps0-}" ] || PS0=${PS0/"$_clapper_ps0"/}
    [ -n "$PROMPT_COMMAND" ] || [ "${#PROMPT_COMMAND[@]}" -gt 1 ] || unset PROMPT_COMMAND

    if [[ -n $_clapper_histcontrol_user && $HISTCONTROL == "$_clapper_histcontrol_ours" ]]; then
        HISTCONTROL=$_clapper_histcontrol_user
    fi
    _clapper_histcontrol_user=''
    _clapper_histcontrol_ours=''
}

fi
