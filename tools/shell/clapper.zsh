# Clapper hook for zsh. Source it at the end of ~/.zshrc:
#   source /path/to/tools/shell/clapper.zsh
# Remove it from the running shell with: clapper_hook_off

if [[ -o interactive && -z ${_clapper_on-} ]] && zmodload zsh/regex; then   # =~ needs zsh/regex

source "${${(%):-%x}:A:h}/clapper-common.sh"
autoload -Uz add-zsh-hook

_clapper_on=1
_clapper_start=''
_clapper_command=''

_clapper_preexec() {
    _clapper_start=''
    # Same rule as zsh itself: with HIST_IGNORE_SPACE, a leading space keeps a command private.
    [[ -o hist_ignore_space && $1 == ' '* ]] && return
    _clapper_command=$1
    _clapper_clock
    _clapper_start=$_clapper_now
}

_clapper_precmd() {
    local code=$?
    if [[ -n $_clapper_start ]]; then
        _clapper_clock
        [[ -z $_clapper_command ]] || _clapper_log "$_clapper_command" "$_clapper_start" "$_clapper_now" "$code"
        _clapper_start=''
    fi
    return $code
}

add-zsh-hook preexec _clapper_preexec
add-zsh-hook precmd _clapper_precmd
# First in line, so that other hooks neither count as run time nor change the exit code.
precmd_functions=(_clapper_precmd ${precmd_functions:#_clapper_precmd})

clapper_hook_off() {
    add-zsh-hook -d preexec _clapper_preexec
    add-zsh-hook -d precmd _clapper_precmd
    _clapper_on=''
}

fi
