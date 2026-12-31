# Clapper shell hooks

These hooks log every command you run, with its start time, duration and exit code. Clapper uses
that to find builds and tests in a recording, so a rough cut can speed up the waiting.

| Shell | File |
|---|---|
| Windows PowerShell 5.1, PowerShell 7 | `Clapper.Shell.psm1` |
| bash 3.2 and later, including Git Bash and WSL | `clapper.bash` |
| zsh, including WSL | `clapper.zsh` |

`clapper.bash` and `clapper.zsh` need `clapper-common.sh` in the same folder.

## Install

Add one line to the end of your profile, after prompt tools such as oh-my-posh or starship. Then
open a new shell.

**PowerShell:** run `notepad $PROFILE` and add:

```powershell
Import-Module "C:\path\to\clapper-windows\tools\shell\Clapper.Shell.psm1"
```

Windows PowerShell 5.1 and PowerShell 7 have separate profiles. If Windows refuses to run scripts, run
`Set-ExecutionPolicy -Scope CurrentUser RemoteSigned` once.

**bash:** add to `~/.bashrc` (on macOS `~/.bash_profile`):

```bash
source /path/to/clapper-windows/tools/shell/clapper.bash
```

**zsh:** add to `~/.zshrc`:

```zsh
source /path/to/clapper-windows/tools/shell/clapper.zsh
```

**WSL:** use the bash or zsh line above, with a Linux path such as
`/mnt/c/path/to/clapper-windows/tools/shell/clapper.bash`. The hook asks Windows for its
`%LOCALAPPDATA%` folder when the shell starts, which takes 0.1 to 0.3 seconds. WSL commands then end up in the same
file as your Windows commands.

**Git Bash:** use the bash line, with a path such as `/c/path/to/clapper-windows/tools/shell/clapper.bash`.

To try a hook without changing your profile, run the same line in an open shell.

## What gets logged

One line of JSON per command, added to `clapper-events.jsonl`:

```json
{"at":"2026-12-31T20:15:03.123Z","kind":"command","command":"./mvnw test","durationMs":19700,"exitCode":0}
```

`at` is the time the command started, in UTC. `exitCode` is `null` when the shell does not know it.
The output of a command is never logged.

The file is in the first of these folders that applies:

1. `$CLAPPER_STAGING_DIR`, if you set it. Use an absolute path.
2. `%LOCALAPPDATA%\Clapper\staging` on Windows, in Git Bash, and in WSL (bash and zsh).
3. `~/.clapper/staging` on Linux and macOS, and in WSL when the Windows folder cannot be found.

## Secrets

Before a line is written, the hook replaces passwords, tokens and keys with `[redacted]`:

- known formats, such as GitHub, AWS, Slack and OpenAI tokens, JWTs and private keys
- values with a telling name: `GITHUB_TOKEN=...`, `--password ...`, `"secret": "..."`
- passwords in URLs, in `Authorization` headers and in `curl -u user:password`

The rules are the same as in [SecretMasker.cs](../../src/Clapper.Core/Logging/SecretMasker.cs), and
Clapper applies them again on ingest. They cannot recognize every secret: `mysql -pMyPassword` is
logged as typed.

To keep a command out of the log in bash or zsh, start it with a space. This works when the shell also keeps
such commands out of its history: `HISTCONTROL=ignorespace` or `ignoreboth` in bash,
`setopt HIST_IGNORE_SPACE` in zsh. PowerShell has no such option. Run `Uninstall-ClapperHook` first.

## Add the commands to a take

```
clapper ingest <project-id> --take <take-id>
```

Running it twice does not add commands twice. Clapper reads the file but does not empty it. Delete it
whenever you like.

## Uninstall

Remove the line from your profile. To stop logging in a shell that is already open:

- PowerShell: `Uninstall-ClapperHook`
- bash and zsh: `clapper_hook_off`

Both put your prompt settings back.

## Limitations

- A command is logged when it ends. If you close the window while it runs, it is not logged.
- PowerShell: `exitCode` is `null` when a program fails inside a function or before the last statement
  of a line, because PowerShell then reports success. Windows PowerShell 5.1 also gives `null` for a program
  that succeeds but writes to a redirected error stream (`2>$null`).
- PowerShell in WSL writes to `~/.clapper/staging`. Set `CLAPPER_STAGING_DIR` to change that.
- bash: with `ignoredups` or `ignoreboth`, the hook changes `HISTCONTROL` while it is active, because
  bash would otherwise hide repeated commands from it. Your history still has no repeats.
- bash: `PIPESTATUS` is not available to your own `PROMPT_COMMAND`.
- bash older than 4.4: a line that is only a `( subshell )` is not logged. If you set your own `DEBUG` trap
  after loading the hook, logging stops.

The hook adds about 3 ms to each prompt in bash and zsh on Linux and WSL, about 5 ms in PowerShell,
and about 40 ms in Git Bash, where starting a process is slow.

## Tests

```
tools/shell/tests/test-bash.sh [path to another bash]
tools/shell/tests/test-zsh.sh
powershell -ExecutionPolicy Bypass -File tools\shell\tests\test-powershell.ps1
pwsh -File tools/shell/tests/test-powershell.ps1
```

The tests start real interactive shells and write only to a temporary folder next to the scripts. The
bash and zsh tests need Python 3, or Windows PowerShell in Git Bash.
