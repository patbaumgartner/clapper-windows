# Clapper Shell Hook

This PowerShell module logs every command you type so you can bring that data into Clapper's
event log (which makes rough cuts smart about builds and tests).

## Install for all sessions (profile import)

Edit your PowerShell profile (`$PROFILE` — run `notepad $PROFILE` if it doesn't exist) and add:

```powershell
# Clapper: auto-log commands with exit codes (secrets masked)
Import-Module "$HOME/path/to/Clapper.Shell.psm1"
```

Replace `$HOME/path/to` with wherever you cloned this repo or downloaded the module.

## Install only for this session

```powershell
Import-Module ./Clapper.Shell.psm1
```

## How it works

1. The hook runs once per prompt (after your command finishes, before the next `PS>`).
2. It looks at PowerShell's history, finds any new entries since the last prompt, and writes
   one JSON line per command to `%USERPROFILE%\AppData\Local\Clapper\staging\clapper-events.jsonl`.
3. Secrets in the command line are masked with `[redacted]` **before** they hit disk
   ([SecretMasker reference](../docs/event-log.md#secret-masking)).
4. When you're ready to close the take, run:

   ```powershell
   clapper ingest <project-id> --take <take-id>
   ```

   (Or use the MCP tool `mcp__clapper__log` to merge the staging file into the event log.)

## Native vs non-native commands

PowerShell itself doesn't report exit codes consistently. The hook uses `$LASTEXITCODE` for
native commands (anything on PATH) and `$?` for PowerShell cmdlets. If you mix native commands
in a script and want every line logged with its exit code, pipe output through `Start-Process … -Wait`
and capture `$LASTEXITCODE` manually.

## Uninstall

```powershell
Import-Module ./Clapper.Shell.psm1        # re-import to reload state
Uninstall-ClapperHook
```

## Example

```powershell
PS> git status
On branch main
...
PS> ./mvnw test
[INFO] ------------------------------------------------------------------------
[INFO] BUILD SUCCESS
...

PS> clapper info <your-project-id>
...
Recorded 420s
Proposals waiting: 0   Accepted: 1   Rejected: 0
```

Now the build wait in your transcript has the "sped up, not cut" logic in rough-cut, and your
secret tokens stayed masked.