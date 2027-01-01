# shellcheck shell=bash disable=SC2016,SC2059,SC1003,SC2017
# Shared by clapper.bash and clapper.zsh: clock, secret masking, JSON and the staging file.
# Works in bash 3.2 and later and in zsh. Do not source this file directly.

# Sets _clapper_now to the current time in milliseconds since 1970.
if [ -n "${ZSH_VERSION-}" ]; then
    zmodload zsh/datetime 2>/dev/null
fi
if [ -n "${EPOCHREALTIME-}" ]; then
    _clapper_clock() {
        local now=$EPOCHREALTIME
        local fraction=${now#*[.,]}000   # the decimal separator follows the locale
        _clapper_now=${now%%[.,]*}${fraction:0:3}
    }
elif [[ $(command date +%N 2>/dev/null) =~ ^[0-9]+$ ]]; then
    _clapper_clock() { _clapper_now=$(command date +%s%N) && _clapper_now=${_clapper_now%??????}; }
elif command -v perl >/dev/null 2>&1; then   # bash 3.2 on macOS, where date has no %N
    _clapper_clock() { _clapper_now=$(command perl -MTime::HiRes=time -e 'printf "%d", time * 1000'); }
else
    _clapper_clock() { _clapper_now=$(command date +%s)000; }
fi

# The Windows app reads %LOCALAPPDATA%\Clapper\staging, so WSL and Git Bash write there too.
_clapper_find_staging_dir() {
    local appdata='' cmd=/mnt/c/Windows/System32/cmd.exe
    if [ -n "${CLAPPER_STAGING_DIR-}" ]; then
        _clapper_default_dir=$CLAPPER_STAGING_DIR
        return
    fi
    if [ -n "${MSYSTEM-}" ]; then
        appdata=${LOCALAPPDATA-}
        appdata=${appdata//\\//}
    elif [ -n "${WSL_DISTRO_NAME-}" ]; then
        command -v cmd.exe >/dev/null 2>&1 && cmd=cmd.exe
        # /u prints UTF-16, which keeps user names with umlauts intact.
        appdata=$(cd /mnt/c 2>/dev/null || cd /
            command "$cmd" /d /u /c 'echo %LOCALAPPDATA%' </dev/null 2>/dev/null | command iconv -f UTF-16LE -t UTF-8 2>/dev/null)
        appdata=$(command wslpath -u "${appdata%$'\r'}" 2>/dev/null)
    fi
    if [ -n "$appdata" ] && [ -d "$appdata" ]; then
        _clapper_default_dir=$appdata/Clapper/staging
    else
        _clapper_default_dir=$HOME/.clapper/staging
    fi
}

# --- Secret masking -----------------------------------------------------------------------------
# Mirrors src/Clapper.Core/Logging/SecretMasker.cs: same patterns, same order. Change both together.
# These are POSIX regular expressions, which have no \b and no lookahead, so the code below
# checks those parts itself. Everything here runs in a subshell with LC_ALL=C.

_clapper_name='[A-Za-z0-9_.-]*(password|passwd|passphrase|pwd|secret|token|credential|api[_-]?key|access[_-]?key|account[_-]?key|private[_-]?key)s?(_[A-Za-z0-9_]+)?'
_clapper_key_end='-----END [A-Z ]*PRIVATE KEY-----'

_clapper_re_token='sk-[A-Za-z0-9_-]{16,}'
_clapper_re_token+='|(sk|rk)_(live|test)_[A-Za-z0-9]{16,}'
_clapper_re_token+='|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}'
_clapper_re_token+='|glpat-[A-Za-z0-9_-]{20,}'
_clapper_re_token+='|(AKIA|ASIA)[0-9A-Z]{16}'
_clapper_re_token+='|AIza[0-9A-Za-z_-]{35}'
_clapper_re_token+='|npm_[A-Za-z0-9]{30,}|hf_[A-Za-z0-9]{30,}'
_clapper_re_token+='|xox[abeoprs]-[A-Za-z0-9-]{10,}|xapp-[A-Za-z0-9-]{10,}'
_clapper_re_token+='|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*'
_clapper_re_token+='|-----BEGIN [A-Z ]*PRIVATE KEY-----'

# In the rules below group 1 is the part to keep.
_clapper_re_auth='([^A-Za-z0-9_](bearer|basic))[[:space:]]+[A-Za-z0-9._~+/-]{8,}=*'
_clapper_re_url='([A-Za-z][A-Za-z0-9+.-]*://[^:/[:space:]@]*:)[^@[:space:]]+(@[^@[:space:]/]+)*@'
_clapper_re_signed='([?&](sig|signature|x-amz-signature|key|code)=)[^&[:space:]"'\'']+'
_clapper_re_pair="(${_clapper_name}[\"']?[[:space:]]*[=:][[:space:]]*)"
# The class lists the ASCII characters that end a word. An umlaut, for example, does not.
_clapper_re_not_a_value='^(bearer|basic)([] -/:-@[^`{-~[:cntrl:]\]|$)'
_clapper_re_flag="([[:space:]]--?${_clapper_name}[[:space:]]+)"
_clapper_re_curl='([[:space:]](-u|--user)[[:space:]=]*["'\'']?[^:[:space:]"'\'']+:)("[^"]*"|'\''[^'\'']*'\''|[^[:space:]"'\'']+)'

# A double-quoted string. As in .NET, a backslash does not escape a newline.
_clapper_re_quoted='^"([^"\\]|\\[^'$'\n''])*"'

_clapper_ignore_case() {   # on|off
    if [ -n "${ZSH_VERSION-}" ]; then
        if [ "$1" = on ]; then unsetopt case_match; else setopt case_match; fi
    else
        if [ "$1" = on ]; then shopt -s nocasematch; else shopt -u nocasematch; fi
    fi
}

# Sets _clapper_value to the value at the start of $1: a whole quoted string, or everything up to
# a space or semicolon.
_clapper_take_value() {
    if [[ $1 =~ $_clapper_re_quoted ]]; then
        _clapper_value=${BASH_REMATCH[0]}
        return
    fi
    case $1 in
        \'*\'*) _clapper_value=${1#\'}; _clapper_value="'${_clapper_value%%\'*}'" ;;
        *) _clapper_value=${1%%[[:space:];]*} ;;
    esac
}

# Applies one rule to _clapper_text.
_clapper_apply() {   # rule regex
    local rule=$1 regex=$2 rest=$_clapper_text output='' before='' keep hay match tail
    # Rules that look at the character before the match get it in $before, which is never output.
    case $rule in auth | flag | curl) before=' ' ;; esac

    while :; do
        hay=$before$rest
        [[ $hay =~ $regex ]]
        case $? in
            0) ;;
            1) break ;;
            *) return 1 ;;   # the regex failed, so nothing is known about this text
        esac
        match=${BASH_REMATCH[0]}
        keep=${BASH_REMATCH[1]}
        tail=${hay#*"$match"}
        hay=${hay%%"$match"*}
        case $rule in
            token)
                keep='[redacted]'
                if [[ $match == -----BEGIN* ]]; then
                    if [[ $tail =~ $_clapper_key_end ]]; then
                        tail=${tail#*"${BASH_REMATCH[0]}"}
                    else
                        tail=''
                    fi
                fi
                ;;
            auth) keep="$keep [redacted]" ;;
            url) keep="${keep}[redacted]@" ;;
            pair | flag)
                _clapper_take_value "$tail"
                if [[ $rule == pair && $tail =~ $_clapper_re_not_a_value ]] ||
                    [[ $rule == flag && $tail == -* ]]; then
                    _clapper_value=''
                fi
                if [ -n "$_clapper_value" ]; then
                    tail=${tail#"$_clapper_value"}
                    match=$_clapper_value
                    keep="${keep}[redacted]"
                else   # not a secret: go on right after the name, the next match may start at the space
                    match=${keep%"${keep##*[![:space:]]}"}
                    tail=${keep#"$match"}$tail
                    keep=$match
                fi
                ;;
            *) keep="${keep}[redacted]" ;;
        esac
        hay=$hay$keep
        output+=${hay#"$before"}
        rest=$tail
        [ -z "$before" ] || before=${match:$((${#match} - 1)):1}
    done
    _clapper_text=$output$rest
}

# Fails if any rule fails, so that unmasked text is never written.
_clapper_mask() {
    _clapper_ignore_case off &&
        _clapper_apply token "$_clapper_re_token" &&
        _clapper_ignore_case on &&
        _clapper_apply auth "$_clapper_re_auth" &&
        _clapper_ignore_case off &&
        _clapper_apply url "$_clapper_re_url" &&
        _clapper_ignore_case on &&
        _clapper_apply signed "$_clapper_re_signed" &&
        _clapper_apply pair "$_clapper_re_pair" &&
        _clapper_apply flag "$_clapper_re_flag" &&
        _clapper_ignore_case off &&
        _clapper_apply curl "$_clapper_re_curl"
}

# --- JSON ---------------------------------------------------------------------------------------

_clapper_json_escape() {
    local bs='\' quote='"' code char escaped
    _clapper_text=${_clapper_text//"$bs"/"$bs$bs"}
    _clapper_text=${_clapper_text//"$quote"/"$bs$quote"}
    [[ $_clapper_text == *[[:cntrl:]]* ]] || return 0
    _clapper_text=${_clapper_text//$'\n'/"${bs}n"}
    _clapper_text=${_clapper_text//$'\t'/"${bs}t"}
    _clapper_text=${_clapper_text//$'\r'/"${bs}r"}
    for ((code = 1; code < 32; code++)); do
        printf -v escaped '\\%03o' "$code"
        printf -v char "$escaped"
        # "x" protects a newline; 10 is already gone, so any order works.
        [[ $_clapper_text == *"$char"* ]] || continue
        printf -v escaped '\\u%04x' "$code"
        _clapper_text=${_clapper_text//"$char"/"$escaped"}
    done
}

# Sets _clapper_at to the UTC time for $1 (milliseconds since 1970). Plain arithmetic, because
# `date` spells this differently on GNU and BSD and would cost a process.
_clapper_format_time() {
    local seconds=$(($1 / 1000)) days second_of_day era_day century_years year month_index
    days=$((seconds / 86400 + 719468))   # days since 0000-03-01
    second_of_day=$((seconds % 86400))
    era_day=$((days % 146097))
    century_years=$(((era_day - era_day / 1460 + era_day / 36524 - era_day / 146096) / 365))
    year=$((days / 146097 * 400 + century_years))
    era_day=$((era_day - (365 * century_years + century_years / 4 - century_years / 100)))
    month_index=$(((5 * era_day + 2) / 153))   # 0 is March
    printf -v _clapper_at '%04d-%02d-%02dT%02d:%02d:%02d.%03dZ' \
        $((year + (month_index > 9))) $((month_index > 9 ? month_index - 9 : month_index + 3)) \
        $((era_day - (153 * month_index + 2) / 5 + 1)) \
        $((second_of_day / 3600)) $((second_of_day / 60 % 60)) $((second_of_day % 60)) $(($1 % 1000))
}

# --- Staging file -------------------------------------------------------------------------------

_clapper_append() {   # file line
    # The shell writes long text in several pieces, which another shell could interrupt.
    # dd collects it into a single write. Without notrunc, the dd of Ubuntu 26.04 (uutils) cuts the
    # file off behind its own line and deletes what other shells have added since.
    if ((${#2} < 1000)); then
        printf '%s\n' "$2" >>"$1"
    else
        printf '%s\n' "$2" | command dd obs=1048576 conv=notrunc 2>/dev/null >>"$1"
    fi
}

# Logs one command. The subshell keeps options, locale and every possible error out of the
# user's shell.
_clapper_log() (   # command start_ms end_ms exit_code
    exec 2>/dev/null
    if [ -n "${ZSH_VERSION-}" ]; then
        emulate ksh
        setopt bash_rematch no_local_options   # _clapper_ignore_case must outlive its function
    fi
    set +eu
    IFS=$' \t\n'
    LC_ALL=C
    umask 077

    _clapper_text=$1
    _clapper_mask || exit
    _clapper_json_escape
    _clapper_format_time "$2"
    duration=$(($3 > $2 ? $3 - $2 : 0))
    line="{\"at\":\"$_clapper_at\",\"kind\":\"command\",\"command\":\"$_clapper_text\",\"durationMs\":$duration,\"exitCode\":$4}"

    dir=${CLAPPER_STAGING_DIR:-$_clapper_default_dir}
    [ -d "$dir" ] || command mkdir -p "$dir"
    # On Windows the file is locked for a moment while a PowerShell hook writes to it.
    _clapper_append "$dir/clapper-events.jsonl" "$line" ||
        { command sleep 0.1; _clapper_append "$dir/clapper-events.jsonl" "$line"; }
)

_clapper_find_staging_dir
