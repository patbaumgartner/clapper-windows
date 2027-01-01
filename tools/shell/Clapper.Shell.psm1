# Clapper hook for Windows PowerShell 5.1 and PowerShell 7.
#
# Import it from $PROFILE. After every command it appends one JSON line (start time, duration,
# exit code) to the staging file that `clapper ingest` folds into a take. Secrets are masked
# before anything is written.

Set-StrictMode -Off   # the user's strict mode must not break the hook on an unset $LASTEXITCODE

$script:OnWindows = [Environment]::OSVersion.Platform -eq 'Win32NT'

$script:Hook = @{
    Installed      = $false
    OriginalPrompt = $null
    LastHistoryId  = $null

    # What the last prompt saw, to tell a new outcome from a left-over one.
    SeenSuccess    = $true
    SeenExitCode   = $null
    SeenError      = $null
}

# Mirrors src/Clapper.Core/Logging/SecretMasker.cs: same patterns, same order. Change both together.
$secretName = '[A-Za-z0-9_.\-]*(password|passwd|passphrase|pwd|secret|token|credential|api[_-]?key|access[_-]?key|account[_-]?key|private[_-]?key)s?(_[A-Za-z0-9_]+)?'
$secretValue = '("([^"\\]|\\.)*"|''[^'']*''|[^\s;]+)'

$knownToken = @(
    'sk-[A-Za-z0-9_\-]{16,}'
    '(sk|rk)_(live|test)_[A-Za-z0-9]{16,}'
    'gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}'
    'glpat-[A-Za-z0-9_\-]{20,}'
    '(AKIA|ASIA)[0-9A-Z]{16}'
    'AIza[0-9A-Za-z_\-]{35}'
    'npm_[A-Za-z0-9]{30,}|hf_[A-Za-z0-9]{30,}'
    'xox[abeoprs]-[A-Za-z0-9\-]{10,}|xapp-[A-Za-z0-9\-]{10,}'
    'eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]*'
    '-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(-----END [A-Z ]*PRIVATE KEY-----|$)'
) -join '|'

function New-MaskRule([string]$Pattern, [string]$Replacement, [switch]$IgnoreCase) {
    $options = [Text.RegularExpressions.RegexOptions]'ExplicitCapture, CultureInvariant'
    if ($IgnoreCase) { $options = $options -bor [Text.RegularExpressions.RegexOptions]::IgnoreCase }
    @{ Regex = [regex]::new($Pattern, $options); Replacement = $Replacement }
}

$script:MaskRules = @(
    New-MaskRule $knownToken '[redacted]'
    New-MaskRule '\b(?<scheme>Bearer|Basic)\s+[A-Za-z0-9._~+/\-]{8,}=*' '${scheme} [redacted]' -IgnoreCase
    New-MaskRule '(?<prefix>[A-Za-z][A-Za-z0-9+.\-]*://[^:/\s@]*:)[^@\s]+(@[^@\s/]+)*@' '${prefix}[redacted]@'
    New-MaskRule '(?<key>[?&](sig|signature|X-Amz-Signature|key|code)=)[^&\s"'']+' '${key}[redacted]' -IgnoreCase
    New-MaskRule "(?<key>$secretName[""']?\s*[=:]\s*)(?!Bearer\b|Basic\b)$secretValue" '${key}[redacted]' -IgnoreCase
    New-MaskRule "(?<key>(^|\s)--?$secretName\s+)(?!-)$secretValue" '${key}[redacted]' -IgnoreCase
    New-MaskRule '(?<key>(^|\s)(-u|--user)[\s=]*["'']?[^:\s"'']+:)("[^"]*"|''[^'']*''|[^\s"'']+)' '${key}[redacted]'
)

function Protect-ClapperText([string]$Text) {
    foreach ($rule in $script:MaskRules) {
        $Text = $rule.Regex.Replace($Text, $rule.Replacement)
    }
    $Text
}

function Get-ClapperStagingPath {
    $directory = if ($env:CLAPPER_STAGING_DIR) { $env:CLAPPER_STAGING_DIR }
    elseif ($script:OnWindows) { [IO.Path]::Combine([Environment]::GetFolderPath('LocalApplicationData'), 'Clapper', 'staging') }
    else { [IO.Path]::Combine($HOME, '.clapper', 'staging') }

    [IO.Path]::Combine($directory, 'clapper-events.jsonl')
}

function Format-ClapperEvent($Entry, $ExitCode) {
    $at = $Entry.StartExecutionTime.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", [Globalization.CultureInfo]::InvariantCulture)
    $durationMs = [Math]::Max(0, [long]($Entry.EndExecutionTime - $Entry.StartExecutionTime).TotalMilliseconds)
    $command = ConvertTo-Json -InputObject (Protect-ClapperText $Entry.CommandLine)
    $exit = if ($null -eq $ExitCode) { 'null' } else { [string]$ExitCode }

    '{"at":"' + $at + '","kind":"command","command":' + $command + ',"durationMs":' + $durationMs + ',"exitCode":' + $exit + '}'
}

function Add-ClapperLine([string]$Line) {
    $path = Get-ClapperStagingPath
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    $bytes = [Text.UTF8Encoding]::new($false).GetBytes($Line + "`n")

    # .NET's Append mode seeks and then writes, so two shells sharing the file could overwrite
    # each other. Open it exclusively and retry while another shell has it.
    for ($attempt = 1; ; $attempt++) {
        try {
            $stream = [IO.File]::Open($path, 'Append', 'Write', 'None')
            break
        }
        catch [IO.IOException] {
            if ($attempt -ge 50) { throw }
            [Threading.Thread]::Sleep(5)
        }
    }
    try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
}

function Resolve-ClapperExitCode($Entry, [bool]$Succeeded, $LastExitCode) {
    if ($Entry.ExecutionStatus -eq 'Stopped') { return $null }

    # PowerShell stores a new object in $LASTEXITCODE each time a native program ends, even when
    # the number is the same. The same object as at the last prompt means the value is stale.
    $isFresh = -not [object]::ReferenceEquals($LastExitCode, $script:Hook.SeenExitCode)
    $nativeFailed = $isFresh -and $LastExitCode -ne 0

    if ($Succeeded -and $Entry.ExecutionStatus -ne 'Failed') {
        # A program failed inside a function or before the last statement: the line as a whole
        # has no clear outcome.
        if ($nativeFailed) { return $null }
        return 0
    }
    if ($nativeFailed) { return $LastExitCode }

    # Lines such as `function f { }` leave $? alone, so a failure before them still shows.
    $isNewError = -not [object]::ReferenceEquals($global:Error[0], $script:Hook.SeenError)
    if (-not $script:Hook.SeenSuccess -and -not $isFresh -and -not $isNewError) { return $null }

    # Windows PowerShell also sets $? to false when a successful program writes to a redirected stderr.
    if ($isFresh -and $PSVersionTable.PSVersion.Major -lt 6) { return $null }
    return 1
}

function Write-ClapperHistory([bool]$Succeeded, $LastExitCode) {
    $latest = Get-History -Count 1
    $latestId = if ($latest) { $latest.Id } else { 0 }
    $previousId = $script:Hook.LastHistoryId
    $script:Hook.LastHistoryId = $latestId

    # The first prompt after installing only marks where to start.
    if ($null -eq $previousId -or $latestId -le $previousId) { return }

    foreach ($entry in Get-History -Count ([Math]::Min($latestId - $previousId, 1000))) {
        if ($entry.Id -le $previousId) { continue }
        # $? and $LASTEXITCODE describe the latest command only.
        $exitCode = if ($entry.Id -eq $latestId) { Resolve-ClapperExitCode $entry $Succeeded $LastExitCode }
        Add-ClapperLine (Format-ClapperEvent $entry $exitCode)
    }
}

$script:ClapperPrompt = {
    $succeeded = $?   # must stay the first statement: every other statement overwrites $?
    $lastExitCode = $global:LASTEXITCODE

    if ($script:Hook.Installed) {
        $errorCount = $global:Error.Count
        try { Write-ClapperHistory $succeeded $lastExitCode } catch { $null = $_ }
        while ($global:Error.Count -gt $errorCount) { $global:Error.RemoveAt(0) }
    }

    # Hand $? to the user's prompt the way the last command left it.
    if ($succeeded) { $null = 1 } else { Write-Error '' -ErrorAction Ignore }
    & $script:Hook.OriginalPrompt

    $script:Hook.SeenSuccess = $succeeded
    $script:Hook.SeenExitCode = $global:LASTEXITCODE
    $script:Hook.SeenError = $global:Error[0]
}

function Install-ClapperHook {
    if ($script:Hook.Installed) { return }

    # Still set when the last uninstall had to leave our prompt inside someone else's.
    if ($null -eq $script:Hook.OriginalPrompt) {
        $script:Hook.OriginalPrompt = ${function:global:prompt}
        Set-Item Function:\global:prompt $script:ClapperPrompt
    }
    $script:Hook.LastHistoryId = $null
    $script:Hook.SeenExitCode = $global:LASTEXITCODE
    $script:Hook.SeenError = $global:Error[0]
    $script:Hook.Installed = $true
    Write-Information "Clapper logs commands to $(Get-ClapperStagingPath)" -InformationAction Continue
}

function Uninstall-ClapperHook {
    if (-not $script:Hook.Installed) { return }

    $script:Hook.Installed = $false
    # If something wrapped our prompt later, leave it in place: ours now only passes through.
    if ([object]::ReferenceEquals(${function:global:prompt}, $script:ClapperPrompt)) {
        Set-Item Function:\global:prompt $script:Hook.OriginalPrompt
        $script:Hook.OriginalPrompt = $null
    }
}

$MyInvocation.MyCommand.ScriptBlock.Module.OnRemove = { Uninstall-ClapperHook }

Export-ModuleMember -Function Install-ClapperHook, Uninstall-ClapperHook, Get-ClapperStagingPath

Install-ClapperHook
